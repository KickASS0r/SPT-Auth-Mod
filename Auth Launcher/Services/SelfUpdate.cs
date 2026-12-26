using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Services;

public enum UpdateProblem
{
    /// <summary>The program does not lie in the SPT_Runtime folder of an SPT 4.1 or 5.0 installation.</summary>
    Place,
    /// <summary>GitHub does not answer or gives no releases.</summary>
    Network,
    /// <summary>The signature is missing, wrong or belongs to another file.</summary>
    Signature,
    /// <summary>The archive holds something an update must not touch.</summary>
    Package,
    /// <summary>A program that uses the files is still open.</summary>
    Running,
    /// <summary>Another SPT AUTH window updates this folder right now.</summary>
    Locked,
    /// <summary>The installed version is no longer the one that was offered an update.</summary>
    Changed,
    /// <summary>Files could not be replaced; the previous ones are back.</summary>
    Write,
    /// <summary>Files could not be replaced and not all previous ones could be put back.</summary>
    Undo,
}

public sealed class UpdateException(UpdateProblem problem, string detail = "", Exception? inner = null) : Exception($"{problem}: {detail}", inner)
{
    public UpdateProblem Problem { get; } = problem;
    public string Detail { get; } = detail;
}

/// <summary>
/// Updates SPT AUTH from the releases on GitHub, shared by the launcher and the host on Windows, the launcher for Linux (see
/// <see cref="FindLinuxLauncher"/>) and the command "sptauth" of the Linux server (see <see cref="FindLinux"/>, it uses
/// this only for the check and for the server mods). Nothing here asks
/// or runs on its own: the window checks, shows what it found and calls <see cref="DownloadAsync"/> and
/// <see cref="Install"/> only after a click.
///
/// Trust does not come from GitHub. Next to each archive lies "&lt;archive&gt;.update" with its name, size, SHA-256 and the
/// oldest SPT it runs on, signed with a key that is not on GitHub. The name holds product, version and SPT line, so an
/// old signed archive cannot be offered again as a new version.
/// </summary>
public static class SelfUpdate
{
    public const string Repository = "KickASS0r/SPT-Auth-Mod";
    public const string Folder = "SptAuth-update";
    private const string Host = "SPT.Auth.Host.exe", Launcher = "SPT.Auth.Launcher.exe", LinuxLauncher = "SPT.Auth.Launcher.Linux", LinuxProgram = "sptauth-linux/SPT.Auth.Linux";
    private const string Staged = ".sptauth-new", Undone = ".sptauth-undone";
    private const long MaxArchive = 100L << 20, MaxUnpacked = 400L << 20;
    private const int KeepBackups = 3;

#if SPTAUTH_UPDATE_TEST
    // test builds only (-p:SptAuthUpdateTest=true): own server and own key, never in a package
    private static readonly string Api = Environment.GetEnvironmentVariable("SPTAUTH_TEST_SOURCE") + "/api";
    private static readonly string Web = Environment.GetEnvironmentVariable("SPTAUTH_TEST_SOURCE") + "/web";
    private static readonly string PublicKey = Environment.GetEnvironmentVariable("SPTAUTH_TEST_KEY") ?? "";
#else
    private const string Api = "https://api.github.com/repos/" + Repository;
    private const string Web = "https://github.com/" + Repository;
    /// <summary>Public half of the release key (ECDSA P-256, X and Y). tools/sign-update.ps1 holds the counterpart.</summary>
    private const string PublicKey = "xzuE2E115H4vko89xscXlF1mgca2t5vHgwkfCJCGTExD/ZGJDYd1rY3OTiOfM+JB8S4L576zjN/9LEfvTUuP/g==";
#endif

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SPT-AUTH", typeof(SelfUpdate).Assembly.GetName().Version?.ToString(3) ?? "1"));
        return http;
    }

    // ---------- what is installed ----------

    /// <summary>One program of SPT AUTH in this folder; server mods come with their package.</summary>
    public sealed record Part(string Name, string Exe, string TagPrefix, string Archive, Version Version);

    /// <summary>The SPT installation around the running program.</summary>
    public sealed record Place(string Root, string Runtime, string Line, Version Spt, IReadOnlyList<Part> Parts)
    {
        /// <summary>The Linux server: only its mods are replaced here, by the user the server runs as.</summary>
        public bool Linux { get; init; }
        /// <summary>The launcher for Linux: is the game running? Wine processes cannot be found by their name.</summary>
        public Func<bool>? GameRuns { get; init; }
        internal bool IsLinuxLauncher => Parts.Any(p => p.Exe == LinuxLauncher);
        /// <summary>
        /// The server mods stay together: next to the Authenticator they came with a package for servers, which updates
        /// both. The package of the launcher for Linux leaves them alone then, so a running server does not matter either.
        /// </summary>
        internal bool KeepsServerMods => IsLinuxLauncher && Directory.Exists(Path.Combine(Runtime, "user", "mods", "Authenticator"));
        public string Work => Linux ? Path.Combine(Runtime, "user", Folder) : Path.Combine(Root, Folder);
    }

    public static Place Find(string runtime)
    {
        runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime));
        if (!OperatingSystem.IsWindows()) throw new UpdateException(UpdateProblem.Place, runtime);
        var (root, spt) = Server(runtime);
        var parts = new List<Part>();
        foreach (var (name, exe, tag, archive) in new[]
                 {
                     ("SPT AUTH Launcher", Launcher, "spt-auth-launcher-v", "SPT.Auth.Launcher-"),
                     ("SPT AUTH Host", Host, "auth-host-v", "SPT.Auth.Host-"),
                 })
        {
            var path = Path.Combine(runtime, exe);
            if (File.Exists(path) && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var version))
                parts.Add(new Part(name, exe, tag, archive, Short(version)));
        }
        return new Place(root, runtime, spt.ToString(2), spt, parts);
    }

    /// <summary>The Linux server. Its program lies outside of the SPT folder, so the caller names the version.</summary>
    public static Place FindLinux(string runtime, Version version)
    {
        runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime));
        var (root, spt) = Server(runtime);
        return new Place(root, runtime, spt.ToString(2), spt, [new Part("SPT AUTH for Linux", LinuxProgram, "auth-linux-v", "SPT.Auth.Linux-", Short(version))]) { Linux = true };
    }

    private static (DateTime, long) _launcherFile;

    private static (DateTime, long) LauncherFile(string runtime) =>
        new FileInfo(Path.Combine(runtime, LinuxLauncher)) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : default;

    /// <summary>
    /// First thing in the launcher for Linux. Its file does not tell its version, so the running program names its own,
    /// and that only counts while its file is still the same. The path of the program is asked for here, because Linux
    /// adds "(deleted)" to it once the file was replaced; .NET keeps the first answer.
    /// </summary>
    public static void RememberLauncher(string runtime)
    {
        _ = Environment.ProcessPath;
        _launcherFile = LauncherFile(runtime);
    }

    /// <summary>The launcher for Linux.</summary>
    public static Place FindLinuxLauncher(string runtime, Version version, Func<bool> gameRuns)
    {
        runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime));
        var (root, spt) = Server(runtime);
        var file = LauncherFile(runtime);
        if (file == default) throw new UpdateException(UpdateProblem.Place, runtime);
        if (file != _launcherFile) throw new UpdateException(UpdateProblem.Changed);
        return new Place(root, runtime, spt.ToString(2), spt, [new Part("SPT AUTH Launcher", LinuxLauncher, "spt-auth-launcher-v", "SPT.Auth.Launcher-Linux-", Short(version))]) { GameRuns = gameRuns };
    }

    private static (string Root, Version Spt) Server(string runtime)
    {
        var core = Path.Combine(runtime, "SPTarkov.Server.Core.dll");
        if (Path.GetDirectoryName(runtime) is not { } root || !File.Exists(core) || !Path.GetFileName(runtime).Equals("SPT_Runtime", StringComparison.OrdinalIgnoreCase))
            throw new UpdateException(UpdateProblem.Place, runtime);
        var text = Regex.Match(FileVersionInfo.GetVersionInfo(core).ProductVersion ?? "", @"^\d+\.\d+\.\d+").Value;
        if (!Version.TryParse(text, out var spt) || spt.ToString(2) is not ("4.1" or "5.0"))
            throw new UpdateException(UpdateProblem.Place, "SPT " + text);
        return (root, spt);
    }

    private static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    // ---------- looking for a new version ----------

    public sealed record Release(string Tag, Version Version, string Notes, IReadOnlyDictionary<string, long> Files)
    {
        public string Url => $"https://github.com/{Repository}/releases/tag/{Tag}";
    }

    /// <summary>What the signature covers.</summary>
    public sealed record Signed(string File, long Size, string Sha256, Version MinSpt)
    {
        /// <summary>The whole signed note, to check the archive again somewhere else.</summary>
        public byte[] Note { get; init; } = [];
        public bool Fits(byte[] archive) => archive.LongLength == Size && Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant() == Sha256;
    }

    /// <summary>A newer version of an installed part, its signature is valid.</summary>
    public sealed record Offer(Part Part, Release Release, Signed Signed)
    {
        public bool NeedsNewerSpt(Place place) => place.Spt < Signed.MinSpt;
    }

    /// <summary>All releases with a tag "&lt;name&gt;-v&lt;version&gt;", without drafts and previews.</summary>
    public static async Task<List<(string Prefix, Release Release)>> ReleasesAsync(CancellationToken cancel = default)
    {
        string json;
        try
        {
            using var response = await Http.GetAsync(Api + "/releases?per_page=100", cancel);
            if (!response.IsSuccessStatusCode) throw new UpdateException(UpdateProblem.Network, "HTTP " + (int)response.StatusCode);
            json = await response.Content.ReadAsStringAsync(cancel);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new UpdateException(UpdateProblem.Network, ex.Message, ex);
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            var result = new List<(string, Release)>();
            foreach (var r in document.RootElement.EnumerateArray())
            {
                if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) continue;
                var tag = Regex.Match(r.GetProperty("tag_name").GetString() ?? "", @"^([a-z0-9-]+-v)([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\z");
                if (!tag.Success) continue;
                var files = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                    files[a.GetProperty("name").GetString() ?? ""] = a.GetProperty("size").GetInt64();
                var notes = r.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                result.Add((tag.Groups[1].Value, new Release(tag.Value, Version.Parse(tag.Groups[2].Value), notes, files)));
            }
            return result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new UpdateException(UpdateProblem.Network, ex.Message, ex);
        }
    }

    /// <summary>
    /// The newest version with a valid signature for every installed part that is older, so launcher and host never part.
    /// Releases without a valid signature are only named: every version since the first updater is signed, so a missing
    /// signature is as suspicious as a wrong one. Downloads no archive. When the newest version needs a newer SPT, it is only
    /// named, together with the newest one that this SPT can run. Is there none, the package of the installed host is offered
    /// if the server mods are older than the host.
    /// </summary>
    public static async Task<(List<Offer> Offers, List<string> Unsigned)> CheckAsync(Place place, List<(string Prefix, Release Release)> releases, CancellationToken cancel = default)
    {
        var unsigned = new List<string>();
        Release? Of(Part part, Version version) => releases.Where(r => r.Prefix == part.TagPrefix && r.Release.Version == version && r.Release.Files.ContainsKey(ArchiveName(part, version, place.Line)))
            .Select(r => r.Release).FirstOrDefault();
        var found = new List<Offer>();
        var versions = releases.Select(r => r.Release.Version).Distinct().Where(v => place.Parts.Any(p => p.Version < v && Of(p, v) != null)).OrderDescending().Take(20);
        foreach (var version in versions)
        {
            var offers = new List<Offer>();
            bool whole = true;
            foreach (var part in place.Parts.Where(p => p.Version < version))
            {
                if (Of(part, version) is not { } release) { whole = false; continue; } // still being uploaded
                var archive = ArchiveName(part, version, place.Line);
                try
                {
                    if (!release.Files.ContainsKey(archive + ".update")) throw new UpdateException(UpdateProblem.Signature, archive);
                    offers.Add(new Offer(part, release, Verify(await FetchAsync(release.Tag, archive + ".update", 4096, null, cancel), archive)));
                }
                catch (UpdateException ex) when (ex.Problem == UpdateProblem.Signature)
                {
                    unsigned.Add(release.Tag);
                    whole = false;
                }
            }
            if (!whole) continue;
            if (offers.Any(o => !o.NeedsNewerSpt(place))) return ([.. found, .. offers], unsigned);
            if (found.Count == 0) found = offers;
        }
        // nothing newer to install, but older server mods (see OlderMods): the package of the installed host brings the right ones
        if (place.Parts.FirstOrDefault(p => p.Exe == Host) is { } host && OlderMods(place.Runtime, host.Version).Count > 0 && Of(host, host.Version) is { } own)
        {
            var archive = ArchiveName(host, host.Version, place.Line);
            try
            {
                if (!own.Files.ContainsKey(archive + ".update")) throw new UpdateException(UpdateProblem.Signature, archive);
                found.Add(new Offer(host, own, Verify(await FetchAsync(own.Tag, archive + ".update", 4096, null, cancel), archive)));
            }
            catch (UpdateException ex) when (ex.Problem == UpdateProblem.Signature) { unsigned.Add(own.Tag); }
        }
        return (found, unsigned);
    }

    private static string ArchiveName(Part part, Version version, string line) => $"{part.Archive}{version}{(line == "4.1" ? "-SPT4.1" : "")}.zip";

    /// <summary>
    /// "SPT-AUTH-UPDATE 1", file, size, sha256, spt and signature, one per line. The signature covers every byte before its line.
    /// </summary>
    public static Signed Verify(byte[] data, string archive)
    {
        var text = Encoding.ASCII.GetString(data);
        var m = Regex.Match(text, @"\A(SPT-AUTH-UPDATE 1\nfile ([A-Za-z0-9.-]+)\nsize ([0-9]{1,12})\nsha256 ([0-9a-f]{64})\nspt ([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\n)signature ([A-Za-z0-9+/=]{1,200})\n\z");
        if (!m.Success) throw new UpdateException(UpdateProblem.Signature, archive);
        try
        {
            var key = Convert.FromBase64String(PublicKey);
            using var ecdsa = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[..32], Y = key[32..] } });
            if (!ecdsa.VerifyData(Encoding.ASCII.GetBytes(m.Groups[1].Value), Convert.FromBase64String(m.Groups[6].Value), HashAlgorithmName.SHA256))
                throw new UpdateException(UpdateProblem.Signature, archive);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            throw new UpdateException(UpdateProblem.Signature, archive, ex);
        }
        if (m.Groups[2].Value != archive) throw new UpdateException(UpdateProblem.Signature, archive);
        return new Signed(archive, long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), m.Groups[4].Value, Version.Parse(m.Groups[5].Value)) { Note = data };
    }

    /// <summary>
    /// The release text for the window: German before the line "---", English after it. Plain text, shortened, without
    /// control characters; it is not signed, so it is only shown, and it must not push the rest of the window out of view.
    /// </summary>
    public static string Notes(string body, bool german, int limit = 500, int lines = 12)
    {
        // anybody who can edit the release decides about its length
        if (body.Length > 8000) body = body[..8000];
        var halves = Regex.Split(body.Replace("\r", ""), @"^\s*---+\s*$", RegexOptions.Multiline);
        var text = (german || halves.Length < 2 ? halves[0] : halves[1]).Replace("**", "").Replace("`", "");
        text = Regex.Replace(text, @"^\s*[-*]\s+", "• ", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^#+\s*", "", RegexOptions.Multiline);
        text = string.Concat(text.Where(c => c == '\n' || !char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));
        var filled = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim() != "").ToList();
        text = string.Join("\n", filled.Take(lines)) + (filled.Count > lines ? "\n…" : "");
        return text.Length <= limit ? text : text[..limit].TrimEnd() + " …";
    }

    // ---------- download ----------

    /// <summary>The checked archive of an offer. It stays in memory, so nobody can swap it before it is unpacked.</summary>
    public static async Task<byte[]> DownloadAsync(Offer offer, IProgress<long>? progress, CancellationToken cancel = default)
    {
        var signed = offer.Signed;
        if (signed.Size > MaxArchive) throw new UpdateException(UpdateProblem.Package, signed.File);
        var data = await FetchAsync(offer.Release.Tag, signed.File, signed.Size, progress, cancel);
        if (!signed.Fits(data)) throw new UpdateException(UpdateProblem.Signature, signed.File);
        return data;
    }

    private static async Task<byte[]> FetchAsync(string tag, string file, long limit, IProgress<long>? progress, CancellationToken cancel)
    {
        try
        {
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stalled.CancelAfter(TimeSpan.FromSeconds(30));
            // the address is built here, not taken from the answer of the API
            using var response = await Http.GetAsync($"{Web}/releases/download/{tag}/{file}", HttpCompletionOption.ResponseHeadersRead, stalled.Token);
            if (response.StatusCode != HttpStatusCode.OK) throw new UpdateException(UpdateProblem.Network, $"{file}: HTTP {(int)response.StatusCode}");
            await using var stream = await response.Content.ReadAsStreamAsync(stalled.Token);
            using var result = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                // not a limit for the whole download, only for silence
                stalled.CancelAfter(TimeSpan.FromSeconds(30));
                int read = await stream.ReadAsync(buffer, stalled.Token);
                if (read == 0) return result.ToArray();
                if (result.Length + read > limit) throw new UpdateException(UpdateProblem.Signature, file);
                result.Write(buffer, 0, read);
                progress?.Report(result.Length);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new UpdateException(UpdateProblem.Network, ex.Message, ex);
        }
    }

    // ---------- install ----------

    /// <summary>Programs that use the files of this installation, except this one. Empty: the update can start.</summary>
    public static List<string> Blockers(Place place, bool ignoreServer = false)
    {
        var root = place.Root + (Path.EndsInDirectorySeparator(place.Root) ? "" : Path.DirectorySeparatorChar);
        var found = new List<string>();
        string[] programs = place.Linux ? ["SPT.Server.Linux"] : place.IsLinuxLauncher ? ["SPT.Server.Linux", LinuxLauncher] : ["SPT.Server", "EscapeFromTarkov", "SPT.Auth.Launcher", "SPT.Auth.Host"];
        foreach (var name in programs)
        {
            if ((ignoreServer || place.KeepsServerMods) && name.StartsWith("SPT.Server", StringComparison.Ordinal)) continue;
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    string? file = null;
                    try { file = process.MainModule?.FileName; }
                    catch (InvalidOperationException) { continue; } // has ended
                    catch (System.ComponentModel.Win32Exception) { } // started as administrator: assume it is ours
                    if (file is null && OperatingSystem.IsLinux()) file = CommandPath(process.Id);
                    if (file is null || file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) found.Add(place.Linux || place.IsLinuxLauncher ? name : name + ".exe");
                }
        }
        if (place.GameRuns?.Invoke() == true) found.Add("EscapeFromTarkov.exe");
        return found.Distinct().ToList();
    }

    /// <summary>Linux: a program of another user hides its file, but not how it was called. Null when that is no full path.</summary>
    private static string? CommandPath(int process)
    {
        try { return File.ReadAllText($"/proc/{process}/cmdline").Split('\0')[0] is { } path && Path.IsPathRooted(path) ? path : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed record Change(string Path, bool Existed);
    /// <summary>Target: the new version. On Linux it tells later whether the program was replaced too.</summary>
    private sealed record Journal(string Backup, List<Change> Changes, string? Target = null);
    private sealed record NewFile(string Path, byte[] Data);

    /// <summary>
    /// Replaces the files of the archives and keeps the previous ones in the returned folder. All new files are written
    /// next to their targets first; then they change places, the running program last. Any failure puts everything back.
    /// </summary>
    public static string Install(Place place, IReadOnlyList<(Offer Offer, byte[] Archive)> packages)
    {
        // a single-file program reads libraries from its own file on demand: get them before that file is another one
        LoadLibraries();
        using var gate = Lock(place) ?? throw new UpdateException(UpdateProblem.Locked);
        if (File.Exists(JournalPath(place))) UndoJournal(place);
        if (Blockers(place) is { Count: > 0 } running) throw new UpdateException(UpdateProblem.Running, string.Join(", ", running));
        // an offer may be old: somebody may have installed another version by hand since
        var current = place.Linux ? FindLinux(place.Runtime, place.Parts[0].Version)
            : place.IsLinuxLauncher ? FindLinuxLauncher(place.Runtime, place.Parts[0].Version, place.GameRuns!) : Find(place.Runtime);
        if (current.Line != place.Line || packages.Any(p => current.Parts.FirstOrDefault(c => c.Exe == p.Offer.Part.Exe)?.Version != p.Offer.Part.Version))
            throw new UpdateException(UpdateProblem.Changed);

        var files = Collect(place, packages);
        var own = Path.GetFileName(Environment.ProcessPath ?? "");
        files = files.OrderBy(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f.Path) == LinuxLauncher ? 1 : 0)
            .ThenBy(f => Path.GetFileName(f.Path).Equals(own, StringComparison.OrdinalIgnoreCase) ? 1 : 0).ToList();

        var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + "_" + place.Parts.Max(p => p.Version);
        var backup = Path.Combine(place.Work, "backup", name);
        var journal = new Journal(name, files.Select(f => new Change(f.Path, File.Exists(Path.Combine(place.Root, f.Path)))).ToList(),
            packages.Max(p => p.Offer.Release.Version)!.ToString());
        try
        {
            Directory.CreateDirectory(backup);
            foreach (var file in files)
            {
                var staged = Path.Combine(place.Root, file.Path) + Staged;
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                WriteThrough(staged, file.Data);
                if (Path.GetFileName(file.Path) == LinuxLauncher) MakeExecutable(staged);
            }
            // under its name only when complete: a journal always means that files may have changed places
            WriteThrough(JournalPath(place) + ".tmp", JsonSerializer.SerializeToUtf8Bytes(journal));
            File.Move(JournalPath(place) + ".tmp", JournalPath(place), true);
            // the download took a while: somebody may have started the game or the server meanwhile
            if (Blockers(place) is { Count: > 0 } late) throw new UpdateException(UpdateProblem.Running, string.Join(", ", late));
            foreach (var file in files)
            {
                var old = Path.Combine(backup, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                Swap(Path.Combine(place.Root, file.Path), old);
            }
            foreach (var file in files)
                if (!SHA256.HashData(File.ReadAllBytes(Path.Combine(place.Root, file.Path))).AsSpan().SequenceEqual(SHA256.HashData(file.Data)))
                    throw new IOException(file.Path);
            // on Linux the program itself is replaced after this, by root: until that worked, the mods must be able to go back
            if (place.Linux) File.Move(JournalPath(place), InstalledPath(place), true);
            else File.Delete(JournalPath(place));
        }
        catch (Exception ex)
        {
            try { Undo(place, journal); }
            catch (Exception failed) { throw new UpdateException(UpdateProblem.Undo, $"{ex.Message}\n{failed.Message}\n{backup}", failed); }
            if (ex is UpdateException) throw;
            throw new UpdateException(UpdateProblem.Write, ex.Message, ex);
        }
        RemoveOldBackups(place);
        return backup;
    }

    /// <summary>
    /// For the start of a program: when an update was cut off (power loss), the previous files come back. True when that
    /// happened. Does nothing while another window is updating. On Linux the mods also go back when they are the new ones
    /// but the program is not: the update was cut off between the two.
    /// </summary>
    public static bool Recover(Place place)
    {
        if (!Pending(place)) return false;
        using var gate = Lock(place);
        if (gate is null || !Pending(place)) return false;
        if (!File.Exists(JournalPath(place)))
        {
            if (Target() == place.Parts[0].Version.ToString())
            {
                TryDelete(InstalledPath(place));
                return false;
            }
            File.Move(InstalledPath(place), JournalPath(place));
        }
        // the running program may be replaced below
        LoadLibraries();
        UndoJournal(place);
        return true;

        string? Target()
        {
            try { return JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(InstalledPath(place)))?.Target; }
            catch (JsonException) { return null; }
        }
    }

    private static bool Pending(Place place) => File.Exists(JournalPath(place)) || place.Linux && File.Exists(InstalledPath(place));

    /// <summary>
    /// Linux, after a package was unpacked by hand: the notes of an earlier update no longer apply, going back would bring
    /// old mods over the new ones. False when the mods are not those of this version, then nothing changes.
    /// </summary>
    public static bool Unpacked(Place place)
    {
        using var gate = Lock(place) ?? throw new UpdateException(UpdateProblem.Locked);
        if (!Pending(place)) return true;
        if (OwnMods.Any(m => InstalledMod(place, m) != place.Parts[0].Version)) return false;
        foreach (var mod in OwnMods)
            foreach (var file in Directory.GetFiles(Path.Combine(place.Runtime, "user", "mods", mod), "*.sptauth-*", SearchOption.AllDirectories))
                if (file.EndsWith(Staged, StringComparison.Ordinal) || file.EndsWith(Undone, StringComparison.Ordinal)) TryDelete(file);
        File.Delete(InstalledPath(place));
        File.Delete(JournalPath(place));
        return true;
    }

    private static readonly string[] OwnMods = ["Authenticator", "SptAuth.Server"];

    /// <summary>Linux: server mods of SPT AUTH that are not those of the program, for example after a restore of an older backup.</summary>
    public static List<(string Mod, Version Version)> OtherMods(Place place) =>
        [.. OwnMods.Select(m => (m, InstalledMod(place, m)!)).Where(m => m.Item2 is not null && m.Item2 != place.Parts[0].Version)];

    private static Place Folders(string runtime)
    {
        runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime));
        return new Place(Path.GetDirectoryName(runtime) ?? runtime, runtime, "", new Version(), []);
    }

    /// <summary>Own server mods that are older than the program, for example after a restore with an older host.</summary>
    public static List<(string Mod, Version Version)> OlderMods(string runtime, Version program)
    {
        var place = Folders(runtime);
        return [.. OwnMods.Select(m => (m, InstalledMod(place, m)!)).Where(m => m.Item2 is not null && m.Item2 < Short(program))];
    }

    /// <summary>Linux: takes the last finished <see cref="Install"/> back.</summary>
    public static void Revert(Place place)
    {
        using var gate = Lock(place) ?? throw new UpdateException(UpdateProblem.Locked);
        if (!File.Exists(InstalledPath(place))) return;
        File.Move(InstalledPath(place), JournalPath(place), true);
        UndoJournal(place);
    }

    private static string InstalledPath(Place place) => Path.Combine(place.Work, "installed.json");

    /// <summary>
    /// Files are changing places right now, or an update was cut off and could not be undone yet. A server must not
    /// start then: a mod may be missing, even the one that asks for passwords.
    /// </summary>
    public static bool Unfinished(string runtime) =>
        Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime))) is { } root && File.Exists(Path.Combine(root, Folder, "journal.json"));

    private static string JournalPath(Place place) => Path.Combine(place.Work, "journal.json");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int CreateHardLinkLinux([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

    private static bool HardLink(string link, string existing) =>
        OperatingSystem.IsWindows() ? CreateHardLinkW(link, existing, IntPtr.Zero) : CreateHardLinkLinux(existing, link) == 0;

    /// <summary>
    /// Puts the new file in place and the previous one into the backup. With a second name for the previous file this is
    /// one step, also for the running program: at no moment the file is missing, so there is always a program that can undo.
    /// </summary>
    private static void Swap(string target, string old)
    {
        if (File.Exists(target))
        {
            for (int attempt = 0; attempt < 5 && (File.Exists(old) || HardLink(old, target) || CopyAside(target, old)); attempt++)
            {
                try
                {
                    File.Move(target + Staged, target, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
            // Windows, a file system without hard links: two steps, a running program cannot be replaced in one
            if (File.Exists(old)) File.Delete(old);
            File.Move(target, old);
        }
        File.Move(target + Staged, target);
    }

    /// <summary>
    /// Linux without hard links (exFAT): a copy does as well, there a running program can be replaced in one step. A copy
    /// that was cut off is no problem, the new file still waits then and nothing has to go back.
    /// </summary>
    private static bool CopyAside(string target, string old)
    {
        if (OperatingSystem.IsWindows()) return false;
        File.Copy(target, old);
        using var copy = new FileStream(old, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        copy.Flush(true);
        return true;
    }

    private static FileStream? Lock(Place place)
    {
        try
        {
            Directory.CreateDirectory(place.Work);
            return new FileStream(Path.Combine(place.Work, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException ex) { throw new UpdateException(UpdateProblem.Write, ex.Message, ex); }
    }

    private static void UndoJournal(Place place)
    {
        try
        {
            var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(JournalPath(place))) ?? throw new JsonException();
            // one folder for Windows and Linux on the same PC: the other system writes the separator its own way
            if (journal.Changes is not null) journal = journal with { Changes = journal.Changes.Select(c => c?.Path is null ? c! : c with { Path = c.Path.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar) }).ToList() };
            // no wider than what an update may write
            if (journal.Backup is null || !Regex.IsMatch(journal.Backup, BackupName) || journal.Changes is null || journal.Changes.Any(c => c?.Path is null || !AllowedOnDisk(place, c.Path)))
                throw new JsonException("journal.json");
            Undo(place, journal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new UpdateException(UpdateProblem.Undo, $"{ex.Message}\n{Path.Combine(place.Work, "backup")}", ex);
        }
    }

    /// <summary>
    /// Safe to repeat: a file that already went back has no copy in the backup any more. One file that resists does not
    /// keep the others from going back; the journal stays until all are back.
    /// </summary>
    private static void Undo(Place place, Journal journal)
    {
        var backup = Path.Combine(place.Work, "backup", journal.Backup);
        var failed = new List<string>();
        foreach (var change in Enumerable.Reverse(journal.Changes))
        {
            for (int attempt = 0; ; attempt++)
            {
                try { Back(change); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 5) { Thread.Sleep(200); continue; }
                    failed.Add(change.Path + ": " + ex.Message);
                    break;
                }
            }
        }
        if (failed.Count > 0) throw new IOException(string.Join("\n", failed));
        foreach (var change in journal.Changes) TryDelete(Path.Combine(place.Root, change.Path) + Staged);
        if (File.Exists(JournalPath(place))) File.Delete(JournalPath(place));
        try { if (Directory.Exists(backup) && !Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Any()) Directory.Delete(backup, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        void Back(Change change)
        {
            var target = Path.Combine(place.Root, change.Path);
            var old = Path.Combine(backup, change.Path);
            bool waiting = File.Exists(target) && File.Exists(target + Staged);
            // second name of a file that was not replaced yet
            if (waiting && change.Existed) TryDelete(old);
            else if (change.Existed ? File.Exists(old) : !waiting && File.Exists(target))
            {
                if (change.Existed && File.Exists(target))
                    try { File.Move(old, target, true); return; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                // a running program can be renamed but not replaced
                if (File.Exists(target)) File.Move(target, target + Undone, true);
                if (change.Existed)
                    try { File.Move(old, target); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // never leave without a program that can try again; with a new file waiting, the other one is an old leftover
                        if (!File.Exists(target) && !File.Exists(target + Staged) && File.Exists(target + Undone)) File.Move(target + Undone, target);
                        throw;
                    }
                TryDelete(target + Undone);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Files of all archives with their place below the game folder. Unchanged files are left out.</summary>
    private static List<NewFile> Collect(Place place, IReadOnlyList<(Offer Offer, byte[] Archive)> packages)
    {
        var files = new Dictionary<string, NewFile>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        // both packages hold SptAuth.Server: the newer one wins
        foreach (var (offer, archive) in packages.OrderBy(p => p.Offer.Release.Version))
        {
            var version = offer.Release.Version;
            try
            {
                using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
                bool program = false;
                foreach (var entry in zip.Entries)
                {
                    var name = entry.FullName.Replace('\\', '/');
                    if (name.EndsWith('/')) continue;
                    if (!Allowed(name, offer.Part.Exe)) throw new UpdateException(UpdateProblem.Package, entry.FullName);
                    program |= name == ProgramPath(offer.Part.Exe);
                    // on Linux root brings these to their places
                    if (place.Linux && !name.StartsWith("SPT_Runtime/", StringComparison.Ordinal)) continue;
                    if ((total += entry.Length) > MaxUnpacked) throw new UpdateException(UpdateProblem.Package, entry.FullName);
                    using var input = entry.Open();
                    var data = new byte[entry.Length];
                    input.ReadExactly(data);
                    if (input.ReadByte() != -1) throw new UpdateException(UpdateProblem.Package, entry.FullName);
                    var mod = Regex.Match(name, "^SPT_Runtime/user/mods/([^/]+)/").Groups[1].Value;
                    if (mod != "" && InstalledMod(place, mod) is { } installed && installed > version) continue;
                    if (mod != "" && place.KeepsServerMods) continue;
                    // the folder may be written differently on disk
                    var relative = name.StartsWith("SPT_Runtime/", StringComparison.Ordinal) ? Path.GetFileName(place.Runtime) + name["SPT_Runtime".Length..] : name;
                    relative = relative.Replace('/', Path.DirectorySeparatorChar);
                    files[relative] = new NewFile(relative, data);
                }
                if (!program) throw new UpdateException(UpdateProblem.Package, offer.Part.Exe);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                throw new UpdateException(UpdateProblem.Package, ex.Message, ex);
            }
        }
        return files.Values.Where(f =>
        {
            var target = Path.Combine(place.Root, f.Path);
            return !File.Exists(target) || !SHA256.HashData(File.ReadAllBytes(target)).AsSpan().SequenceEqual(SHA256.HashData(f.Data));
        }).ToList();
    }

    private static Version? InstalledMod(Place place, string mod)
    {
        try { return AssemblyName.GetAssemblyName(Path.Combine(place.Runtime, "user", "mods", mod, mod + ".dll")).Version is { } v ? Short(v) : null; }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Only files of SPT AUTH: a signed archive still cannot touch the game, SPT, profiles, other mods, or the settings,
    /// accounts and sync rules of the server.
    /// </summary>
    private static bool Allowed(string name, string exe)
    {
        if (!SafePath(name)) return false;
        if (name is LinuxProgram or "sptauth-linux/sptauth.service" or "install-linux.sh" or "README-Linux.md") return exe == LinuxProgram;
        if (Regex.IsMatch(name, @"^(README(-[A-Za-z]+)*|LICENSE-SPT-AUTH(-ThirdParty)?)\.txt\z")) return true;
        if (exe != LinuxProgram && (name == ProgramPath(exe) || name == "SPT_Runtime/logo.png")) return true;
        var mod = Regex.Match(name, @"^SPT_Runtime/user/mods/(SptAuth\.Server|Authenticator)/(.+)\z");
        return mod.Success && !Regex.IsMatch(mod.Groups[2].Value, @"(^|/)(config\.json|sync\.json)\z|^data/", RegexOptions.IgnoreCase);
    }

    private static string ProgramPath(string exe) => exe == LinuxProgram ? exe : "SPT_Runtime/" + exe;

    /// <summary>Linux: the files of a checked archive that do not belong to the server, so root handles them.</summary>
    public static List<(string Name, byte[] Data)> SystemFiles(byte[] archive)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
            var files = new List<(string, byte[])>();
            long total = 0;
            foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                if (!Allowed(entry.FullName, LinuxProgram) || (total += entry.Length) > MaxUnpacked) throw new UpdateException(UpdateProblem.Package, entry.FullName);
                if (entry.FullName.StartsWith("SPT_Runtime/", StringComparison.Ordinal)) continue;
                using var input = entry.Open();
                var data = new byte[entry.Length];
                input.ReadExactly(data);
                files.Add((entry.FullName, data));
            }
            foreach (var need in new[] { LinuxProgram, "sptauth-linux/sptauth.service", "install-linux.sh" })
                if (files.All(f => f.Item1 != need)) throw new UpdateException(UpdateProblem.Package, need);
            return files;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { throw new UpdateException(UpdateProblem.Package, ex.Message, ex); }
    }

    private static bool AllowedOnDisk(Place place, string path)
    {
        var name = path.Replace('\\', '/');
        var runtime = Path.GetFileName(place.Runtime) + "/";
        if (name.StartsWith(runtime, StringComparison.OrdinalIgnoreCase)) name = "SPT_Runtime/" + name[runtime.Length..];
        return Allowed(name, Launcher) || Allowed(name, Host) || !place.Linux && Allowed(name, LinuxLauncher);
    }

    private static bool SafePath(string path) =>
        path.Split('/', '\\').All(s => Regex.IsMatch(s, @"^[A-Za-z0-9_][A-Za-z0-9 ._-]*\z") && !s.EndsWith('.') && !s.EndsWith(' '));

    /// <summary>
    /// A new file may not be started on Linux. Drives of Windows (NTFS, exFAT) often refuse the change but let every file
    /// start, so only the result counts.
    /// </summary>
    private static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(path) | UnixFileMode.UserExecute;
        if (mode.HasFlag(UnixFileMode.GroupRead)) mode |= UnixFileMode.GroupExecute;
        if (mode.HasFlag(UnixFileMode.OtherRead)) mode |= UnixFileMode.OtherExecute;
        try { File.SetUnixFileMode(path, mode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute)) throw new IOException("chmod +x " + path);
    }

    private static void WriteThrough(string path, byte[] data)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(data);
        stream.Flush(true);
    }

    private const string BackupName = @"^[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2}_[0-9]+\.[0-9]+\.[0-9]+\z";

    private static void RemoveOldBackups(Place place)
    {
        try
        {
            foreach (var old in new DirectoryInfo(Path.Combine(place.Work, "backup")).GetDirectories()
                         .Where(d => Regex.IsMatch(d.Name, BackupName)).OrderByDescending(d => d.Name, StringComparer.Ordinal).Skip(KeepBackups))
                old.Delete(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A single-file program reads libraries from its own file on demand: call this before that file is replaced.</summary>
    public static void LoadLibraries()
    {
        var known = new HashSet<string>();
        var queue = new Queue<Assembly>([typeof(SelfUpdate).Assembly]);
        while (queue.TryDequeue(out var assembly))
            foreach (var name in assembly.GetReferencedAssemblies())
            {
                if (!known.Add(name.FullName)) continue;
                try { queue.Enqueue(Assembly.Load(name)); }
                catch (Exception ex) when (ex is IOException or BadImageFormatException) { }
            }
    }

    // ---------- restart ----------

    private const string AfterUpdate = "--after-update";

    /// <summary>Starts the new version of this program. It waits for the lock of this one, see <see cref="Acquire"/>.</summary>
    public static void StartNew()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add(AfterUpdate);
        if (Environment.GetCommandLineArgs().Contains("--software-render", StringComparer.OrdinalIgnoreCase)) start.ArgumentList.Add("--software-render");
        Process.Start(start)?.Dispose();
    }

    /// <summary>True in the first run after an update.</summary>
    public static bool IsAfterUpdate(string[] args) => args.Contains(AfterUpdate);

    /// <summary>
    /// The single-instance lock of a program. After an update the previous version may still hold it: its lock can
    /// outlive the process for a moment, so this asks for the lock itself instead of watching the process.
    /// </summary>
    public static bool Acquire(string[] args, Func<bool> tryAcquire)
    {
        var limit = Stopwatch.StartNew();
        while (!tryAcquire())
        {
            if (!IsAfterUpdate(args) || limit.Elapsed > TimeSpan.FromSeconds(30)) return false;
            Thread.Sleep(100);
        }
        return true;
    }
}
