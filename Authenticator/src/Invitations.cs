using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Spt.Config;
using SptAuth.Shared;

namespace Authenticator;

public sealed record StoredInvitation(long Id, string? Note, DateTime CreatedUtc, DateTime ExpiresUtc, DateTime? UsedUtc, string? ProfileId, DateTime? RevokedUtc)
{
    public string State => ProfileId is not null ? "used" : RevokedUtc is not null ? "revoked" : UsedUtc is not null ? "used" : ExpiresUtc <= DateTime.UtcNow ? "expired" : "open";
}

/// <summary>A new invitation; Text is a secret and shown once.</summary>
public sealed record IssuedInvitation(long? Id, string Text, string Address, DateTime ExpiresUtc, string? Username);

/// <summary>
/// Invitations: a one-time code with the server's address and certificate fingerprint in one line of text. Without a
/// profile it lets a new player register, with one it wraps the setup code of that profile. Only the hash is stored.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class Invitations(AuthSettings settings, AuthStore store, CoreConfig core, ISptLogger<Invitations> logger)
{
    public const int MaxNote = 60;
    private const int MaxOpen = 200;

    public AuthOptions Options => settings.Options;

    /// <summary>Its own prefix, so an invitation is never a valid setup code and the other way round.</summary>
    public static string Hash(string code)
    {
        return Sessions.Hash("invite:" + new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant());
    }

    /// <summary>Creates an invitation, or says why not: disabled, bad-address, bad-hours, no-certificate, registration-closed, blocked, bad-username, too-many.</summary>
    public (IssuedInvitation? Issued, string? Error) Create(string address, string? profileId, int? hours, bool pin, string? note, string by)
    {
        if (!Options.Enabled)
        {
            return (null, "disabled");
        }
        if (InviteText.NormalizeAddress(address) is not { } target)
        {
            return (null, "bad-address");
        }
        int valid = hours ?? (profileId is null ? Options.InvitationHours : Options.SetupCodeHours);
        if (valid is < 1 or > AuthOptions.MaxInvitationHours)
        {
            return (null, "bad-hours");
        }
        string? fingerprint = null;
        if (pin && (fingerprint = Fingerprint()) is null)
        {
            return (null, "no-certificate");
        }

        var expires = DateTime.UtcNow.AddHours(valid);
        string code = SetupCodes.Create();
        long? id = null;
        string? username = null;
        if (profileId is not null)
        {
            if (store.GetAccount(profileId) is not { Disabled: false } account)
            {
                return (null, "blocked");
            }
            username = account.Username;
            if (!InviteText.GoodUsername(username))
            {
                // the launcher would refuse the text, and the old setup code would be gone
                return (null, "bad-username");
            }
            store.ReplaceSetupCode(account.ProfileId, SetupCodes.Hash(code), expires);
            store.Audit("setup_code_issued", account.ProfileId, account.Username, null, by + "; invitation");
            logger.Warning($"[Authenticator] {by} issued an invitation with a setup code for '{account.Username}'.");
        }
        else
        {
            if (!Options.AllowRegistration)
            {
                return (null, "registration-closed");
            }
            if (store.GetInvitations(int.MaxValue).Count(i => i.State == "open") >= MaxOpen)
            {
                return (null, "too-many");
            }
            note = ConsoleChannel.Clean(note ?? "").Trim();
            note = note.Length == 0 ? null : note.Length > MaxNote ? note[..MaxNote] : note;
            id = store.AddInvitation(Hash(code), note, expires);
            store.Audit("invitation_created", null, null, null, $"#{id}; {by}");
            logger.Info($"[Authenticator] {by} created invitation #{id} (valid until {expires.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}).");
        }

        string name = ConsoleChannel.Clean(core.ServerName ?? "").Trim();
        if (name.Length > InviteText.MaxServerName) name = name[..InviteText.MaxServerName];
        string text = InviteText.Write(new Invitation(name, target, fingerprint, code, expires, username));
        return (new IssuedInvitation(id, text, target, expires, username), null);
    }

    public bool Revoke(long id, string by)
    {
        if (!store.RevokeInvitation(id))
        {
            return false;
        }
        store.Audit("invitation_revoked", null, null, null, $"#{id}; {by}");
        logger.Info($"[Authenticator] {by} revoked invitation #{id}.");
        return true;
    }

    /// <summary>Open invitations first, then the newest others.</summary>
    public List<StoredInvitation> List(int others = 50)
    {
        var all = store.GetInvitations(1000);
        return [.. all.Where(i => i.State == "open"), .. all.Where(i => i.State != "open").Take(others)];
    }

    /// <summary>SHA-256 of the certificate the server shows, the way the launcher compares it. Public data.</summary>
    private string? Fingerprint()
    {
        // user/mods/Authenticator -> user/certs
        string file = Path.GetFullPath(Path.Combine(settings.Paths.ModDirectory, "..", "..", "certs", "server.crt"));
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(file);
            return certificate.GetCertHashString(HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.Warning($"[Authenticator] Certificate for the invitation not readable: {ex.Message}");
            return null;
        }
    }
}
