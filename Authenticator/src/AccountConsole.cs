using System.Globalization;
using System.Text;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

/// <summary>
/// Console commands for the accounts (same actions as the SIC page): setup code, end sessions, block, unblock,
/// service tokens for unattended clients such as Fika headless clients.
/// Found by SptAuth.Server by convention (see <see cref="ProfileHistoryConsoleCommandProvider"/>).
/// A setup code is a secret: its reply line starts with "@secret ", so SPT AUTH Host shows it in a dialog and keeps it
/// out of its log file. The server's own log never gets the code, only the fact that one was issued.
/// A new service token is a secret too ("@secret Service token ..." or, with --json, "@secret @json servicetoken {...}").
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class AccountConsoleCommandProvider(AdminService admin, AuthStore store, AuthSettings settings, SaveServer saves, Sessions sessions, SicGuard sic, SecurityNotices notices)
{
    private const string Via = "Console";
    private const string Who = "server console";

    public string[] ConsoleCommandHelp() =>
    [
        "accounts|[--json]|Authenticator accounts: password set, blocked, active sessions",
        "setupcode|<profile>|New one-time setup code for an account (shown once, not logged)",
        "logout|<profile>|End all sessions of an account",
        "forceoffline|<profile>|Last resort: end all sessions and treat the player as offline at once (a running raid is lost)",
        "block|<profile>|Block an account and end its sessions",
        "unblock|<profile>|Unblock an account",
        "servicetoken|<profile> <ip[,ip]> [name] [--json]|New service token (e.g. Fika headless), replaces tokens of that profile with the same name",
        "servicetokens|[--json]|Service tokens: profile, name, allowed addresses, last use",
        "revoketokens|<profile>|Revoke all service tokens of a profile",
        "invite|<address> [--profile <profile>] [--hours N] [--nopin] [--json] [note]|New one-time invitation to this server (shown once, not logged)",
        "invites|[--json]|Invitations: open, used, expired, revoked",
        "revokeinvite|<#number>|Revoke an invitation",
        "requireinvite|<on or off>|New players need an invitation, or everybody may register",
        "security|[--since <id>] [--json]|Lockouts, new accounts, password resets, sign-ins from new addresses",
        "authstatus|[--json]|Protection, registration rule, web console password",
    ];

    public Task<string?> RunConsoleCommand(string name, string args)
    {
        string? answer = name.ToLowerInvariant() switch
        {
            "accounts" => Accounts(args.Trim().Equals("--json", StringComparison.OrdinalIgnoreCase)),
            "setupcode" => SetupCode(args.Trim()),
            "logout" => WithAccount(args.Trim(), (id, user) => admin.RevokeSessions(id, Who, Via) ? $"All sessions of {user} ended." : null),
            "forceoffline" => WithAccount(args.Trim(), (id, user) => admin.ForceOffline(id, Who, Via) ? $"{user} is offline now, all sessions ended." : null),
            "block" => WithAccount(args.Trim(), (id, user) => admin.SetBlocked(id, true, Who, Via) ? $"{user} is blocked, all sessions ended." : null),
            "unblock" => WithAccount(args.Trim(), (id, user) => admin.SetBlocked(id, false, Who, Via) ? $"{user} is unblocked." : null),
            "servicetoken" => ServiceToken(args),
            "servicetokens" => ServiceTokens(args.Trim().Equals("--json", StringComparison.OrdinalIgnoreCase)),
            "revoketokens" => WithAccount(args.Trim(), (id, user) =>
            {
                var mine = sessions.ServiceTokens().Where(t => t.ProfileId == id).ToList();
                int done = mine.Count(t => admin.RevokeServiceToken(t.TokenHash, Who, Via));
                return $"{done} service token(s) of {user} revoked.";
            }),
            "invite" => Invite(args),
            "invites" => Invites(args.Trim().Equals("--json", StringComparison.OrdinalIgnoreCase)),
            "revokeinvite" => long.TryParse(args.Trim().TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                ? admin.RevokeInvitation(number, Who, Via) ? $"Invitation #{number} revoked." : $"There is no unused invitation #{number}."
                : "Usage: revokeinvite <#number>",
            "requireinvite" => RequireInvite(args.Trim().ToLowerInvariant()),
            "security" => Security(args),
            "authstatus" => Status(args.Trim().Equals("--json", StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };
        return Task.FromResult(answer);
    }

    private string Accounts(bool json)
    {
        // same refresh as the SIC page: profiles made while the server runs appear at once
        var overview = admin.Load();
        var active = overview.Sessions.Where(s => !s.IsService).GroupBy(s => s.ProfileId).ToDictionary(g => g.Key, g => g.Count());
        if (json)
        {
            return "@json accounts " + JsonSerializer.Serialize(new
            {
                enabled = overview.Enabled,
                accounts = overview.Accounts.Select(a => new
                {
                    id = a.ProfileId,
                    user = a.Username,
                    password = a.HasPassword,
                    blocked = a.Disabled,
                    sessions = active.GetValueOrDefault(a.ProfileId),
                    playing = admin.Playing(a.ProfileId),
                    setupCodeUntil = a.SetupCodeExpiresUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    lastSignIn = a.LastSignInUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                }),
            });
        }
        if (overview.Accounts.Count == 0)
        {
            return "No accounts.";
        }
        var text = new StringBuilder(overview.Enabled ? "Accounts (protection on):" : "Accounts (protection off, config.json: Enabled):");
        int width = overview.Accounts.Max(a => a.Username.Length);
        foreach (var a in overview.Accounts.OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase))
        {
            string state = a.Disabled ? "blocked" : a.HasPassword ? "password set" : "waiting for setup";
            text.Append($"\n  {a.Username.PadRight(width)}  {state,-17}  sessions {active.GetValueOrDefault(a.ProfileId)}  {a.ProfileId}");
        }
        return text.ToString();
    }

    private string SetupCode(string key)
    {
        return WithAccount(key, (id, user) =>
        {
            if (store.GetAccount(id) is { Disabled: true })
            {
                return $"{user} is blocked; unblock the account first.";
            }
            if (admin.IssueSetupCode(id, Who, Via) is not { } issued)
            {
                return null;
            }
            string until = issued.ExpiresUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return $"@secret Setup code for {user}: {issued.Code} (valid until {until}, {settings.Options.SetupCodeHours} h). Older codes of this account no longer work.";
        });
    }

    private const string DefaultTokenName = "headless";

    private string ServiceToken(string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool json = words.RemoveAll(w => w.Equals("--json", StringComparison.OrdinalIgnoreCase)) > 0;
        string Fail(string error, string text) => json ? "@json servicetoken " + JsonSerializer.Serialize(new { error }) : text;
        if (words.Count < 2)
        {
            return Fail("usage", "Usage: servicetoken <profile> <ip[,ip]> [name] [--json]");
        }
        if (!settings.Options.Enabled)
        {
            return Fail("disabled", "The Authenticator is switched off (config.json: Enabled), service tokens are not used.");
        }
        string name = words.Count > 2 ? string.Join(' ', words.Skip(2)) : DefaultTokenName;
        string? secret = null;
        string answer = WithAccount(words[0], (id, user) =>
        {
            var old = sessions.ServiceTokens().Where(t => t.ProfileId == id && t.Label.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var (token, error) = admin.IssueServiceToken(id, name, words[1], Who, Via);
            if (token is null)
            {
                return Fail(error ?? "failed", error == "service-bad-ip"
                    ? $"Give 1 to {AdminService.MaxServiceIps} IP addresses, separated by commas (e.g. 127.0.0.1)."
                    : $"{user} is blocked or has no account.");
            }
            foreach (var t in old)
            {
                admin.RevokeServiceToken(t.TokenHash, Who, Via);
            }
            var issued = sessions.ServiceTokens().LastOrDefault(t => t.ProfileId == id);
            var ips = issued?.AllowedIps ?? [];
            secret = json
                ? "@secret @json servicetoken " + JsonSerializer.Serialize(new { profile = id, user, label = issued?.Label ?? name, ips, token, replaced = old.Count })
                : $"@secret Service token \"{issued?.Label ?? name}\" for {user}: {token} (only from {string.Join(", ", ips)}). "
                  + "Put it into HeadlessConfig.json as ProfileId." + (old.Count > 0 ? $" {old.Count} older token(s) with this name revoked." : "");
            return secret;
        });
        // WithAccount answers lookup errors itself; keep them machine-readable for the host
        return secret ?? (json && !answer.StartsWith("@json", StringComparison.Ordinal) ? Fail("no-profile", answer) : answer);
    }

    private string ServiceTokens(bool json)
    {
        var accounts = admin.Load().Accounts.ToDictionary(a => a.ProfileId, a => a.Username);
        var tokens = sessions.ServiceTokens();
        if (json)
        {
            return "@json servicetokens " + JsonSerializer.Serialize(tokens.Select(t => new
            {
                hash = t.TokenHash[..12],
                profile = t.ProfileId,
                user = accounts.GetValueOrDefault(t.ProfileId),
                label = t.Label,
                ips = t.AllowedIps,
                created = t.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                lastUsed = t.LastUsedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            }));
        }
        if (tokens.Count == 0)
        {
            return "No service tokens.";
        }
        var text = new StringBuilder("Service tokens:");
        foreach (var t in tokens)
        {
            string used = t.LastUsedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "never";
            text.Append($"\n  {accounts.GetValueOrDefault(t.ProfileId) ?? t.ProfileId}  \"{t.Label}\"  from {string.Join(",", t.AllowedIps)}  last used {used}");
        }
        return text.ToString();
    }

    private const string InviteUsage = "Usage: invite <address> [--profile <profile>] [--hours N] [--nopin] [--json] [note]";

    private string Invite(string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool json = words.RemoveAll(w => w.Equals("--json", StringComparison.OrdinalIgnoreCase)) > 0;
        bool pin = words.RemoveAll(w => w.Equals("--nopin", StringComparison.OrdinalIgnoreCase)) == 0;
        string Fail(string error, string text) => json ? "@json invite " + JsonSerializer.Serialize(new { error }) : text;
        // an option and its value; false when the value is missing
        bool Take(string option, out string? value)
        {
            value = null;
            int at = words.FindIndex(w => w.Equals(option, StringComparison.OrdinalIgnoreCase));
            if (at < 0) return true;
            if (at + 1 >= words.Count) return false;
            value = words[at + 1];
            words.RemoveRange(at, 2);
            return true;
        }
        if (!Take("--profile", out var profile) || !Take("--hours", out var hoursText) || words.Count == 0 || words.Any(w => w.StartsWith("--", StringComparison.Ordinal)))
        {
            return Fail("usage", InviteUsage);
        }
        int hours = 0;
        if (hoursText is not null && !int.TryParse(hoursText, NumberStyles.None, CultureInfo.InvariantCulture, out hours))
        {
            return Fail("bad-hours", InviteUsage);
        }
        string? profileId = null;
        if (profile is not null)
        {
            profileId = ProfileHistoryConsoleCommandProvider.Find(saves, profile);
            if (profileId is null)
            {
                return Fail("no-profile", $"No single profile \"{profile}\" (use the profile id from \"players\").");
            }
            admin.Load();
        }
        var (issued, error) = admin.Invite(words[0], profileId, hoursText is null ? null : hours, pin, string.Join(' ', words.Skip(1)), Who, Via);
        if (issued is null)
        {
            return Fail(error ?? "failed", error switch
            {
                "disabled" => "The Authenticator is switched off (config.json: Enabled), invitations are not used.",
                "bad-address" => "Give the address players use, e.g. 192.168.1.20:6969 or my.server.example:6969.",
                "bad-hours" => $"--hours takes 1 to {AuthOptions.MaxInvitationHours}.",
                "no-certificate" => "user/certs/server.crt is not readable; --nopin makes an invitation without the fingerprint.",
                "registration-closed" => "Registration is closed (config.json: AllowRegistration). An invitation for an existing profile works: --profile.",
                "blocked" => "This profile is blocked or has no account.",
                "bad-username" => "The name of this profile does not fit into an invitation (blanks or special characters). Give the player a setup code instead: setupcode <profile>.",
                "too-many" => "Too many open invitations; revoke some first (invites, revokeinvite).",
                _ => "Failed, see the server log.",
            });
        }
        string until = issued.ExpiresUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return json
            ? "@secret @json invite " + JsonSerializer.Serialize(new { id = issued.Id, text = issued.Text, address = issued.Address, until, user = issued.Username })
            : $"@secret Invitation{(issued.Id is { } id ? " #" + id : "")}{(issued.Username is { } user ? " for " + user : "")} (once, until {until}): {issued.Text}";
    }

    private string Invites(bool json)
    {
        var overview = admin.Load();
        var names = overview.Accounts.ToDictionary(a => a.ProfileId, a => a.Username);
        static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (json)
        {
            return "@json invites " + JsonSerializer.Serialize(new
            {
                required = overview.RequireInvitation,
                registration = overview.AllowRegistration,
                defaultHours = settings.Options.InvitationHours,
                invitations = overview.Invitations.Select(i => new
                {
                    id = i.Id,
                    note = i.Note,
                    state = i.State,
                    created = Local(i.CreatedUtc),
                    until = Local(i.ExpiresUtc),
                    user = i.ProfileId is { } p ? names.GetValueOrDefault(p) : null,
                }),
            });
        }
        if (overview.Invitations.Count == 0)
        {
            return "No invitations.";
        }
        var text = new StringBuilder("Invitations:");
        foreach (var i in overview.Invitations)
        {
            text.Append($"\n  #{i.Id}  {i.State,-8}  until {Local(i.ExpiresUtc)}  {(i.ProfileId is { } p ? names.GetValueOrDefault(p) ?? p : "")}".TrimEnd());
            // in this form SPT AUTH Host leaves the note out of its support package
            if (i.Note is { Length: > 0 }) text.Append($"  note \"{i.Note}\"");
        }
        return text.ToString();
    }

    private string RequireInvite(string value)
    {
        if (value is not ("on" or "off"))
        {
            return $"New players {(settings.Options.RequireInvitation ? "need an invitation" : "may register without an invitation")}. Usage: requireinvite <on or off>";
        }
        return admin.RequireInvitation(value == "on", Who, Via) is { } problem
            ? "config.json could not be written: " + problem
            : value == "on" ? "New players need an invitation now." : "Everybody who reaches the server may register now.";
    }

    private string Security(string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool json = words.RemoveAll(w => w.Equals("--json", StringComparison.OrdinalIgnoreCase)) > 0;
        long since = 0;
        if (words.Count != 0 && !(words.Count == 2 && words[0].Equals("--since", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out since)))
        {
            return "Usage: security [--since <id>] [--json]";
        }
        var (list, newest) = notices.Since(since);
        const int Shown = 50;
        var last = SecurityNotices.Newest(list, Shown);
        if (json)
        {
            return "@json securitylog " + JsonSerializer.Serialize(new { newest, total = list.Count, notices = last.Select(SecurityNotices.Payload) });
        }
        if (last.Count == 0)
        {
            return "No security notices.";
        }
        var text = new StringBuilder("Security notices:");
        foreach (var n in last)
        {
            text.Append($"\n  #{n.Id}  {n.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}  {n.Event}  {n.User ?? (n.ProfileId is null && n.Detail == "user" ? "unknown name" : "")}  {n.Ip}  {n.Detail}".TrimEnd());
        }
        return text.ToString();
    }

    private string Status(bool json)
    {
        var o = settings.Options;
        if (json)
        {
            return "@json authstatus " + JsonSerializer.Serialize(new
            {
                enabled = o.Enabled,
                registration = o.AllowRegistration,
                invitation = o.RequireInvitation,
                undecided = settings.InvitationUndecided,
                sicLocked = sic.Locked,
                sicProblem = sic.Problem,
            });
        }
        string registration = !o.AllowRegistration ? "closed" : o.RequireInvitation ? "with invitation" : "open for everyone";
        return $"Protection: {(o.Enabled ? "on" : "OFF")}\nRegistration: {registration}\nWeb console (SIC): "
            + (sic.Locked ? "starting password still in use, accepted on this machine only until it is changed" : sic.Problem switch
            {
                "open" => "OPEN to everybody, sign-in is switched off in http.json (webAuthenticationConfig.enabled)",
                "starting" => "starting password still in use and accepted from everywhere (config.json: ProtectSicDefaultUser)",
                _ => settings.Options.ProtectSicDefaultUser ? "starting passwords (the shipped one, the one in http.json) work on this machine only"
                    : "no restriction by this mod (config.json: ProtectSicDefaultUser); accounts under a former name may still have the starting password",
            });
    }

    private string WithAccount(string key, Func<string, string, string?> action)
    {
        if (key.Length == 0)
        {
            return "Usage: <command> <profile>";
        }
        if (ProfileHistoryConsoleCommandProvider.Find(saves, key) is not { } id)
        {
            return $"No single profile \"{key}\" (use the profile id from \"players\").";
        }
        // an account row exists for every profile with a user name; sync first like the SIC page
        admin.Load();
        if (store.GetAccount(id) is not { } account)
        {
            return $"Profile {id} has no Authenticator account.";
        }
        return action(account.ProfileId, account.Username) ?? "Failed, see the server log.";
    }
}
