// Shared between SptAuth.Server, SPT AUTH (launcher) and SPT AUTH Host: one set of rules decides what is handed out,
// what a client keeps and what it removes. No dependency beyond the BCL, so the file can be linked into every project.
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SptAuth.Sync;

/// <summary>sync.json in the SptAuth.Server mod folder.</summary>
public sealed class SyncConfig
{
    /// <summary>Hand out files at all.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Players cannot start the game without syncing (the launcher hides "play without sync").</summary>
    public bool Required { get; set; }
    /// <summary>Files a client has in a synced folder that the server does not have are removed (moved to a backup on players).</summary>
    public bool DeleteRemoved { get; set; } = true;
    /// <summary>Folders relative to the game root. Only folders below SyncRules.AllowedRoots are ever used.</summary>
    public List<string> Paths { get; set; } = ["BepInEx/plugins", "BepInEx/patchers"];
    /// <summary>Never handed out and never touched on a client (logs, caches, files a mod writes itself).</summary>
    public List<string> Ignore { get; set; } = [];
    /// <summary>Per client kind ("player", "headless"): entries not handed out to that kind.</summary>
    public Dictionary<string, SyncProfile> Profiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public SyncProfile Profile(string name) =>
        Profiles.TryGetValue(name, out var p) ? p : new SyncProfile { RemoveExcluded = name.Equals("headless", StringComparison.OrdinalIgnoreCase) };

    public static SyncConfig Default()
    {
        var config = new SyncConfig
        {
            Ignore =
            [
                "**/*.log",
                "**/*.bak",
                "**/cache",
                "**/logs",
                // SPT core: every client installs its own (see SyncRules.CorePatterns, always applied)
                .. SyncRules.CorePatterns,
                // the headless plugin only exists on headless clients
                "BepInEx/plugins/Fika/Fika.Headless*",
                "BepInEx/plugins/Fika/LICENSE-HEADLESS*",
                // files SAIN writes itself
                "BepInEx/plugins/SAIN/BotTypes.json",
                "BepInEx/plugins/SAIN/EditorDefaults.json",
                "BepInEx/plugins/SAIN/Presets/ConfigSettings.json",
            ],
        };
        config.Profiles["player"] = new SyncProfile { Exclude = [], RemoveExcluded = false };
        // Fika.Headless refuses to run with Amands's Graphics
        config.Profiles["headless"] = new SyncProfile { Exclude = ["BepInEx/plugins/AmandsGraphics"], RemoveExcluded = true };
        return config;
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static SyncConfig Load(string file)
    {
        var config = JsonSerializer.Deserialize<SyncConfig>(File.ReadAllText(file), Json) ?? Default();
        // a null written by hand counts as empty
        (config.Paths ??= []).RemoveAll(p => p is null);
        (config.Ignore ??= []).RemoveAll(p => p is null);
        // written twice in different case ("player", "Player"): the last one counts
        var profiles = new Dictionary<string, SyncProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, profile) in config.Profiles ?? []) if (profile is not null) profiles[name] = profile;
        config.Profiles = profiles;
        foreach (var p in config.Profiles.Values) (p.Exclude ??= []).RemoveAll(e => e is null);
        return config;
    }

    public void Save(string file)
    {
        string temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, file, true);
    }
}

public sealed class SyncProfile
{
    /// <summary>Patterns (same syntax as Ignore) not handed out to this client kind.</summary>
    public List<string> Exclude { get; set; } = [];
    /// <summary>true: a client of this kind that has an excluded entry loses it (headless). false: it keeps its own copy (players).</summary>
    public bool RemoveExcluded { get; set; }
}

/// <summary>What the server tells one client: files to have and the rules for everything else in the synced folders.</summary>
public sealed class SyncManifest
{
    public int Version { get; set; } = 1;
    public string Profile { get; set; } = "player";
    public bool Required { get; set; }
    public bool DeleteRemoved { get; set; }
    public List<string> Paths { get; set; } = [];
    /// <summary>Never touched on the client.</summary>
    public List<string> Keep { get; set; } = [];
    /// <summary>Always removed on the client.</summary>
    public List<string> Remove { get; set; } = [];
    public List<SyncFile> Files { get; set; } = [];
    /// <summary>What the server has but cannot hand out (unreadable, or a name no client accepts); part of Keep, only for a message.</summary>
    [JsonIgnore]
    public List<string> Skipped { get; } = [];
}

public sealed record SyncFile(
    [property: JsonPropertyName("p")] string Path,
    [property: JsonPropertyName("s")] long Size,
    [property: JsonPropertyName("h")] string Hash);

public sealed class SyncPlan
{
    public List<SyncFile> Download { get; } = [];
    public List<string> Remove { get; } = [];
    // a server can claim any size: no overflow
    public long DownloadBytes => Download.Aggregate(0L, (sum, f) => f.Size > long.MaxValue - sum ? long.MaxValue : sum + f.Size);
    public bool Empty => Download.Count == 0 && Remove.Count == 0;
}

public static class SyncRules
{
    /// <summary>The only folders a sync may ever touch. SPT_Runtime, user data and game files are out of reach by design.</summary>
    public static readonly string[] AllowedRoots = ["BepInEx/plugins", "BepInEx/patchers", "BepInEx/config"];

    /// <summary>SPT core of 4.1 (spt) and 5.0 (sptushonka): never handed out and never removed, whatever sync.json says.</summary>
    public static readonly string[] CorePatterns =
    [
        "BepInEx/plugins/spt",
        "BepInEx/plugins/sptushonka",
        "BepInEx/patchers/spt-prepatch.dll",
        "BepInEx/patchers/sptushonka-prepatch.dll",
    ];

    /// <summary>Relative path with '/' separators, or null when it is empty, rooted or climbs out ("..").</summary>
    public static string? Normalize(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        string p = relative.Replace('\\', '/').Trim();
        while (p.Contains("//", StringComparison.Ordinal)) p = p.Replace("//", "/", StringComparison.Ordinal);
        p = p.Trim('/');
        if (p.Length == 0 || p.Length > 400 || p.Contains(':') || p.StartsWith('~')) return null;
        foreach (char c in p)
            if (char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || c is '<' or '>' or '"' or '|' or '?' or '*') return null;
        foreach (var segment in p.Split('/'))
            if (segment is "" or "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') || IsShortName(segment)) return null;
        return p;
    }

    /// <summary>
    /// A short name of Windows ("ABCDEF~1.DLL") can stand for another file: comparisons with the rules would look at the
    /// wrong name.
    /// </summary>
    private static bool IsShortName(string segment)
    {
        int dot = segment.IndexOf('.'), tilde = segment.LastIndexOf('~');
        string name = dot < 0 ? segment : segment[..dot];
        return tilde > 0 && name.Length <= 8 && (dot < 0 || segment.Length - dot <= 4) && tilde < name.Length - 1 && name[(tilde + 1)..].All(char.IsAsciiDigit);
    }

    /// <summary>A configured sync folder that lies below an allowed root, normalized; null otherwise.</summary>
    public static string? SyncFolder(string? folder)
    {
        var p = Normalize(folder);
        if (p is null) return null;
        foreach (var root in AllowedRoots)
            if (p.Equals(root, StringComparison.OrdinalIgnoreCase) || p.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                return p;
        return null;
    }

    public static List<string> SyncFolders(IEnumerable<string> folders)
    {
        var list = new List<string>();
        foreach (var f in folders)
            if (SyncFolder(f) is { } p && !list.Any(x => Under(p, x) || Under(x, p))) list.Add(p);
        return list;
    }

    /// <summary>Entries of "Paths" that are never synced because they lie outside the allowed folders.</summary>
    public static List<string> RejectedFolders(IEnumerable<string> folders) =>
        folders.Where(f => !string.IsNullOrWhiteSpace(f) && SyncFolder(f) is null).ToList();

    /// <summary>path equals folder or lies below it (case-insensitive, '/' separators).</summary>
    public static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>A relative file path the client may write: normalized and inside one of the folders.</summary>
    public static string? FileInFolders(string? relative, IEnumerable<string> folders)
    {
        var p = Normalize(relative);
        if (p is null) return null;
        foreach (var f in folders)
            if (p.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    // ------------------------------------------------------------------ patterns

    private static readonly Dictionary<string, Regex> Compiled = new(StringComparer.Ordinal);

    /// <summary>
    /// Pattern syntax (as NarcoNet): '*' within one folder name, '**' across folders, '?' one character, trailing '/' = folder.
    /// A pattern without '/' matches a file or folder name anywhere. A pattern that matches a folder covers everything in it.
    /// </summary>
    public static bool Matches(string path, IEnumerable<string> patterns)
    {
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var regex = Compile(raw);
            // the path itself or any of its parent folders
            int index = path.Length;
            while (index > 0)
            {
                if (regex.IsMatch(path.AsSpan(0, index))) return true;
                index = path.LastIndexOf('/', index - 1);
            }
        }
        return false;
    }

    private static Regex Compile(string raw)
    {
        lock (Compiled)
        {
            if (Compiled.TryGetValue(raw, out var known)) return known;
            // the patterns can come from a server: linear matching, and nothing longer than a path can be
            string p = raw.Length > 400 ? "<" : raw.Replace('\\', '/').Trim();
            int hash = p.IndexOf(" #", StringComparison.Ordinal);
            if (hash >= 0) p = p[..hash].Trim();
            p = p.Trim('/');
            bool anywhere = !p.Contains('/');
            var sb = new System.Text.StringBuilder("^");
            if (anywhere) sb.Append("(?:.*/)?");
            for (int i = 0; i < p.Length; i++)
            {
                char c = p[i];
                if (c == '*' && i + 1 < p.Length && p[i + 1] == '*')
                {
                    bool slash = i + 2 < p.Length && p[i + 2] == '/';
                    sb.Append(slash ? "(?:.*/)?" : ".*");
                    i += slash ? 2 : 1;
                }
                else if (c == '*') sb.Append("[^/]*");
                else if (c == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            var regex = new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            Compiled[raw] = regex;
            return regex;
        }
    }

    // ------------------------------------------------------------------ files

    /// <summary>Full path for a relative path below root; null when it would leave root or pass a link/junction.</summary>
    public static string? SafeCombine(string root, string relative)
    {
        var p = Normalize(relative);
        if (p is null) return null;
        string fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
        string full = Path.GetFullPath(Path.Combine(fullRoot, p.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        // no junction or symbolic link anywhere between root and the file
        string? dir = Path.GetDirectoryName(full);
        while (dir is not null && dir.Length > fullRoot.Length)
        {
            if (Directory.Exists(dir) && new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            dir = Path.GetDirectoryName(dir);
        }
        if (File.Exists(full) && new FileInfo(full).Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        return full;
    }

    /// <summary>Every file below root/folder as a relative path; skips links and junctions. Folders that cannot be read go to <paramref name="unreadable"/>.</summary>
    public static IEnumerable<(string Relative, FileInfo Info)> Enumerate(string root, string folder, List<string>? unreadable = null)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
        string start = Path.Combine(fullRoot, folder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(start))
        {
            if (unreadable is not null && Hidden(start)) unreadable.Add(folder);
            yield break;
        }
        if (new DirectoryInfo(start).Attributes.HasFlag(FileAttributes.ReparsePoint)) yield break;
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Directory.Exists(dir)) unreadable?.Add(dir[(fullRoot.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/'));
                continue;
            }
            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (entry is DirectoryInfo) pending.Push(entry.FullName);
                else if (entry is FileInfo file)
                    yield return (file.FullName[(fullRoot.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/'), file);
            }
        }
    }

    /// <summary>Without rights to the folder above, a folder looks as if it did not exist.</summary>
    private static bool Hidden(string folder)
    {
        string? parent = Path.GetDirectoryName(folder);
        if (parent is null) return false;
        if (!Directory.Exists(parent)) return Hidden(parent);
        try { return Directory.EnumerateFileSystemEntries(parent).Any(e => Path.GetFileName(e).Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Files root holds for one client kind, with hashes.</summary>
    public static SyncManifest BuildManifest(string root, SyncConfig config, string profileName, HashCache hashes)
    {
        var profile = config.Profile(profileName);
        var folders = SyncFolders(config.Paths);
        List<string> ignore = [.. config.Ignore, .. CorePatterns.Where(c => !config.Ignore.Contains(c))];
        var manifest = new SyncManifest
        {
            Profile = profileName,
            Required = config.Required,
            DeleteRemoved = config.DeleteRemoved,
            Paths = folders,
            Keep = [.. ignore, .. profile.RemoveExcluded ? [] : profile.Exclude],
            Remove = profile.RemoveExcluded ? [.. profile.Exclude] : [],
        };
        var unreadable = new List<string>();
        foreach (var folder in folders)
        foreach (var (relative, info) in Enumerate(root, folder, unreadable))
        {
            if (Matches(relative, ignore) || Matches(relative, profile.Exclude)) continue;
            string? hash = Normalize(relative) is null ? null : hashes.Get(info);
            if (hash is not null) manifest.Files.Add(new SyncFile(relative, info.Length, hash));
            else if (info.Exists) unreadable.Add(relative);
        }
        // a file that is only locked here must not disappear on the clients
        foreach (var relative in unreadable)
        {
            if (Matches(relative, ignore) || Matches(relative, profile.Exclude)) continue;
            manifest.Skipped.Add(relative);
            // as a pattern: '*' and " #" have a meaning of their own there
            manifest.Keep.Add(relative.Replace('*', '?').Replace('#', '?'));
        }
        manifest.Files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return manifest;
    }

    /// <summary>What a client folder needs: files to fetch and files to remove. Never plans anything outside the manifest folders.</summary>
    public static SyncPlan Plan(SyncManifest manifest, string root, HashCache hashes, CancellationToken cancel = default)
    {
        var plan = new SyncPlan();
        var folders = SyncFolders(manifest.Paths);
        // the core of SPT stays out of reach even when the server does not say so
        List<string> keep = [.. manifest.Keep, .. CorePatterns];
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            cancel.ThrowIfCancellationRequested();
            var relative = FileInFolders(file.Path, folders);
            if (relative is null || file.Size < 0 || file.Hash.Length != 64 || Matches(relative, keep)) continue;
            wanted.Add(relative);
            var full = SafeCombine(root, relative);
            if (full is null) continue;
            var info = new FileInfo(full);
            if (info.Exists && info.Length == file.Size && string.Equals(hashes.Get(info), file.Hash, StringComparison.OrdinalIgnoreCase)) continue;
            plan.Download.Add(file with { Path = relative });
        }
        foreach (var folder in folders)
        foreach (var (relative, _) in Enumerate(root, folder))
        {
            cancel.ThrowIfCancellationRequested();
            // a name no path check accepts could never be removed: it would be planned again before every start
            if (wanted.Contains(relative) || Matches(relative, keep) || Normalize(relative) is null) continue;
            if (Matches(relative, manifest.Remove) || manifest.DeleteRemoved) plan.Remove.Add(relative);
        }
        return plan;
    }

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".dll", ".exe", ".so", ".dylib", ".sys", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".sh", ".py", ".lua", ".msi", ".jar" };

    /// <summary>Files that run as a program or are loaded by one.</summary>
    public static bool IsCode(string path) => CodeExtensions.Contains(Path.GetExtension(path));

    /// <summary>Remaining time as m:ss or h:mm:ss; null when there is none worth showing (no rate, 100 hours or more).</summary>
    public static string? TimeLeft(double bytes, double rate)
    {
        double seconds = Math.Max(0, bytes) / rate;
        if (!double.IsFinite(seconds) || seconds < 0 || seconds >= 360000) return null;
        var left = TimeSpan.FromSeconds(seconds);
        return left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left:mm\\:ss}" : left.ToString(@"m\:ss");
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }
}

/// <summary>SHA-256 per file, remembered by full path, size and write time. Optionally kept in a JSON file.</summary>
public sealed class HashCache
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    public sealed record Entry(long Size, long Ticks, string Hash);

    public string? Get(FileInfo info)
    {
        try
        {
            info.Refresh();
            if (!info.Exists) return null;
            long size = info.Length, ticks = info.LastWriteTimeUtc.Ticks;
            lock (_lock)
                if (_entries.TryGetValue(info.FullName, out var e) && e.Size == size && e.Ticks == ticks) return e.Hash;
            string hash;
            using (var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            lock (_lock) _entries[info.FullName] = new Entry(size, ticks, hash);
            return hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return;
            var data = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file));
            if (data is null) return;
            lock (_lock) foreach (var (k, v) in data) _entries[k] = v;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public void Save(string file)
    {
        try
        {
            Dictionary<string, Entry> copy;
            lock (_lock) copy = new(_entries, StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(copy));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
