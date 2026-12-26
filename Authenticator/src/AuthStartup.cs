using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

/// <summary>
/// Runs after the server has loaded all profiles: syncs accounts with the profiles, loads sessions and
/// issues one-time setup codes for profiles that have no password yet.
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: OnLoadOrder.PostLoad + 100)]
public sealed class AuthStartup(AuthSettings settings, AuthStore store, Sessions sessions, SaveServer saves, ISptLogger<AuthStartup> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        if (!settings.Options.Enabled)
        {
            logger.Warning("[Authenticator] Disabled (config.json: \"Enabled\": false) - the server runs WITHOUT password protection.");
            return Task.CompletedTask;
        }

        store.SyncAccounts(() => saves.GetProfiles()
            .Where(p => !string.IsNullOrEmpty(p.Value.ProfileInfo?.Username))
            .ToDictionary(p => p.Key.ToString(), p => p.Value.ProfileInfo!.Username!));
        sessions.LoadFromStore();

        // Fika headless profiles (MemberCategory UnitTest) never sign in with a password; they use a service token
        var headless = saves.GetProfiles()
            .Where(p => p.Value.CharacterData?.PmcData?.Info?.MemberCategory == MemberCategory.UnitTest)
            .Select(p => p.Key.ToString())
            .ToHashSet(StringComparer.Ordinal);

        var accounts = store.GetAccounts();
        var pending = accounts.Where(a => a.PasswordHash is null && !a.Disabled && !headless.Contains(a.ProfileId)).ToList();
        var issued = new List<(Account Account, string Code)>();
        var expires = DateTime.UtcNow.AddHours(settings.Options.SetupCodeHours);
        foreach (var account in pending.Where(a => !store.HasValidSetupCode(a.ProfileId)))
        {
            issued.Add((account, SetupCodes.Create()));
        }

        if (issued.Count > 0)
        {
            // the file first: a code that nobody can read must not count as issued
            if (SetupCodes.TryAppend(settings.Paths.SetupCodes, issued.Select(i => (i.Account.Username, i.Code)).ToList(), expires, "profiles without a password") is { } problem)
            {
                logger.Error($"[Authenticator] No setup codes for {issued.Count} profiles without a password, the file cannot be written: {problem}. Tried again at the next start; for one player: setupcode <name>");
            }
            else
            {
                foreach (var (account, code) in issued)
                {
                    store.ReplaceSetupCode(account.ProfileId, SetupCodes.Hash(code), expires);
                    store.Audit("setup_code_issued", account.ProfileId, account.Username, null);
                }
                logger.Warning($"[Authenticator] {issued.Count} new setup codes for profiles without a password: {settings.Paths.SetupCodes}");
            }
        }
        int withPassword = accounts.Count(a => a.PasswordHash is not null);
        string headlessNote = headless.Count > 0 ? $", {headless.Count} headless (service token only)" : string.Empty;
        logger.Success($"[Authenticator] Active: {accounts.Count} profiles, {withPassword} with password, {pending.Count} waiting for setup{headlessNote}.");
        if (settings.InvitationUndecided && settings.Options.AllowRegistration)
        {
            logger.Warning("[Authenticator] Everybody who reaches this server can create a profile. New since 1.11.0: \"requireinvite on\" lets new players in with an invitation only, \"requireinvite off\" keeps it open and ends this notice.");
        }
        return Task.CompletedTask;
    }
}

/// <summary>One-time setup codes: 16 characters from an unambiguous alphabet (80 bit), only their hash is stored.</summary>
public static class SetupCodes
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        var chars = bytes.Select(b => Alphabet[b % Alphabet.Length]).ToArray();
        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}-{new string(chars, 12, 4)}";
    }

    public static string Hash(string code)
    {
        string normalised = new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return Sessions.Hash("setup:" + normalised);
    }

    /// <summary>As <see cref="Append"/>; the reason when the file cannot be written.</summary>
    public static string? TryAppend(string file, List<(string Username, string Code)> codes, DateTime expiresUtc, string reason)
    {
        try
        {
            Append(file, codes, expiresUtc, reason);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static void Append(string file, List<(string Username, string Code)> codes, DateTime expiresUtc, string reason)
    {
        var text = new StringBuilder();
        if (!File.Exists(file))
        {
            text.AppendLine("Authenticator - setup codes (first password or password reset)");
            text.AppendLine("Each code works once and only for its profile. In SPT AUTH: tick \"I have a setup code\" when signing in.");
            text.AppendLine("Delete this file after handing out the codes.");
        }
        text.AppendLine();
        text.AppendLine($"Created {DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}, valid until {expiresUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} ({reason}):");
        foreach (var (username, code) in codes)
        {
            text.AppendLine($"  {username,-24} {code}");
        }
        File.AppendAllText(file, text.ToString(), Encoding.UTF8);
    }
}
