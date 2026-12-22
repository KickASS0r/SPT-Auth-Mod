using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SptAuth.Host;

/// <summary>
/// The two files a Fika headless client needs besides the game: FikaHeadlessManager.exe and Fika.Headless.dll. Taken
/// from a folder on this PC when one has them, otherwise downloaded from Fika's own releases on GitHub (only after the
/// user agreed, only these files, only with a matching SHA-256 from GitHub).
/// </summary>
public static class HeadlessParts
{
    private const string PluginRepository = "project-fika/Fika-Headless";
    private const string ManagerRepository = "project-fika/Fika-Headless-Manager";
    private const string FikaRepository = "project-fika/Fika-Plugin";
    private const long MaxBytes = 50 * 1024 * 1024;

    public const string Plugin = @"BepInEx\plugins\Fika\Fika.Headless.dll";
    private const string PluginLicense = @"BepInEx\plugins\Fika\LICENSE-HEADLESS.md";
    private const string ManagerLicense = "FikaHeadlessManager-LICENSE.md";
    private const string FikaCore = @"BepInEx\plugins\Fika\Fika.Core.dll";

    /// <summary>A file set to put into a headless folder: from <see cref="From"/> on this PC or from <see cref="Url"/>.</summary>
    public sealed record Part(string Main, string[] Files, string? From, string Name, string Url, long Size, string Sha256)
    {
        public bool Download => From is null;
    }

    public sealed record Release(string Tag, Version Version, DateTime Published, string AssetName, string Url, long Size, string? Sha256);

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SPT-AUTH-Host", Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1"));
        return http;
    }

    public static Version? FileVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch { return null; }
    }

    public static Version? FikaVersion(string folder) => FileVersion(Path.Combine(folder, FikaCore));

    /// <summary>
    /// What <paramref name="folder"/> lacks, and where it comes from. <paramref name="folder"/> may not exist yet: then
    /// <paramref name="source"/> is the folder it will be copied from. Throws when GitHub has to be asked and does not answer.
    /// </summary>
    public static async Task<List<Part>> MissingAsync(string source, IEnumerable<string> others)
    {
        var missing = new List<Part>();
        var folders = others.Where(f => f.Length > 0 && Directory.Exists(f)).ToList();
        if (!File.Exists(Path.Combine(source, Headless.Manager)))
        {
            string[] files = [Headless.Manager, ManagerLicense];
            missing.Add(folders.FirstOrDefault(f => File.Exists(Path.Combine(f, Headless.Manager))) is { } local
                ? new Part(Headless.Manager, files, local, Headless.Manager, "", 0, "")
                : FromRelease(Headless.Manager, files, (await ReleasesAsync(ManagerRepository)).MaxBy(r => r.Version)));
        }
        if (!File.Exists(Path.Combine(source, Plugin)))
        {
            string[] files = [Plugin, PluginLicense];
            var fika = FikaVersion(source) ?? throw new InvalidOperationException(Text.T("hlNoFikaCore"));
            // only a plugin that runs next to the same Fika version
            var local = folders.FirstOrDefault(f => File.Exists(Path.Combine(f, Plugin)) && FikaVersion(f) == fika);
            missing.Add(local != null
                ? new Part(Plugin, files, local, Path.GetFileName(Plugin), "", 0, "")
                : FromRelease(Plugin, files, PluginFor(fika, await ReleasesAsync(FikaRepository), await ReleasesAsync(PluginRepository))));
        }
        return missing;
    }

    /// <summary>
    /// Fika and its headless plugin have separate version numbers and appear together. The right plugin for an installed
    /// Fika is the highest one published before the next Fika version came out.
    /// </summary>
    public static Release? PluginFor(Version fika, IEnumerable<Release> fikaReleases, IEnumerable<Release> pluginReleases)
    {
        var next = fikaReleases.Where(r => r.Version > fika).MinBy(r => r.Version);
        return pluginReleases.Where(r => next is null || r.Published < next.Published).MaxBy(r => r.Version);
    }

    private static Part FromRelease(string main, string[] files, Release? release)
    {
        if (release is null) throw new InvalidOperationException(Text.F("hlPartNoRelease", Path.GetFileName(main)));
        // without a checksum from GitHub nothing is installed
        if (release.Sha256 is null) throw new InvalidOperationException(Text.F("hlPartNoHash", release.AssetName));
        return new Part(main, files, null, release.AssetName, release.Url, release.Size, release.Sha256);
    }

    private static async Task<List<Release>> ReleasesAsync(string repository)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{repository}/releases?per_page=100");
        response.EnsureSuccessStatusCode();
        return ParseReleases(await response.Content.ReadAsStringAsync());
    }

    public static List<Release> ParseReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<Release>();
        foreach (var r in document.RootElement.EnumerateArray())
        {
            if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) continue;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) continue;
            // the Windows archive; Linux builds are .tar.gz
            var asset = r.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString()?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true);
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            result.Add(new Release(tag, new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0)),
                r.GetProperty("published_at").GetDateTime(), asset.GetProperty("name").GetString()!,
                asset.GetProperty("browser_download_url").GetString()!, asset.GetProperty("size").GetInt64(),
                digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true ? digest[7..] : null));
        }
        return result;
    }

    /// <summary>Puts the parts into the headless folder.</summary>
    public static async Task InstallAsync(IEnumerable<Part> parts, string folder)
    {
        foreach (var part in parts)
        {
            if (part.From != null)
            {
                foreach (var file in part.Files)
                {
                    var source = Path.Combine(part.From, file);
                    if (!File.Exists(source)) continue;
                    using var input = File.OpenRead(source);
                    Put(input, Path.Combine(folder, file));
                }
                continue;
            }
            Unpack(await DownloadAsync(part), part, folder);
        }
    }

    private static async Task<byte[]> DownloadAsync(Part part)
    {
        if (part.Size > MaxBytes || !part.Url.StartsWith("https://github.com/project-fika/", StringComparison.Ordinal))
            throw new InvalidDataException(part.Url);
        var data = await Http.GetByteArrayAsync(part.Url);
        return data;
    }

    /// <summary>Checks the archive and takes only the known files out of it.</summary>
    public static void Unpack(byte[] data, Part part, string folder)
    {
        if (data.LongLength != part.Size || !Convert.ToHexString(SHA256.HashData(data)).Equals(part.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Text.F("hlPartBad", part.Name));
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var entries = part.Files.ToDictionary(f => f, f => zip.Entries.FirstOrDefault(e => e.FullName.Replace('/', '\\').Equals(f, StringComparison.OrdinalIgnoreCase)));
        if (entries[part.Main] is null) throw new InvalidDataException(Text.F("hlPartBad", part.Name));
        foreach (var (file, entry) in entries)
        {
            if (entry is null) continue;
            if (entry.Length > MaxBytes) throw new InvalidDataException(Text.F("hlPartBad", part.Name));
            using var input = entry.Open();
            Put(input, Path.Combine(folder, file));
        }
    }

    /// <summary>Writes next to the target and renames: an existing file may be a hard link to the player's own game file.</summary>
    private static void Put(Stream input, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".sptauth-tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write)) input.CopyTo(output);
            File.Move(temporary, target, true);
        }
        finally
        {
            try { File.Delete(temporary); } catch { }
        }
    }

    /// <summary>
    /// Fika.Headless.dll in the player's own game folder turns that game into a headless client. Gives it to every headless
    /// folder without one or with an older one, then takes it out of the game folder. The file is never lost: when no
    /// headless folder ends up with the same file, it goes to that folder's SptAuth-sync\backup.
    /// </summary>
    public static void MovePlugin(string game, IReadOnlyList<string> headlessFolders)
    {
        if (headlessFolders.Count == 0) throw new InvalidOperationException(Text.T("hlNoFolder"));
        var original = Path.Combine(game, Plugin);
        var hash = Hash(original);
        bool kept = false;
        foreach (var folder in headlessFolders)
        {
            var target = Path.Combine(folder, Plugin);
            if (!File.Exists(target) || (FikaVersion(folder) == FikaVersion(game) && FileVersion(target) < FileVersion(original)))
                using (var input = File.OpenRead(original)) Put(input, target);
            kept |= Hash(target) == hash;
        }
        if (kept)
        {
            File.Delete(original);
            return;
        }
        var backup = Path.Combine(headlessFolders[0], "SptAuth-sync", "backup", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"), Plugin);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Move(original, backup);
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
