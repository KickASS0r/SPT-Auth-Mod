using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Servers.Http;
using SptAuth.Shared;
using SptAuth.Sync;

namespace SptAuth.Server;

/// <summary>
/// Mod sync of SPT AUTH (replaces NarcoNet). The server hands out client files from its own game folder (the folder that
/// holds SPT_Runtime) by the rules in sync.json; SPT AUTH fetches them before the game starts. Download only, only folders
/// below BepInEx/plugins, BepInEx/patchers and BepInEx/config, only for a signed-in client.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ModSync(SaveServer saves, IServiceProvider services) : IOnLoad
{
    public const string Prefix = "[SPT AUTH] ";
    private readonly HashCache _hashes = new();
    private readonly object _lock = new();
    private SyncConfig _config = SyncConfig.Default();
    private DateTime _configTime;
    /// <summary>State of sync.json whose error was already named, so that not every request repeats it.</summary>
    private DateTime? _errorTold;
    private bool _rulesRead;
    /// <summary>For each client kind what was missing in its last list.</summary>
    private readonly Dictionary<string, List<string>> _skippedTold = [];
    private readonly Dictionary<string, (SyncManifest Manifest, DateTime Built, Dictionary<string, SyncFile> Files)> _manifests = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Transfer> _transfers = new();
    private Func<HttpContext, string?>? _access;
    private bool _accessLooked;
    private readonly object _accessLock = new();

    public string ModFolder { get; } = Path.GetDirectoryName(typeof(ModSync).Assembly.Location)!;
    public string ConfigFile => Path.Combine(ModFolder, "sync.json");
    /// <summary>The folder that holds SPT_Runtime: the server's own game install.</summary>
    public string GameRoot { get; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public bool Available => Directory.Exists(Path.Combine(GameRoot, "BepInEx"));

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(ConfigFile))
            {
                var config = SyncConfig.Default();
                string imported = ImportNarcoNet(config);
                config.Save(ConfigFile);
                Console.WriteLine(Prefix + "Mod sync: created sync.json" + imported);
            }
            ReloadIfChanged();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _config = new SyncConfig { Enabled = false };
            Unreadable(ex);
        }
        if (!Available) Console.WriteLine(Prefix + "Mod sync: no BepInEx folder next to SPT_Runtime, nothing to hand out.");
        else if (_config.Enabled)
        {
            Console.WriteLine(Prefix + $"Mod sync on: {string.Join(", ", SyncRules.SyncFolders(_config.Paths))} from {GameRoot}");
            // hash everything once in the background so the first client does not wait
            _ = Task.Run(() => { try { Manifest("player"); Manifest("headless"); } catch (Exception ex) { Console.Error.WriteLine(Prefix + "Mod sync: " + ex.Message); } });
        }
        return Task.CompletedTask;
    }

    private void ReloadIfChanged()
    {
        if (!File.Exists(ConfigFile)) return;
        var time = File.GetLastWriteTimeUtc(ConfigFile);
        if (time == _configTime) return;
        SyncConfig config;
        try { config = SyncConfig.Load(ConfigFile); }
        catch (JsonException)
        {
            // the same content fails again: wait until the file changes. A locked file is tried again.
            _configTime = time;
            throw;
        }
        lock (_lock)
        {
            _rulesRead = true;
            _errorTold = null;
            _config = config;
            _configTime = time;
            _manifests.Clear();
        }
        var rejected = SyncRules.RejectedFolders(config.Paths);
        if (config.Enabled && rejected.Count > 0)
            Console.WriteLine(Prefix + ConsoleChannel.Clean($"Mod sync warning: not synced, only folders in {string.Join(", ", SyncRules.AllowedRoots)} are possible: {string.Join(", ", rejected)}"));
    }

    public SyncConfig Config
    {
        get
        {
            try { ReloadIfChanged(); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Unreadable(ex);
            }
            return _config;
        }
    }

    private void Unreadable(Exception ex)
    {
        var time = File.GetLastWriteTimeUtc(ConfigFile);
        lock (_lock)
        {
            if (_errorTold == time) return;
            _errorTold = time;
        }
        Console.Error.WriteLine(Prefix + ConsoleChannel.Clean($"Mod sync: sync.json unreadable, {(_rulesRead ? "keeping the previous rules" : "sync is off until the file is corrected")}: {ex.Message}"));
    }

    /// <summary>Once for each entry: what clients do not get although it is here.</summary>
    private void TellSkipped(string profile, List<string> skipped)
    {
        List<string> fresh;
        lock (_lock)
        {
            fresh = skipped.Where(s => !_skippedTold.Values.Any(told => told.Contains(s))).ToList();
            // readable again: named anew if it happens once more
            _skippedTold[profile] = skipped;
        }
        if (fresh.Count > 0)
            Console.WriteLine(Prefix + ConsoleChannel.Clean($"Mod sync warning: not handed out, clients keep what they have (locked, no rights or an unusable name): {string.Join(", ", fresh.Take(5))}{(fresh.Count > 5 ? $" and {fresh.Count - 5} more" : "")}"));
    }

    /// <summary>Manifest for one client kind; rebuilt when older than 15 s (unchanged files come from the hash cache).</summary>
    public SyncManifest Manifest(string profile)
    {
        var config = Config;
        lock (_lock)
        {
            if (_manifests.TryGetValue(profile, out var known) && DateTime.UtcNow - known.Built < TimeSpan.FromSeconds(15)) return known.Manifest;
        }
        var manifest = SyncRules.BuildManifest(GameRoot, config, profile, _hashes);
        TellSkipped(profile, manifest.Skipped);
        // Linux can hold two names that differ only in case; clients on Windows cannot, so the first one counts
        manifest.Files = manifest.Files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var files = manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        lock (_lock) _manifests[profile] = (manifest, DateTime.UtcNow, files);
        return manifest;
    }

    public SyncFile? Find(string profile, string relative)
    {
        Manifest(profile);
        lock (_lock) return _manifests.TryGetValue(profile, out var m) && m.Files.TryGetValue(relative, out var f) ? f : null;
    }

    // ------------------------------------------------------------------ access

    /// <summary>
    /// Profile ID of the signed-in client, or null. The Authenticator decides when it is there (type named
    /// "SyncAccessProvider" with <c>string? ResolveSyncProfile(HttpContext)</c>: null = rejected, "*" = not responsible).
    /// Without it the cookie must name an existing profile, as everywhere else on a plain SPT server.
    /// </summary>
    public string? Resolve(HttpContext context)
    {
        lock (_accessLock)
        {
            if (!_accessLooked) FindAccess();
            _accessLooked = true;
        }
        string? answer = _access is null ? "*" : _access(context);
        if (answer != "*") return answer;
        if (context.Request.Cookies.TryGetValue("PHPSESSID", out var cookie) && MongoId.IsValidMongoId(cookie) && saves.ProfileExists(new MongoId(cookie)))
            return cookie;
        return null;
    }

    private void FindAccess()
    {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
                catch { continue; }
                foreach (var type in types)
                {
                    if (!type.IsClass || type.IsAbstract || !type.Name.EndsWith("SyncAccessProvider", StringComparison.Ordinal)) continue;
                    var method = type.GetMethod("ResolveSyncProfile", [typeof(HttpContext)]);
                    if (method?.ReturnType != typeof(string)) continue;
                    // a check that exists but does not work rejects everybody; it never falls back to the bare profile ID
                    _access = static _ => null;
                    try
                    {
                        var instance = services.GetService(type) ?? throw new InvalidOperationException("not registered");
                        _access = ctx => (string?)method.Invoke(instance, [ctx]);
                    }
                    catch (Exception ex) { Console.Error.WriteLine(Prefix + "Mod sync: access check of " + type.FullName + " unavailable, all requests are rejected: " + ex.Message); }
                    return;
                }
            }
    }

    /// <summary>Display name for log and live view: one line, limited length.</summary>
    public string NameOf(string profileId)
    {
        string name = ConsoleChannel.Clean(RawNameOf(profileId));
        return name.Length > 64 ? name[..64] : name;
    }

    private string RawNameOf(string profileId)
    {
        try
        {
            if (MongoId.IsValidMongoId(profileId) && saves.ProfileExists(new MongoId(profileId)))
            {
                var p = saves.GetProfile(new MongoId(profileId));
                if (p.CharacterData?.PmcData?.Info?.Nickname is { Length: > 0 } nick) return nick;
                if (p.ProfileInfo?.Username is { Length: > 0 } user) return user;
            }
        }
        catch { }
        return profileId;
    }

    // ------------------------------------------------------------------ live view for SPT AUTH Host

    public sealed class Transfer
    {
        public required string Key;
        public required string Name;
        public required string Ip;
        public required string Profile;
        public int Files;
        public long Bytes;
        public int SentFiles;
        public long SentBytes;
        public string File = "";
        public DateTime Started = DateTime.UtcNow;
        public DateTime Last = DateTime.UtcNow;
        public long ReportedBytes;
        public DateTime Reported = DateTime.UtcNow;
        public double Rate;
    }

    public Transfer Track(string profileId, string ip, string profile)
    {
        string key = profileId + "@" + ip;
        return _transfers.GetOrAdd(key, _ => new Transfer { Key = key, Name = NameOf(profileId), Ip = ip, Profile = profile });
    }

    public void Report(Transfer t, string state, bool force = false)
    {
        var now = DateTime.UtcNow;
        t.Last = now;
        double seconds = (now - t.Reported).TotalSeconds;
        if (!force && seconds < 0.5) return;
        if (seconds >= 0.05) t.Rate = Math.Max(0, (t.SentBytes - t.ReportedBytes) / seconds);
        t.Reported = now;
        t.ReportedBytes = t.SentBytes;
        if (state is "done" or "cancel" or "failed") _transfers.TryRemove(t.Key, out _);
        // machine-readable line only when SPT AUTH Host reads the console; a plain console gets the summary lines
        if (!Console.IsInputRedirected) return;
        var payload = JsonSerializer.Serialize(new
        {
            id = t.Key, name = t.Name, ip = t.Ip, profile = t.Profile, state,
            files = t.Files, bytes = t.Bytes, sentFiles = t.SentFiles, sentBytes = t.SentBytes,
            file = t.File, rate = Math.Round(t.Rate), seconds = Math.Round((now - t.Started).TotalSeconds),
        });
        ConsoleChannel.WriteLine("@json sync " + payload);
    }

    /// <summary>Transfers without any request for a minute ended without a report (closed launcher, lost connection).</summary>
    public void Sweep()
    {
        foreach (var t in _transfers.Values)
            if (DateTime.UtcNow - t.Last > TimeSpan.FromMinutes(1)) Report(t, "cancel", true);
    }

    // ------------------------------------------------------------------ NarcoNet import

    /// <summary>Takes over NarcoNet's exclusions (global → Ignore, profile headless → headless Exclude), without anything below SPT_Runtime.</summary>
    private string ImportNarcoNet(SyncConfig config)
    {
        string mods = Path.GetFullPath(Path.Combine(ModFolder, ".."));
        string? yaml = null;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(mods))
                if (File.Exists(Path.Combine(dir, "NarcoNet.Server.dll")) && File.Exists(Path.Combine(dir, "config.yaml"))) { yaml = Path.Combine(dir, "config.yaml"); break; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (yaml is null) return "";
        var (global, headless) = ParseNarcoNet(File.ReadAllLines(yaml));
        static bool Usable(string p) => !p.StartsWith("SPT_Runtime", StringComparison.OrdinalIgnoreCase) && !p.Contains("NarcoNet", StringComparison.OrdinalIgnoreCase);
        int added = 0;
        foreach (var p in global.Where(Usable))
            if (!config.Ignore.Contains(p, StringComparer.OrdinalIgnoreCase)) { config.Ignore.Add(p); added++; }
        var h = config.Profile("headless");
        foreach (var p in headless.Where(Usable))
            if (!h.Exclude.Contains(p, StringComparer.OrdinalIgnoreCase)) { h.Exclude.Add(p); added++; }
        config.Profiles["headless"] = h;
        return $" ({added} exclusions taken over from NarcoNet)";
    }

    /// <summary>Line-based reader for the two lists we need; NarcoNet's config is plain block YAML.</summary>
    public static (List<string> Global, List<string> Headless) ParseNarcoNet(IEnumerable<string> lines)
    {
        var global = new List<string>();
        var headless = new List<string>();
        var stack = new List<(int Indent, string Key)>();
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int indent = line.Length - trimmed.Length;
            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                string value = trimmed[2..];
                int comment = value.IndexOf(" #", StringComparison.Ordinal);
                if (comment >= 0) value = value[..comment];
                value = value.Trim().Trim('"', '\'');
                if (value.Length == 0 || value.Contains(':')) continue;
                string path = string.Join("/", stack.Select(s => s.Key));
                if (path == "exclusions") global.Add(value);
                else if (path == "profiles/headless/exclusions/add") headless.Add(value);
                continue;
            }
            int colon = trimmed.IndexOf(':');
            if (colon <= 0) continue;
            while (stack.Count > 0 && stack[^1].Indent >= indent) stack.RemoveAt(stack.Count - 1);
            stack.Add((indent, trimmed[..colon].Trim()));
        }
        return (global, headless);
    }
}

/// <summary>
/// Routes of the mod sync, asked before the Authenticator's gatekeeper (typePriority -1). Access is checked here
/// (see <see cref="ModSync.Resolve"/>), so the gatekeeper never sees these requests.
///   GET  /sptauth/sync/manifest?profile=player|headless  → JSON (gzip when asked)
///   GET  /sptauth/sync/file?profile=…&amp;path=…            → file bytes, only paths of the current manifest
///   POST /sptauth/sync/report {state, files, bytes}      → live view in SPT AUTH Host
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: -1)]
public sealed class ModSyncListener(ModSync sync) : IHttpListener
{
    private const string Root = "/sptauth/sync/";
    private DateTime _swept = DateTime.UtcNow;
    private DateTime _rejectLogged;
    private int _rejected;

    public bool CanHandle(HttpContext context) =>
        context.Request.Path.Value?.StartsWith(Root, StringComparison.OrdinalIgnoreCase) == true;

    public async Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default)
    {
        var response = context.Response;
        if (DateTime.UtcNow - _swept > TimeSpan.FromSeconds(20)) { _swept = DateTime.UtcNow; sync.Sweep(); }
        if (!sync.Available || !sync.Config.Enabled)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        string ip = context.Connection.RemoteIpAddress?.ToString() ?? "?";
        string? profileId = sync.Resolve(context);
        if (profileId is null)
        {
            // one line per 10 s, however many requests arrive
            Interlocked.Increment(ref _rejected);
            if (DateTime.UtcNow - _rejectLogged > TimeSpan.FromSeconds(10))
            {
                _rejectLogged = DateTime.UtcNow;
                Console.WriteLine(ModSync.Prefix + $"Mod sync: rejected {Interlocked.Exchange(ref _rejected, 0)} request(s) without valid sign-in, last from {ip}");
            }
            response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        string action = context.Request.Path.Value![Root.Length..].TrimEnd('/').ToLowerInvariant();
        string profile = context.Request.Query["profile"].ToString().Equals("headless", StringComparison.OrdinalIgnoreCase) ? "headless" : "player";
        try
        {
            switch (action)
            {
                case "manifest" when HttpMethods.IsGet(context.Request.Method):
                    await ManifestAsync(context, profile, cancellationToken);
                    return;
                case "file" when HttpMethods.IsGet(context.Request.Method):
                    await FileAsync(context, profile, profileId, ip, cancellationToken);
                    return;
                case "report" when HttpMethods.IsPost(context.Request.Method):
                    await ReportAsync(context, profile, profileId, ip, cancellationToken);
                    return;
            }
            response.StatusCode = StatusCodes.Status404NotFound;
        }
        catch (OperationCanceledException) { }
        catch (IOException ex) when (context.RequestAborted.IsCancellationRequested || ex.InnerException is OperationCanceledException) { }
    }

    private async Task ManifestAsync(HttpContext context, string profile, CancellationToken token)
    {
        var manifest = await Task.Run(() => sync.Manifest(profile), token);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var response = context.Response;
        response.ContentType = "application/json";
        response.Headers.CacheControl = "no-store";
        if (context.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            response.Headers.ContentEncoding = "gzip";
            await using var gzip = new GZipStream(response.Body, CompressionLevel.Fastest, leaveOpen: true);
            await gzip.WriteAsync(bytes, token);
        }
        else await response.Body.WriteAsync(bytes, token);
    }

    private async Task FileAsync(HttpContext context, string profile, string profileId, string ip, CancellationToken token)
    {
        var response = context.Response;
        var relative = SyncRules.Normalize(context.Request.Query["path"].ToString());
        var file = relative is null ? null : sync.Find(profile, relative);
        string? full = file is null ? null : SyncRules.SafeCombine(sync.GameRoot, file.Path);
        if (file is null || full is null || !File.Exists(full))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var transfer = sync.Track(profileId, ip, profile);
        transfer.File = file.Path;
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        response.ContentType = "application/octet-stream";
        response.ContentLength = stream.Length;
        response.Headers["X-Sha256"] = file.Hash;
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            await response.Body.WriteAsync(buffer.AsMemory(0, read), token);
            Interlocked.Add(ref transfer.SentBytes, read);
            sync.Report(transfer, "progress");
        }
        Interlocked.Increment(ref transfer.SentFiles);
        sync.Report(transfer, "progress");
    }

    private static readonly JsonSerializerOptions ReportJson = new() { PropertyNameCaseInsensitive = true };

    private sealed record ReportBody(string? State, int Files, long Bytes);

    private async Task ReportAsync(HttpContext context, string profile, string profileId, string ip, CancellationToken token)
    {
        var raw = new byte[4097];
        int length = await context.Request.Body.ReadAtLeastAsync(raw, raw.Length, throwOnEndOfStream: false, token);
        if (length > 4096)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        ReportBody? body;
        try { body = JsonSerializer.Deserialize<ReportBody>(raw.AsSpan(0, length), ReportJson); }
        catch (JsonException) { body = null; }
        if (body is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        string state = body.State?.ToLowerInvariant() switch
        {
            "start" => "start",
            "done" => "done",
            "failed" => "failed",
            _ => "cancel",
        };
        var transfer = sync.Track(profileId, ip, profile);
        if (state == "start")
        {
            // the client only says how much of the manifest it needs, so it can never be more than the manifest holds
            var manifest = await Task.Run(() => sync.Manifest(profile), token);
            transfer.Files = Math.Clamp(body.Files, 0, manifest.Files.Count);
            transfer.Bytes = Math.Clamp(body.Bytes, 0, manifest.Files.Sum(f => f.Size));
            transfer.SentFiles = 0;
            transfer.SentBytes = 0;
            transfer.ReportedBytes = 0;
            transfer.Started = DateTime.UtcNow;
            transfer.Reported = DateTime.UtcNow;
            Console.WriteLine(ModSync.Prefix + $"Mod sync: {transfer.Name} ({ip}) fetches {transfer.Files} files, {SyncRules.FormatBytes(transfer.Bytes)}");
        }
        else
        {
            var seconds = (DateTime.UtcNow - transfer.Started).TotalSeconds;
            Console.WriteLine(ModSync.Prefix + $"Mod sync: {transfer.Name} ({ip}) {state} after {seconds:0} s, {transfer.SentFiles} files, {SyncRules.FormatBytes(transfer.SentBytes)}");
        }
        sync.Report(transfer, state, true);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }
}
