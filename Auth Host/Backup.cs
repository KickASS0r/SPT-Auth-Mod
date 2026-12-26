using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SptAuth.Host;

/// <summary>What a backup holds and what a restore puts back.</summary>
[Flags]
public enum BackupParts
{
    None = 0,
    /// <summary>user/profiles and user/profileData</summary>
    Profiles = 1,
    /// <summary>user/mods: server mods with their settings and data (accounts, profile history, sync rules)</summary>
    Mods = 2,
    /// <summary>SPT_Data/configs, user/sptSettings, user/sptRegistry, BepInEx/config and the settings of launcher and host</summary>
    Settings = 4,
    /// <summary>BepInEx/plugins and BepInEx/patchers (several GB with map mods)</summary>
    ClientMods = 8,
    /// <summary>Only for a restore, never together with Mods: accounts, passwords and profile history out of the server mods</summary>
    Accounts = 16,
}

public sealed record BackupFile(string Path, long Size, string Sha256);

/// <summary>Last entry of every archive; a ZIP without it is not one of ours and is never listed, restored or deleted.</summary>
public sealed record BackupManifest(int Format, DateTime CreatedUtc, string Kind, string HostVersion, string SptVersion, string Root,
    BackupParts Parts, List<string> Folders, List<string> Skipped, List<BackupFile> Files);

public sealed record BackupInfo(string File, long Size, BackupManifest Manifest);

/// <summary>
/// Full backup of a server as one ZIP with a SHA-256 per file, and the way back.
/// Never included: user/credentials and user/certs (web console sign-ins, private key), caches and logs.
/// Links to other folders (junctions) are not followed. No window code in here.
/// </summary>
public static partial class Backup
{
    public const string ManifestName = "sptauth-backup.json";
    public const string Manual = "manual", Auto = "auto", BeforeRestore = "before-restore";
    private const string New = ".sptauth-new", Old = ".sptauth-old", Trash = ".sptauth-trash";
    /// <summary>Beside a part that did not exist before the restore: taking it back means removing it again.</summary>
    private const string Absent = ".sptauth-absent";
    private const int MaxStable = 256 * 1024 * 1024;

    // paths relative to the SPT folder (the parent of SPT_Runtime)
    private static readonly (BackupParts Part, string Path)[] Roots =
    [
        (BackupParts.Profiles, "SPT_Runtime/user/profiles"),
        (BackupParts.Profiles, "SPT_Runtime/user/profileData"),
        (BackupParts.Mods, "SPT_Runtime/user/mods"),
        (BackupParts.Settings, "SPT_Runtime/SPT_Data/configs"),
        (BackupParts.Settings, "SPT_Runtime/user/sptSettings"),
        (BackupParts.Settings, "SPT_Runtime/user/sptRegistry"),
        (BackupParts.Settings, "SPT_Runtime/SptAuth.json"),
        (BackupParts.Settings, "SPT_Runtime/SptAuthHost.json"),
        (BackupParts.Settings, "BepInEx/config"),
        (BackupParts.ClientMods, "BepInEx/plugins"),
        (BackupParts.ClientMods, "BepInEx/patchers"),
        (BackupParts.Accounts, "SPT_Runtime/user/mods/Authenticator/data"),
    ];

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    [GeneratedRegex(@"_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}(-\d+)?_(manual|auto|before-restore)\.zip$")]
    private static partial Regex Name();

    private static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The SPT folder of a runtime folder; the server folder itself may have any name.</summary>
    public static string RootOf(string runtime) => Directory.GetParent(runtime.TrimEnd('\\', '/'))?.FullName ?? runtime;

    // the archive always says SPT_Runtime, on disk the folder may be called differently
    private static string OnDisk(string runtime, string relative) =>
        relative.StartsWith("SPT_Runtime/", StringComparison.Ordinal) ? Full(runtime, relative["SPT_Runtime/".Length..]) : Full(RootOf(runtime), relative);

    public static string SptVersion(string runtime)
    {
        try
        {
            // Linux cannot read the version of a Windows program, only that of a .NET library
            var file = OperatingSystem.IsWindows() ? "SPT.Server.exe" : "SPTarkov.Server.Core.dll";
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(runtime, file)).ProductVersion ?? "";
            return version.Split('+')[0].Split('-')[0];
        }
        catch (IOException)
        {
            return "";
        }
    }

    // ---------- plan ----------

    private sealed record Source(string Relative, string Disk, long Size);

    private static (List<Source> Files, List<string> Folders) Collect(string runtime, BackupParts parts, string? targetFolder)
    {
        var files = new List<Source>();
        var folders = new List<string>();
        foreach (var (part, relative) in Roots)
        {
            if (!parts.HasFlag(part)) continue;
            var disk = OnDisk(runtime, relative);
            if (File.Exists(disk))
            {
                files.Add(new(relative, disk, new FileInfo(disk).Length));
                continue;
            }
            if (!Directory.Exists(disk)) continue;
            if (targetFolder != null && IsInside(targetFolder, disk))
                throw new IOException(Text.F("bakInside", disk));
            // remembered even when empty: a restore then empties the folder too
            folders.Add(relative);
            foreach (var file in new DirectoryInfo(disk).EnumerateFiles("*", Walk))
            {
                // rebuilt by SQLite, useless in a copy
                if (file.Name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase)) continue;
                files.Add(new(relative + "/" + Path.GetRelativePath(disk, file.FullName).Replace('\\', '/'), file.FullName, file.Length));
            }
        }
        return (files, folders);
    }

    private static bool IsInside(string path, string folder)
    {
        string a = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, b = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    public static long Size(string runtime, BackupParts parts) => Collect(runtime, parts, null).Files.Sum(f => f.Size);

    // ---------- create ----------

    /// <summary>Writes and verifies one archive. Files that cannot be read are listed in the manifest as skipped.</summary>
    public static BackupInfo Create(string runtime, string targetFolder, BackupParts parts, string kind, string hostVersion,
        IProgress<(long Done, long Total)>? progress, CancellationToken cancel)
    {
        var root = RootOf(runtime);
        targetFolder = Path.GetFullPath(targetFolder);
        // half of a restore is no state worth keeping: the real one may lie beside it and would be missing in the archive
        if (Unfinished(runtime)) throw new IOException(Text.T("bakUnfinished"));
        var (sources, folders) = Collect(runtime, parts, targetFolder);
        // before a restore even nothing is a state: a server that lost its profiles must be able to get them back
        if (sources.Count == 0 && kind != BeforeRestore) throw new IOException(Text.F("bakNothing", root));
        Directory.CreateDirectory(targetFolder);
        long total = sources.Sum(f => f.Size);
        CheckSpace(targetFolder, total);

        var tag = Regex.Replace(Path.GetFileName(root.TrimEnd('\\', '/')), @"[^\w.-]+", "-");
        if (tag.Length == 0) tag = "SPT";
        var stem = Path.Combine(targetFolder, $"{tag}_{DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}");
        var final = $"{stem}_{kind}.zip";
        for (int n = 2; File.Exists(final); n++) final = $"{stem}-{n}_{kind}.zip";
        var part = final + ".part";
        try
        {
            var files = new List<BackupFile>();
            var skipped = new List<string>();
            long done = 0;
            using (var stream = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var stable = StableGroups(sources);
                foreach (var source in sources)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        if (stable.TryGetValue(source.Disk, out var group))
                        {
                            var data = group.Read()[source.Disk];
                            if (data != null) files.Add(Write(zip, source, new MemoryStream(data), cancel, null));
                        }
                        else
                        {
                            long before = done;
                            using var input = new FileStream(source.Disk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
                            files.Add(Write(zip, source, input, cancel, n => progress?.Report((before + n, total))));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !Failed(ex))
                    {
                        // e.g. a log another program holds: the rest is still worth keeping
                        skipped.Add(source.Relative + ": " + ex.Message);
                    }
                    done += source.Size;
                    progress?.Report((done, total));
                }
                var manifest = new BackupManifest(1, DateTime.UtcNow, kind, hostVersion, SptVersion(runtime), root, parts, folders, skipped, files);
                using var entry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal).Open();
                JsonSerializer.Serialize(entry, manifest, Json);
            }
            var info = Read(part) ?? throw new IOException(Text.T("bakBroken"));
            Verify(part, info.Manifest, cancel);
            File.Move(part, final);
            return info with { File = final };
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Thrown while writing the archive (disk full, drive gone): the backup is lost, not just one file.</summary>
    private sealed class WriteFailed(Exception inner) : IOException(inner.Message, inner);
    private static bool Failed(Exception ex) => ex is WriteFailed;

    private static void CheckSpace(string folder, long needed)
    {
        long free;
        // on Linux the root "/" is often another file system than the folder
        var full = Path.GetFullPath(folder);
        try { free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace; }
        catch (ArgumentException) { return; } // network share: no drive letter to ask
        if (free < needed + 50 * 1024 * 1024) throw new IOException(Text.F("bakNoSpace", FormatSize(needed), FormatSize(free)));
    }

    private static BackupFile Write(ZipArchive zip, Source source, Stream input, CancellationToken cancel, Action<long>? progress)
    {
        // read the first block before the entry exists: a locked file must not leave an empty entry behind
        var buffer = new byte[1 << 20];
        int read = input.Read(buffer);
        var packed = Path.GetExtension(source.Disk).ToLowerInvariant() is ".bundle" or ".zip" or ".png" or ".jpg" or ".ogg" or ".mp3" or ".mp4";
        var entry = zip.CreateEntry(source.Relative, packed ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        using var output = entry.Open();
        while (read > 0)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            try { output.Write(buffer, 0, read); }
            catch (IOException ex) { throw new WriteFailed(ex); }
            size += read;
            progress?.Invoke(size);
            try { read = input.Read(buffer); }
            catch (IOException ex) { throw new WriteFailed(ex); } // half an entry is in the archive: start over instead of a silent stub
        }
        return new(source.Relative, size, Convert.ToHexString(hash.GetHashAndReset()));
    }

    // ---------- files that change while the server runs ----------

    /// <summary>
    /// Files that belong together (a SQLite database and its write-ahead log) or are rewritten while the server runs (profiles):
    /// read twice until both passes are equal, so the copy never mixes two states.
    /// </summary>
    private sealed class StableGroup(List<string> files)
    {
        private Dictionary<string, byte[]?>? _data;

        public Dictionary<string, byte[]?> Read()
        {
            if (_data != null) return _data;
            var last = Pass();
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var next = Pass();
                if (files.All(f => Same(last[f], next[f]))) return _data = next;
                last = next;
                Thread.Sleep(150);
            }
            throw new IOException(Text.T("bakBusy"));
        }

        private static bool Same(byte[]? a, byte[]? b) => a is null || b is null ? a == b : a.AsSpan().SequenceEqual(b);

        private Dictionary<string, byte[]?> Pass() => files.ToDictionary(f => f, byte[]? (f) =>
        {
            try
            {
                using var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (FileNotFoundException)
            {
                return null; // e.g. the log of a database that was just closed
            }
        });
    }

    private static Dictionary<string, StableGroup> StableGroups(List<Source> sources)
    {
        var result = new Dictionary<string, StableGroup>(StringComparer.OrdinalIgnoreCase);
        var databases = sources.Where(s => s.Disk.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || s.Disk.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase));
        foreach (var group in databases.GroupBy(s => s.Disk.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ? s.Disk[..^4] : s.Disk, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Sum(s => s.Size) > MaxStable) continue;
            var stable = new StableGroup(group.Select(s => s.Disk).ToList());
            foreach (var source in group) result[source.Disk] = stable;
        }
        foreach (var source in sources)
            if (source.Relative.StartsWith("SPT_Runtime/user/profiles/", StringComparison.Ordinal) && source.Size <= MaxStable)
                result[source.Disk] = new StableGroup([source.Disk]);
        return result;
    }

    // ---------- list, verify, tidy up ----------

    /// <summary>The backup in a file, or null when it is no (complete) SPT AUTH backup.</summary>
    public static BackupInfo? Read(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            if (zip.GetEntry(ManifestName) is not { } entry) return null;
            using var stream = entry.Open();
            var manifest = JsonSerializer.Deserialize<BackupManifest>(stream);
            if (manifest is not { Format: 1, Files: not null, Folders: not null, Skipped: not null }) return null;
            return new(file, new FileInfo(file).Length, manifest);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static List<BackupInfo> List(string folder) =>
        !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.zip").Where(f => Name().IsMatch(f)).Select(Read).OfType<BackupInfo>()
            .OrderByDescending(b => b.Manifest.CreatedUtc).ToList();

    private static void Verify(string file, BackupManifest manifest, CancellationToken cancel)
    {
        using var zip = ZipFile.OpenRead(file);
        foreach (var item in manifest.Files)
        {
            cancel.ThrowIfCancellationRequested();
            using var stream = (zip.GetEntry(item.Path) ?? throw new InvalidDataException(Text.F("bakBadFile", item.Path))).Open();
            if (Convert.ToHexString(SHA256.HashData(stream)) != item.Sha256) throw new InvalidDataException(Text.F("bakBadFile", item.Path));
        }
    }

    /// <summary>Deletes the oldest automatic backups of this SPT folder beyond <paramref name="keep"/>; manual ones always stay.</summary>
    public static int Prune(string folder, string runtime, int keep)
    {
        var root = RootOf(runtime);
        int deleted = 0;
        foreach (var old in List(folder).Where(b => b.Manifest.Kind == Auto && b.Manifest.Root.Equals(root, StringComparison.OrdinalIgnoreCase)).Skip(Math.Max(1, keep)))
        {
            File.Delete(old.File);
            deleted++;
        }
        return deleted;
    }

    // ---------- restore ----------

    /// <summary>
    /// Puts the chosen parts back. Everything is unpacked and checked next to the live folders first, then the folders are
    /// swapped by renaming; when one cannot be swapped, all go back to where they were.
    /// The caller stops the server and makes a safety backup before.
    /// The program files of <see cref="OwnMods"/> are no part of the state of that day: an older backup would bring back
    /// holes that are closed since. They stay, see <see cref="KeepOwnMods"/>; the result names those that would have changed.
    /// </summary>
    public static List<string> Restore(BackupInfo backup, string runtime, BackupParts parts, Version program, IProgress<(long Done, long Total)>? progress)
    {
        Recover(runtime);
        // the swap needs these names; an old state that cannot be put away must never be taken for the current one
        if (Roots.Select(r => OnDisk(runtime, r.Path) + Old).FirstOrDefault(Exists) is { } stuck) throw new IOException(stuck);
        var manifest = backup.Manifest;
        if (parts.HasFlag(BackupParts.Mods)) parts &= ~BackupParts.Accounts; // already part of the mods
        var roots = Roots.Where(r => parts.HasFlag(r.Part) && !(r.Path.StartsWith("BepInEx/", StringComparison.Ordinal) && WithoutGame(runtime)) && (manifest.Folders.Contains(r.Path)
            || manifest.Files.Any(f => f.Path == r.Path || f.Path.StartsWith(r.Path + "/", StringComparison.Ordinal)))).Select(r => r.Path).ToList();
        if (roots.Count == 0) throw new IOException(Text.T("bakNothingChosen"));
        string? RootFor(string path) => roots.FirstOrDefault(r => path == r || path.StartsWith(r + "/", StringComparison.Ordinal));
        var files = manifest.Files.Where(f => RootFor(f.Path) != null).ToList();
        long total = files.Sum(f => f.Size), done = 0;
        CheckSpace(runtime, total);
        List<string> kept = [];

        var swaps = roots.Select(r => OnDisk(runtime, r)).ToList();
        // a linked folder is not in the backup, the swap would lose the link
        foreach (var live in swaps.Where(Directory.Exists))
            if (new DirectoryInfo(live).EnumerateDirectories("*", Walk).Prepend(new DirectoryInfo(live))
                .SelectMany(d => d.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 })).FirstOrDefault(i => i.Attributes.HasFlag(FileAttributes.ReparsePoint)) is { } link)
                throw new IOException(Text.F("bakLink", link.FullName));
        try
        {
            foreach (var folder in manifest.Folders.Where(roots.Contains)) Directory.CreateDirectory(OnDisk(runtime, folder) + New);
            using (var zip = ZipFile.OpenRead(backup.File))
            {
                foreach (var file in files)
                {
                    var rootPath = RootFor(file.Path)!;
                    var live = OnDisk(runtime, rootPath) + New;
                    var target = file.Path == rootPath ? live : Path.GetFullPath(Full(live, file.Path[(rootPath.Length + 1)..]));
                    // a manipulated archive must not write outside the folder it names
                    if (file.Path != rootPath && !IsInside(target, live)) throw new InvalidDataException(Text.F("bakBadFile", file.Path));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using (var input = (zip.GetEntry(file.Path) ?? throw new InvalidDataException(Text.F("bakBadFile", file.Path))).Open())
                    using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite))
                    {
                        input.CopyTo(output, 1 << 20);
                        output.Position = 0;
                        if (Convert.ToHexString(SHA256.HashData(output)) != file.Sha256) throw new InvalidDataException(Text.F("bakBadFile", file.Path));
                    }
                    done += file.Size;
                    progress?.Report((done, total));
                }
            }
            // files the backup could not read stay as they are now
            foreach (var path in manifest.Skipped.Select(s => s.Split(": ")[0]))
            {
                if (RootFor(path) is not { } rootPath || path == rootPath) continue;
                string now = OnDisk(runtime, path), target = Full(OnDisk(runtime, rootPath) + New, path[(rootPath.Length + 1)..]);
                if (!IsInside(target, OnDisk(runtime, rootPath) + New) || !File.Exists(now) || File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(now, target);
            }
            // before the swap: at no moment the old program files are the live ones, also not after a power loss
            if (roots.Contains(ModsRoot)) kept = KeepOwnMods(OnDisk(runtime, ModsRoot), OnDisk(runtime, ModsRoot) + New, program);
            foreach (var file in roots.Where(r => SearchSettings.Contains(r))) KeepSearchChoice(OnDisk(runtime, file), OnDisk(runtime, file) + New);
            if (roots.Contains(HostSettingsFile)) AskAboutRegistration(OnDisk(runtime, HostSettingsFile) + New);
            foreach (var live in swaps)
            {
                if (Exists(live)) Move(live, live + Old);
                else File.WriteAllText(live + Absent, "");
                Move(live + New, live);
            }
        }
        catch
        {
            Rollback(swaps);
            throw;
        }
        try { Commit(swaps); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // restored; the old state is put away by the next Recover
        return kept;
    }

    /// <summary>A Linux server without the folder BepInEx: the service may not create it there, and nothing would read it.</summary>
    public static bool WithoutGame(string runtime) => !OperatingSystem.IsWindows() && !Directory.Exists(Path.Combine(RootOf(runtime), "BepInEx"));

    /// <summary>The backup holds settings or mods of the game that <see cref="Restore"/> leaves out here.</summary>
    public static bool LeavesOutGame(BackupInfo backup, string runtime, BackupParts parts) => WithoutGame(runtime)
        && Roots.Any(r => parts.HasFlag(r.Part) && r.Path.StartsWith("BepInEx/", StringComparison.Ordinal) && backup.Manifest.Folders.Contains(r.Path));

    private const string HostSettingsFile = "SPT_Runtime/SptAuthHost.json";
    private static readonly string[] SearchSettings = ["SPT_Runtime/SptAuth.json", HostSettingsFile];

    /// <summary>
    /// A search on the internet that was switched off since the backup stays off: the daily comparison of the mods with the
    /// Forge, and the search for updates when the backup is from 1.12.0 or older and says nothing about it.
    /// </summary>
    private static void KeepSearchChoice(string live, string restored)
    {
        const string mods = "CheckModUpdates", updates = "CheckUpdates", chosen = "UpdatesOnByDefault";
        try
        {
            if (!File.Exists(live) || !File.Exists(restored)) return;
            if (ReadSettings(live) is not { } now || ReadSettings(restored) is not { } then) return;
            bool changed = false;
            if (Is(now, mods, false) && !Is(then, mods, false)) (then[mods], changed) = (false, true);
            if (Is(now, chosen, true) && Is(now, updates, false) && !Is(then, chosen, true)) (then[updates], then[chosen], changed) = (false, true, true);
            if (changed) File.WriteAllText(restored, then.ToJsonString(new() { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { } // damaged settings: each program handles its own

        static bool Is(JsonObject settings, string name, bool value) => settings[name] is JsonValue v && v.TryGetValue(out bool b) && b == value;
    }

    /// <summary>
    /// The restored settings of the mods may leave the registration open again, so the hint about it counts as not shown yet.
    /// Written before the swap: the host may not get hold of the file right after it.
    /// </summary>
    private static void AskAboutRegistration(string restored)
    {
        const string shown = "InvitationHintShown";
        try
        {
            if (!File.Exists(restored) || ReadSettings(restored) is not { } settings || !settings.ContainsKey(shown)) return;
            settings[shown] = false;
            File.WriteAllText(restored, settings.ToJsonString(new() { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { } // damaged settings: the host handles its own
    }

    /// <summary>The programs also read what was written by hand, with comments.</summary>
    private static JsonObject? ReadSettings(string path) =>
        JsonNode.Parse(File.ReadAllText(path), null, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;

    private const string ModsRoot = "SPT_Runtime/user/mods";
    private static readonly string[] OwnMods = ["Authenticator", "SptAuth.Server"];

    /// <summary>
    /// Puts the installed program files of the own mods into the unpacked mods; settings, accounts and sync rules stay those
    /// of the backup. A mod of the backup is only taken when it is newer than the installed one and that one does not belong
    /// to this program, or when none is installed. With the same version on both sides the files of the backup are used, so
    /// that a restore repairs a damaged mod; only files that the backup lacks stay.
    /// </summary>
    private static List<string> KeepOwnMods(string live, string restored, Version program)
    {
        var kept = new List<string>();
        foreach (var mod in OwnMods)
        {
            string from = Path.Combine(live, mod), to = Path.Combine(restored, mod);
            if (ModVersion(from) is not { } installed) continue;
            var other = ModVersion(to);
            if (other > installed && installed != Short(program)) continue;
            bool same = other == installed;
            // all of them, so that no library of the other version is left beside the new ones
            foreach (var file in same ? [] : ProgramFiles(to))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            foreach (var file in ProgramFiles(from))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                if (same && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            if (!same) kept.Add(mod);
        }
        return kept;
    }

    /// <summary>Everything of a mod folder but its settings and data.</summary>
    private static List<string> ProgramFiles(string mod) => !Directory.Exists(mod) ? [] : Directory.EnumerateFiles(mod, "*", Walk)
        .Where(f => !Regex.IsMatch(Path.GetRelativePath(mod, f).Replace('\\', '/'), @"^(config\.json|sync\.json)|^data/", RegexOptions.IgnoreCase)).ToList();

    private static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static Version? ModVersion(string mod)
    {
        try { return AssemblyName.GetAssemblyName(Path.Combine(mod, Path.GetFileName(mod) + ".dll")).Version is { } v ? Short(v) : null; }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A restore was cut off and not taken back yet: folders can be missing or from two states, no server may start on them.</summary>
    public static bool Unfinished(string runtime) => Roots.Any(r => Exists(OnDisk(runtime, r.Path) + New));

    /// <summary>Finishes or undoes a restore that was cut off (power loss, ended process). True when there was one.</summary>
    public static bool Recover(string runtime)
    {
        var all = Roots.Select(r => OnDisk(runtime, r.Path)).ToList();
        bool cutOff = all.Any(p => Exists(p + New) || Exists(p + Old) || Exists(p + Absent));
        // the last swap uses up the last ".new": without one the restored state counts. The trash says nothing, a file in
        // use can keep it there for weeks.
        if (all.Any(p => Exists(p + New))) Rollback(all);
        else Commit(all);
        return cutOff;
    }

    /// <summary>What is left of replaced folders; more than one when a program held files of an earlier one.</summary>
    private static List<string> TrashOf(string path) =>
        Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent) ? Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(path) + Trash + "*").ToList() : [];

    private static void Commit(List<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path + Absent)) File.Delete(path + Absent); // Delete alone fails when the parent folder is missing
            if (!Exists(path + Old)) continue;
            var trash = path + Trash;
            for (int n = 2; Exists(trash); n++) trash = path + Trash + n;
            Move(path + Old, trash);
        }
        foreach (var trash in paths.SelectMany(TrashOf))
        {
            try { Delete(trash); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // tried again at the next start
        }
    }

    private static void Rollback(List<string> paths)
    {
        foreach (var path in paths)
        {
            if (Exists(path + Absent))
            {
                Delete(path);
                File.Delete(path + Absent);
            }
            if (Exists(path + Old))
            {
                // the new content is still in the archive
                if (Exists(path)) Delete(path);
                Move(path + Old, path);
            }
            Delete(path + New);
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void Move(string from, string to)
    {
        // virus scanners hold fresh files for a moment
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(from)) Directory.Move(from, to);
                else File.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        if (!Directory.Exists(path)) return;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Walk))
            if (file.IsReadOnly) file.IsReadOnly = false;
        Directory.Delete(path, true);
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Max(1, bytes / 1024)} KB",
    };
}
