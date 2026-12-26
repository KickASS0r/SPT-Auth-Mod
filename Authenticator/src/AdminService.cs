using System.Globalization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

public sealed record AdminOverview(
    bool Enabled,
    bool AllowRegistration,
    bool RequireInvitation,
    bool SicLocked,
    string? SicProblem,
    bool AllowPasswordReset,
    bool BindSessionToIp,
    List<AccountInfo> Accounts,
    List<SessionState> Sessions,
    List<ServiceToken> ServiceTokens,
    List<StoredInvitation> Invitations,
    List<AuditEntry> Audit);

/// <summary>
/// Everything the SIC admin page reads or changes. Every change is written to the audit table with the
/// SIC user who made it. Setup codes created here are shown once on the page and never stored in plain text.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class AdminService(AuthSettings settings, AuthStore store, Sessions sessions, SaveServer saves, ISptLogger<AdminService> logger, PlayerStateProvider states, Invitations invitations, SicGuard sic)
{
    public const int AuditRows = 150;

    public int DefaultInvitationHours => settings.Options.InvitationHours;

    public HistoryOptions HistoryOptions => settings.Options.ProfileHistory;

    public AdminOverview Load()
    {
        var options = settings.Options;
        if (options.Enabled)
        {
            // profiles created while the server runs (e.g. in the SIC) appear without a restart
            foreach (var gone in store.SyncAccounts(ReadProfiles))
            {
                sessions.RevokeAll(gone);
                sessions.RevokeServicesOf(gone);
            }
            sessions.LoadFromStore();
        }
        return new AdminOverview(
            options.Enabled,
            options.AllowRegistration,
            options.RequireInvitation,
            sic.Locked,
            sic.Problem,
            options.AllowPasswordReset,
            options.BindSessionToIp,
            store.GetAccountInfos(),
            options.Enabled ? sessions.Active() : [],
            options.Enabled ? sessions.ServiceTokens() : [],
            invitations.List(),
            store.GetAudit(AuditRows));
    }

    /// <summary>New one-time setup code for an enabled account; replaces any older code of that account.</summary>
    public (string Code, DateTime ExpiresUtc)? IssueSetupCode(string profileId, string admin, string via = "SIC")
    {
        if (store.GetAccount(profileId) is not { Disabled: false } account)
        {
            return null;
        }
        string code = SetupCodes.Create();
        var expires = DateTime.UtcNow.AddHours(settings.Options.SetupCodeHours);
        store.ReplaceSetupCode(account.ProfileId, SetupCodes.Hash(code), expires);
        store.Audit("setup_code_issued", account.ProfileId, account.Username, null, via + ": " + admin);
        logger.Warning($"[Authenticator] {via} user '{admin}' issued a setup code for '{account.Username}' (valid until {expires.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}).");
        return (code, expires);
    }

    public (IssuedInvitation? Issued, string? Error) Invite(string address, string? profileId, int? hours, bool pin, string? note, string admin, string via = "SIC") =>
        invitations.Create(address, profileId, hours, pin, note, via + ": " + admin);

    public bool RevokeInvitation(long id, string admin, string via = "SIC") => invitations.Revoke(id, via + ": " + admin);

    /// <summary>Registration with invitation only, or open. Returns the problem, or null.</summary>
    public string? RequireInvitation(bool on, string admin, string via = "SIC")
    {
        if (settings.SaveRequireInvitation(on) is { } problem)
        {
            logger.Warning($"[Authenticator] config.json could not be written: {problem}");
            return problem;
        }
        store.Audit(on ? "invitation_on" : "invitation_off", null, null, null, via + ": " + admin);
        logger.Warning($"[Authenticator] {via} user '{admin}' switched registration to {(on ? "invitation only" : "open for everyone")}.");
        return null;
    }

    public bool RevokeSessions(string profileId, string admin, string via = "SIC")
    {
        if (store.GetAccount(profileId) is not { } account)
        {
            return false;
        }
        sessions.RevokeAll(account.ProfileId);
        store.Audit("sessions_revoked", account.ProfileId, account.Username, null, via + ": " + admin);
        logger.Info($"[Authenticator] {via} user '{admin}' ended all sessions of '{account.Username}'.");
        return true;
    }

    public string StateOf(string profileId) => states.ResolvePlayerState(profileId);

    /// <summary>A game uses the profile, so it cannot be replaced now (an open launcher alone does not matter).</summary>
    public bool Playing(string profileId) => states.Playing(profileId);

    /// <summary>
    /// Last resort when a player is gone but still counts as online or in a raid: ends the sessions and lifts the lock at
    /// once. A game that still runs loses its connection and what it did not send yet. Service tokens stay valid.
    /// </summary>
    public bool ForceOffline(string profileId, string admin, string via = "SIC")
    {
        if (store.GetAccount(profileId) is not { } account)
        {
            return false;
        }
        string before = states.ResolvePlayerState(account.ProfileId);
        sessions.RevokeAll(account.ProfileId);
        states.ForceOffline(account.ProfileId);
        store.Audit("forced_offline", account.ProfileId, account.Username, null, $"{via}: {admin} ({before})");
        logger.Warning($"[Authenticator] {via} user '{admin}' forced '{account.Username}' offline (was: {before}).");
        return true;
    }

    /// <summary>Blocks or unblocks an account. Blocking ends its sessions at once, so the game is cut off too.</summary>
    public bool SetBlocked(string profileId, bool blocked, string admin, string via = "SIC")
    {
        if (store.GetAccount(profileId) is not { } account)
        {
            return false;
        }
        store.SetDisabled(account.ProfileId, blocked);
        if (blocked)
        {
            sessions.RevokeAll(account.ProfileId);
            sessions.RevokeServicesOf(account.ProfileId);
        }
        store.Audit(blocked ? "account_blocked" : "account_unblocked", account.ProfileId, account.Username, null, via + ": " + admin);
        logger.Warning($"[Authenticator] {via} user '{admin}' {(blocked ? "blocked" : "unblocked")} '{account.Username}'.");
        return true;
    }

    public const int MaxServiceIps = 8;

    /// <summary>
    /// The name a service token is stored with. Looking for tokens with the same name needs it, too. A name that went
    /// through it once must not change any more, so the space that a cut may leave at the end goes as well.
    /// </summary>
    public static string ServiceTokenName(string label)
    {
        string name = SptAuth.Shared.ConsoleChannel.Clean(label ?? "").Trim();
        if (name.Length > 40)
        {
            name = name[..(char.IsHighSurrogate(name[39]) ? 39 : 40)].TrimEnd();
        }
        return name.Length == 0 ? "service" : name;
    }

    /// <summary>
    /// New service token for an unattended client (e.g. a Fika headless client) of an enabled account. Needs at
    /// least one fixed address; the token is returned once and only its hash is stored.
    /// </summary>
    public (string? Token, string? Error, string Label, IReadOnlyList<string> Ips) IssueServiceToken(string profileId, string label, string addresses, string admin, string via = "SIC")
    {
        if (store.GetAccount(profileId) is not { Disabled: false } account)
        {
            return (null, "failed", label, []);
        }
        var ips = new List<string>();
        foreach (var part in addresses.Split([',', ' ', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!System.Net.IPAddress.TryParse(part, out var ip))
            {
                return (null, "service-bad-ip", label, []);
            }
            ip = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
            if (!ips.Contains(ip.ToString()))
            {
                ips.Add(ip.ToString());
            }
        }
        if (ips.Count is 0 or > MaxServiceIps)
        {
            return (null, "service-bad-ip", label, []);
        }
        string name = ServiceTokenName(label);

        if (sessions.IssueService(account.ProfileId, name, ips) is not { } token)
        {
            return (null, "failed", label, []);
        }
        store.Audit("service_token_issued", account.ProfileId, account.Username, null, $"{via}: {admin}; {name}; {string.Join(",", ips)}");
        logger.Warning($"[Authenticator] {via} user '{admin}' issued service token '{name}' for '{account.Username}', valid from {string.Join(", ", ips)}.");
        return (token, null, name, ips);
    }

    public bool RevokeServiceToken(string tokenHash, string admin, string via = "SIC")
    {
        if (sessions.RevokeService(tokenHash) is not { } removed)
        {
            return false;
        }
        var account = store.GetAccount(removed.ProfileId);
        store.Audit("service_token_revoked", removed.ProfileId, account?.Username, null, $"{via}: {admin}; {removed.Label}");
        logger.Info($"[Authenticator] {via} user '{admin}' revoked service token '{removed.Label}' of '{account?.Username ?? removed.ProfileId}'.");
        return true;
    }

    private Dictionary<string, string> ReadProfiles()
    {
        return saves.GetProfiles()
            .Where(p => !string.IsNullOrEmpty(p.Value.ProfileInfo?.Username))
            .ToDictionary(p => p.Key.ToString(), p => p.Value.ProfileInfo!.Username!);
    }
}
