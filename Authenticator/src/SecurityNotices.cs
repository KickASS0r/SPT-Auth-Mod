using System.Net;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SptAuth.Shared;

namespace Authenticator;

/// <summary>One thing the server owner should know about; Id is its number in the audit log.</summary>
public sealed record SecurityNotice(long Id, string Event, string? ProfileId, string? User, string? Ip, DateTime TimeUtc, string? Detail);

/// <summary>
/// Tells SPT AUTH Host about lockouts, new accounts, password resets and sign-ins from a new address, one line
/// "@json security {...}" each. The audit log stays complete; here the same thing is told once per 15 minutes and at most
/// 6 notices per minute go out, so nobody can flood the owner. Sign-ins from a new address and changed passwords have their
/// own 6, at most 3 for one account, so a flood of the others does not hide them. A name that belongs to no account is never passed on:
/// some people type their password into the name field.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SecurityNotices(AuthSettings settings, AuthStore store, ISptLogger<SecurityNotices> logger)
{
    public const string NewAddress = "new_address";
    private static readonly string[] Events = ["lockout", "register", "reset_requested", "password_reset", NewAddress];

    /// <summary>Only somebody with a password or a code of the account causes these.</summary>
    private static readonly string[] Important = ["password_reset", NewAddress];

    private static readonly TimeSpan Repeat = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private const int MaxPerWindow = 6;
    private const int MaxPerAccount = 3;
    private const int MaxKeys = 5000;
    private const int MaxRows = 1000;

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _told = new(StringComparer.Ordinal);
    private readonly Queue<(DateTime Time, string? Account)> _sent = new(), _sentImportant = new();
    private int _heldBack;

    private SecurityNoticeOptions Options => settings.Options.SecurityNotices;

    /// <summary>Writes the audit entry and tells the owner.</summary>
    public void Report(string eventName, string? profileId, string? username, string? ip, string? detail = null)
    {
        long id = store.Audit(eventName, profileId, username, ip, detail);
        if (!Wanted(eventName, profileId))
        {
            return;
        }
        var notice = new SecurityNotice(id, eventName, profileId, profileId is null ? null : username, ip, DateTime.UtcNow, detail);
        bool startTimer = false;
        lock (_lock)
        {
            var now = notice.TimeUtc;
            string key = Key(notice);
            if (_told.TryGetValue(key, out var last) && now - last < Repeat)
            {
                return;
            }
            if (_told.Count > MaxKeys)
            {
                foreach (var old in _told.Where(t => now - t.Value >= Repeat).Select(t => t.Key).ToList()) _told.Remove(old);
            }
            _told[key] = now;
            var sent = IsImportant(notice) ? _sentImportant : _sent;
            while (sent.Count > 0 && now - sent.Peek().Time >= Window) sent.Dequeue();
            if (sent.Count >= MaxPerWindow || (sent == _sentImportant && sent.Count(n => n.Account == profileId) >= MaxPerAccount))
            {
                startTimer = _heldBack++ == 0;
                notice = null;
            }
            else
            {
                sent.Enqueue((now, profileId));
            }
        }
        if (notice is not null)
        {
            Write(notice);
        }
        else if (startTimer)
        {
            _ = TellHeldBackAsync();
        }
    }

    /// <summary>A sign-in that worked; call it before the audit log gets the "login" entry.</summary>
    public void SignedIn(Account account, IPAddress ip)
    {
        if (!Options.Enabled || !Options.NewAddress)
        {
            return;
        }
        string address = Http.RateKey(ip);
        var known = store.SignInAddresses(account.ProfileId);
        if (known.Count == 0 || known.Any(a => IPAddress.TryParse(a, out var earlier) && Http.RateKey(earlier) == address))
        {
            return;
        }
        logger.Warning($"[Authenticator] {account.Username} signed in from a new address: {ip}");
        Report(NewAddress, account.ProfileId, account.Username, ip.ToString());
    }

    /// <summary>
    /// What happened after audit entry <paramref name="since"/>, oldest first and without the repetitions, plus the number
    /// of the newest entry. For a host that was not running meanwhile.
    /// </summary>
    public (List<SecurityNotice> Notices, long Newest) Since(long since)
    {
        var told = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var result = new List<SecurityNotice>();
        // the important ones a second time on their own: MaxRows of the others must not push them out
        var rows = store.GetNotices(Events, MaxRows).Concat(store.GetNotices(Important, MaxRows)).DistinctBy(n => n.Id).OrderBy(n => n.Id);
        foreach (var notice in rows.Where(n => Wanted(n.Event, n.ProfileId)))
        {
            string key = Key(notice);
            if (told.TryGetValue(key, out var last) && notice.TimeUtc - last < Repeat)
            {
                continue;
            }
            told[key] = notice.TimeUtc;
            if (notice.Id > since)
            {
                result.Add(notice);
            }
        }
        return (result, store.LastAuditId());
    }

    /// <summary>The newest <paramref name="count"/> for display; up to half of them are kept for the important ones.</summary>
    public static List<SecurityNotice> Newest(List<SecurityNotice> list, int count)
    {
        if (list.Count <= count)
        {
            return list;
        }
        var kept = list.Where(IsImportant).TakeLast(count / 2).Select(n => n.Id).ToHashSet();
        kept.UnionWith(list.Where(n => !kept.Contains(n.Id)).TakeLast(count - kept.Count).Select(n => n.Id).ToList());
        return list.Where(n => kept.Contains(n.Id)).ToList();
    }

    private static bool IsImportant(SecurityNotice n) => Important.Contains(n.Event);

    public static object Payload(SecurityNotice n) => new
    {
        id = n.Id,
        @event = n.Event,
        profile = n.ProfileId,
        user = n.User,
        ip = n.Ip,
        time = n.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        detail = n.Detail,
    };

    private bool Wanted(string eventName, string? profileId) => Options.Enabled
        && (eventName != NewAddress || Options.NewAddress)
        && (eventName != "reset_requested" || profileId is not null);

    private static string Key(SecurityNotice n)
    {
        string address = IPAddress.TryParse(n.Ip, out var ip) ? Http.RateKey(ip) : n.Ip ?? "";
        // a second address of the same account is news here; for the rest the account decides, if there is one
        string who = IsImportant(n) ? n.ProfileId + "|" + address : n.ProfileId ?? address;
        return n.Event + ":" + who;
    }

    private async Task TellHeldBackAsync()
    {
        await Task.Delay(Window);
        int count;
        lock (_lock)
        {
            (count, _heldBack) = (_heldBack, 0);
            _sent.Enqueue((DateTime.UtcNow, null));
        }
        WriteLine(JsonSerializer.Serialize(new { id = store.LastAuditId(), @event = "more", count }));
    }

    private static void Write(SecurityNotice notice) => WriteLine(JsonSerializer.Serialize(Payload(notice)));

    private static void WriteLine(string json)
    {
        // only a program that started the server reads these lines; a plain console window has the log
        if (Console.IsOutputRedirected)
        {
            ConsoleChannel.WriteLine("@json security " + json);
        }
    }
}
