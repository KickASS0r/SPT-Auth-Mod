using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using SPTarkov.DI.Annotations;

namespace Authenticator;

public sealed class SessionState(string tokenHash, string profileId, string ip, DateTime createdUtc, DateTime lastSeenUtc, bool isService = false)
{
    /// <summary>Resolved from a service token (unattended client), not from a password sign-in</summary>
    public bool IsService { get; } = isService;
    public string TokenHash { get; } = tokenHash;
    public string ProfileId { get; } = profileId;
    public string Ip { get; } = ip;
    public DateTime CreatedUtc { get; } = createdUtc;
    public DateTime LastSeenUtc { get; set; } = lastSeenUtc;
    public DateTime PersistedUtc { get; set; } = lastSeenUtc;
}

/// <summary>
/// Service token for an unattended client such as a headless game client (Fika). Same format as a session token,
/// so it works as PHPSESSID and in WebSocket URLs, but it has no idle or age limit. Instead it is only valid from
/// the addresses listed when it was issued, works only for game routes (never for the account API) and is
/// revoked by hand in the admin page or when its account is blocked.
/// </summary>
public sealed class ServiceToken(string tokenHash, string profileId, string label, IReadOnlyList<string> allowedIps, DateTime createdUtc, DateTime? lastUsedUtc)
{
    public string TokenHash { get; } = tokenHash;
    public string ProfileId { get; } = profileId;
    public string Label { get; } = label;
    public IReadOnlyList<string> AllowedIps { get; } = allowedIps;
    public DateTime CreatedUtc { get; } = createdUtc;
    public DateTime? LastUsedUtc { get; set; } = lastUsedUtc;
    public DateTime PersistedUtc { get; set; } = lastUsedUtc ?? DateTime.MinValue;
    public string? LastIp { get; set; }
}

/// <summary>
/// Session tokens. The token replaces the profile ID as PHPSESSID: 12 random bytes (96 bit) as 24 hex chars,
/// because the server parses the cookie as a MongoId before any listener sees it. Only the SHA-256 of a
/// token is kept (memory and database), so a stolen database holds no usable token.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class Sessions
{
    private readonly ConcurrentDictionary<string, SessionState> _byHash = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ServiceToken> _services = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<HttpContext>> _sockets = new(StringComparer.Ordinal);
    // Issuing and ending sessions exclude each other, so nothing is issued for an account that is being blocked or whose
    // password is being changed. Order of locks: this one, then the store's.
    private readonly Lock _change = new();
    private readonly AuthStore _store;
    private readonly AuthSettings _settings;
    private int _loaded;

    public Sessions(AuthStore store, AuthSettings settings)
    {
        _store = store;
        _settings = settings;
    }

    private AuthOptions Options => _settings.Options;

    public void LoadFromStore()
    {
        if (Interlocked.Exchange(ref _loaded, 1) != 0)
        {
            return;
        }
        foreach (var stored in _store.LoadSessions())
        {
            var state = new SessionState(stored.TokenHash, stored.ProfileId, stored.Ip, stored.CreatedUtc, stored.LastSeenUtc);
            if (IsExpired(state, DateTime.UtcNow))
            {
                _store.DeleteSession(stored.TokenHash);
                continue;
            }
            _byHash[stored.TokenHash] = state;
        }
        foreach (var stored in _store.LoadServiceTokens())
        {
            _services[stored.TokenHash] = new ServiceToken(stored.TokenHash, stored.ProfileId, stored.Label,
                SplitIps(stored.AllowedIps), stored.CreatedUtc, stored.LastUsedUtc);
        }
    }

    /// <summary>
    /// New session, or null when the account was blocked, removed or got another password since it was checked
    /// (<paramref name="checkedHash"/> is the password hash the sign-in was checked against).
    /// </summary>
    public string? TryIssue(string profileId, string checkedHash, IPAddress ip)
    {
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        lock (_change)
        {
            if (_store.GetAccount(profileId) is not { Disabled: false } account || account.PasswordHash != checkedHash)
            {
                return null;
            }
            var now = DateTime.UtcNow;
            var state = new SessionState(Hash(token), profileId, ip.ToString(), now, now);
            _store.InsertSession(new StoredSession(state.TokenHash, profileId, state.Ip, now, now));
            _byHash[state.TokenHash] = state;
        }
        return token;
    }

    /// <summary>
    /// Valid, unexpired token from the allowed IP; refreshes the idle timer. With allowService, a service token from
    /// one of its listed addresses counts too (game routes and WebSockets only, never the account API).
    /// </summary>
    public bool TryResolve(string? token, IPAddress? ip, out SessionState session, bool allowService = false)
    {
        session = null!;
        if (string.IsNullOrEmpty(token) || token.Length != 24 || ip is null)
        {
            return false;
        }
        string hash = Hash(token);
        if (!_byHash.TryGetValue(hash, out var state))
        {
            return allowService && TryResolveService(hash, ip, out session);
        }

        var now = DateTime.UtcNow;
        if (IsExpired(state, now))
        {
            Remove(state.TokenHash);
            return false;
        }
        if (Options.BindSessionToIp && state.Ip != ip.ToString())
        {
            return false;
        }

        state.LastSeenUtc = now;
        if (now - state.PersistedUtc > TimeSpan.FromMinutes(1))
        {
            state.PersistedUtc = now;
            _store.TouchSession(state.TokenHash, now);
        }
        session = state;
        return true;
    }

    private bool TryResolveService(string hash, IPAddress ip, out SessionState session)
    {
        session = null!;
        if (!_services.TryGetValue(hash, out var service))
        {
            return false;
        }
        string address = ip.ToString();
        if (!service.AllowedIps.Contains(address, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        service.LastUsedUtc = now;
        service.LastIp = address;
        if (now - service.PersistedUtc > TimeSpan.FromMinutes(1))
        {
            service.PersistedUtc = now;
            _store.TouchServiceToken(hash, now);
        }
        session = new SessionState(hash, service.ProfileId, address, service.CreatedUtc, now, isService: true);
        return true;
    }

    /// <summary>
    /// New service token; returns the token, which is shown once and stored only as its hash. Null when the account is
    /// blocked or gone.
    /// </summary>
    public string? IssueService(string profileId, string label, IReadOnlyList<string> allowedIps)
    {
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        lock (_change)
        {
            if (_store.GetAccount(profileId) is not { Disabled: false })
            {
                return null;
            }
            var now = DateTime.UtcNow;
            var service = new ServiceToken(Hash(token), profileId, label, allowedIps, now, null);
            _store.InsertServiceToken(new StoredServiceToken(service.TokenHash, profileId, label, string.Join(",", allowedIps), now, null));
            _services[service.TokenHash] = service;
        }
        return token;
    }

    /// <summary>Is this address listed on at least one service token? (machines that run e.g. a Fika headless client)</summary>
    public bool IsServiceHost(IPAddress? ip)
    {
        if (ip is null)
        {
            return false;
        }
        string address = ip.ToString();
        return _services.Values.Any(s => s.AllowedIps.Contains(address, StringComparer.OrdinalIgnoreCase));
    }

    public List<ServiceToken> ServiceTokens()
    {
        return _services.Values.OrderBy(s => s.CreatedUtc).ToList();
    }

    public ServiceToken? RevokeService(string tokenHash)
    {
        ServiceToken? removed;
        lock (_change)
        {
            _store.DeleteServiceToken(tokenHash);
            _services.TryRemove(tokenHash, out removed);
        }
        CloseSockets([tokenHash]);
        return removed;
    }

    public void RevokeServicesOf(string profileId)
    {
        List<string> ended;
        lock (_change)
        {
            ended = _services.Values.Where(s => s.ProfileId == profileId).Select(s => s.TokenHash).ToList();
            foreach (var hash in ended)
            {
                _services.TryRemove(hash, out _);
            }
            _store.DeleteServiceTokensOf(profileId);
        }
        CloseSockets(ended);
    }

    private static List<string> SplitIps(string value)
    {
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>For server-built URLs that carry the profile ID (WebSocket): is this profile logged in from this IP?</summary>
    public bool HasActiveSession(string profileId, IPAddress? ip)
    {
        if (ip is null)
        {
            return false;
        }
        var now = DateTime.UtcNow;
        return _byHash.Values.Any(s => s.ProfileId == profileId && !IsExpired(s, now) && (!Options.BindSessionToIp || s.Ip == ip.ToString()));
    }

    /// <summary>Is there any session or service token left with which a client of this profile gets through?</summary>
    public bool HasAccess(string profileId)
    {
        var now = DateTime.UtcNow;
        return _byHash.Values.Any(s => s.ProfileId == profileId && !IsExpired(s, now)) || _services.Values.Any(s => s.ProfileId == profileId);
    }

    /// <summary>Unexpired sessions, for the admin page (no tokens, only their owners and addresses).</summary>
    public List<SessionState> Active()
    {
        var now = DateTime.UtcNow;
        return _byHash.Values.Where(s => !IsExpired(s, now)).OrderByDescending(s => s.LastSeenUtc).ToList();
    }

    public void Revoke(string token)
    {
        Remove(Hash(token));
    }

    public void RevokeAll(string profileId, string? exceptToken = null)
    {
        string? keep = exceptToken is null ? null : Hash(exceptToken);
        List<string> ended;
        lock (_change)
        {
            ended = _byHash.Values.Where(s => s.ProfileId == profileId && s.TokenHash != keep).Select(s => s.TokenHash).ToList();
            foreach (var hash in ended)
            {
                _byHash.TryRemove(hash, out _);
            }
            _store.DeleteSessionsOf(profileId, keep);
        }
        CloseSockets(ended);
    }

    private void Remove(string tokenHash)
    {
        lock (_change)
        {
            _byHash.TryRemove(tokenHash, out _);
            _store.DeleteSession(tokenHash);
        }
        CloseSockets([tokenHash]);
    }

    // ---------- open WebSockets: they are only checked when they open, so they end with their token ----------

    public void AttachSocket(SessionState session, HttpContext context)
    {
        lock (_sockets)
        {
            if (!_sockets.TryGetValue(session.TokenHash, out var open))
            {
                _sockets[session.TokenHash] = open = [];
            }
            open.Add(context);
        }
    }

    public void DetachSocket(SessionState session, HttpContext context)
    {
        lock (_sockets)
        {
            if (_sockets.TryGetValue(session.TokenHash, out var open) && open.Remove(context) && open.Count == 0)
            {
                _sockets.Remove(session.TokenHash);
            }
        }
    }

    /// <summary>
    /// Ends sessions that reached their maximum age while a socket was open. A quiet socket is left alone: the idle limit
    /// is about requests, and service tokens have no limit.
    /// </summary>
    public void CloseAgedSockets()
    {
        List<string> open;
        lock (_sockets)
        {
            open = _sockets.Keys.ToList();
        }
        var now = DateTime.UtcNow;
        foreach (var hash in open)
        {
            if (_byHash.TryGetValue(hash, out var state) ? now - state.CreatedUtc > TimeSpan.FromHours(Options.SessionMaxHours) : !_services.ContainsKey(hash))
            {
                Remove(hash);
            }
        }
    }

    private void CloseSockets(IEnumerable<string> tokenHashes)
    {
        List<HttpContext> closing = [];
        lock (_sockets)
        {
            foreach (var hash in tokenHashes)
            {
                if (_sockets.TryGetValue(hash, out var open))
                {
                    closing.AddRange(open);
                }
            }
        }
        // outside the locks: aborting runs the server's own cleanup
        foreach (var context in closing)
        {
            try
            {
                context.Abort();
            }
            catch (ObjectDisposedException)
            {
                // closed by itself in the meantime
            }
        }
    }

    private bool IsExpired(SessionState state, DateTime now)
    {
        return now - state.LastSeenUtc > TimeSpan.FromMinutes(Options.SessionIdleMinutes)
            || now - state.CreatedUtc > TimeSpan.FromHours(Options.SessionMaxHours);
    }

    public static string Hash(string secret)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }
}

/// <summary>Counts failures per key in a sliding window and locks the key for a while once the limit is hit.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class Throttle(AuthSettings settings)
{
    private sealed class Bucket
    {
        public readonly Queue<DateTime> Failures = new();
        public DateTime LockedUntilUtc;
    }

    private const int MaxBuckets = 20_000;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    public bool IsLocked(string key, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        if (!_buckets.TryGetValue(key, out var bucket))
        {
            return false;
        }
        lock (bucket)
        {
            var left = bucket.LockedUntilUtc - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return false;
            }
            retryAfterSeconds = (int)Math.Ceiling(left.TotalSeconds);
            return true;
        }
    }

    /// <returns>true when this failure started a lockout</returns>
    public bool Fail(string key, int limit)
    {
        var now = DateTime.UtcNow;
        var window = TimeSpan.FromMinutes(settings.Options.FailureWindowMinutes);
        if (_buckets.Count > MaxBuckets)
        {
            Prune(now, window);
        }
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket());
        lock (bucket)
        {
            bucket.Failures.Enqueue(now);
            while (bucket.Failures.Count > 0 && now - bucket.Failures.Peek() > window)
            {
                bucket.Failures.Dequeue();
            }
            if (bucket.Failures.Count < limit)
            {
                return false;
            }
            bucket.LockedUntilUtc = now.AddMinutes(settings.Options.LockoutMinutes);
            bucket.Failures.Clear();
            return true;
        }
    }

    /// <summary>Keys contain names a client makes up, so entries without effect must not pile up.</summary>
    private void Prune(DateTime now, TimeSpan window)
    {
        foreach (var (key, bucket) in _buckets)
        {
            lock (bucket)
            {
                if (bucket.LockedUntilUtc <= now && (bucket.Failures.Count == 0 || now - bucket.Failures.Last() > window))
                {
                    _buckets.TryRemove(key, out _);
                }
            }
        }
    }

    public void Reset(string key)
    {
        _buckets.TryRemove(key, out _);
    }
}
