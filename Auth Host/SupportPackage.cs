using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Host;

/// <summary>
/// One ZIP to hand to someone who helps: versions, mod lists, diagnosis and logs. Everything goes through
/// <see cref="Redactor"/>. Never included: databases, profiles, setup codes, sign-ins, certificates, HeadlessConfig.json, fika.jsonc
/// and the request logs.
/// </summary>
public static class SupportPackage
{
    private const int Half = 1024 * 1024;

    public static string Create(string runtime, IEnumerable<string> headlessFolders, string summary, IEnumerable<HealthReport> reports, string? inviteAddress = null, IEnumerable<string>? notes = null)
    {
        var root = Backup.RootOf(runtime);
        var headless = headlessFolders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var redactor = Redactor.For(runtime, headless);
        if (inviteAddress is not null) redactor.Know(inviteAddress.LastIndexOf(':') is > 0 and var colon ? inviteAddress[..colon] : inviteAddress, "<server-address>");
        foreach (var note in notes ?? []) redactor.Know(note, "<note>");
        var file = Path.Combine(runtime, $"SptAuth-support_{DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}.zip");
        try
        {
            using var stream = new FileStream(file, FileMode.CreateNew);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(redactor.Clean(text));
            }
            void AddLog(string name, string path)
            {
                if (Read(path) is { Length: > 0 } text) Add(name, text);
            }

            Add("summary.txt", summary);
            var diagnosis = new StringBuilder();
            foreach (var report in reports)
            {
                diagnosis.AppendLine($"=== {report.Title}   log: {report.LogTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "none"}");
                if (report.Notice != null) diagnosis.AppendLine("!!  " + report.Notice);
                foreach (var mod in report.Mods) diagnosis.AppendLine($"{mod.State,-8} {mod.Name} {mod.Version}  {(mod.State == Health.Ok ? "" : mod.Reason)}".TrimEnd());
                diagnosis.AppendLine();
            }
            Add("mods.txt", diagnosis.ToString());

            foreach (var name in new[] { "SptAuthHost-server.log", "SptAuth-server.log", "SptAuth-error.log" }) AddLog("server/" + name, Path.Combine(runtime, name));
            var logs = Path.Combine(runtime, "user", "logs", "spt");
            if (Directory.Exists(logs))
                foreach (var log in new DirectoryInfo(logs).EnumerateFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(2)) AddLog("server/" + log.Name, log.FullName);
            void AddGame(string label, string folder)
            {
                foreach (var name in new[] { "LogOutput.log", "ErrorLog.log" }) AddLog($"{label}/{name}", Path.Combine(folder, "BepInEx", name));
            }
            AddGame("client", root);
            for (int i = 0; i < headless.Count; i++) AddGame($"headless-{i + 1}", headless[i]);
            return file;
        }
        catch
        {
            try { File.Delete(file); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>A log that may still be written; of a long one the start and the end.</summary>
    private static string? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string Part(long from, int count)
            {
                stream.Position = from;
                var buffer = new byte[count];
                return Encoding.UTF8.GetString(buffer, 0, stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false));
            }
            if (stream.Length <= 2 * Half) return Part(0, (int)stream.Length);
            // cut at line ends: half a token at the seam would not be recognised
            string head = Part(0, Half), tail = Part(stream.Length - Half, Half);
            return head[..(head.LastIndexOf('\n') + 1)] + $"\n[… {Backup.FormatSize(stream.Length - 2 * Half)} left out …]\n\n" + tail[(tail.IndexOf('\n') + 1)..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Takes secrets and personal data out of a text: sign-in tokens, setup codes, keys, profile ids, names, addresses.</summary>
public sealed partial class Redactor
{
    private readonly List<(Regex Pattern, string Text)> _known = [];
    private readonly Dictionary<string, string> _addresses = [];

    /// <summary>Collects what is secret or personal in this installation; the values stay in memory.</summary>
    public static Redactor For(string runtime, IEnumerable<string> headlessFolders)
    {
        var redactor = new Redactor();
        var profiles = Path.Combine(runtime, "user", "profiles");
        int n = 0;
        if (Directory.Exists(profiles))
            foreach (var file in Directory.EnumerateFiles(profiles, "*.json").Order())
            {
                n++;
                redactor.Know(Path.GetFileNameWithoutExtension(file), $"<profile-{n}>");
                foreach (var name in Names(file))
                {
                    redactor.Know(name, $"<player-{n}>");
                    // the way it stands in lines that hold JSON
                    if (JsonEncodedText.Encode(name).ToString() is var escaped && escaped != name) redactor.Know(escaped, $"<player-{n}>");
                }
            }
        foreach (var folder in headlessFolders)
            if (Headless.Inspect(folder).ProfileId is { } token) redactor.Know(token, "<headless-token>");
        if (Headless.HasFika(runtime) && Headless.ApiKey(runtime) is { } key) redactor.Know(key, "<fika-key>");
        redactor.Know(Environment.UserName, "<windows-user>");
        redactor.Know(Environment.MachineName, "<computer>");
        return redactor;
    }

    public void Know(string? value, string replacement)
    {
        // one letter or a number would tear holes into everything; two or three characters only match as written
        if (value is not { Length: >= 2 } || value.Length < 4 && (value.All(char.IsAsciiDigit) || value is "SPT" or "EFT" or "PMC" or "AI") || value is "SPT-" or "Fika" or "server" or "Admin" or "user") return;
        // ids are glued to other words ("headless_<id>"), names must stand alone
        // An escaped slash (%2F) ends in a hex digit but is still a border.
        var edge = value.Length >= 24 && value.All(char.IsAsciiHexDigit) ? "[0-9a-f]" : @"\w";
        _known.Add((new Regex($"(?:(?<=%[0-9a-f]{{2}})|(?<!{edge}))" + Regex.Escape(value) + $"(?!{edge})", (value.Length < 4 ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant), replacement));
    }

    private static IEnumerable<string> Names(string profile)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(profile));
            var root = document.RootElement;
            if (root.TryGetProperty("info", out var info) && info.TryGetProperty("username", out var user) && user.GetString() is { } u) names.Add(u);
            if (root.TryGetProperty("characters", out var characters))
                foreach (var side in new[] { "pmc", "scav" })
                    if (characters.TryGetProperty(side, out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("Info", out var i)
                        && i.ValueKind == JsonValueKind.Object && i.TryGetProperty("Nickname", out var nick) && nick.GetString() is { } name) names.Add(name);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or UnauthorizedAccessException) { }
        return names;
    }

    [GeneratedRegex(@"(?im)^(.*?\bPATH:\s*)[A-Za-z0-9+/=]{16,}\s*$")]
    private static partial Regex EncodedPath();

    [GeneratedRegex(@"(?i)(authorization""?\s*[:=]\s*""?(?:basic|bearer)?\s*|\b(?:basic|bearer)\s+(?=\S{12}))[^\s""',;]+")]
    private static partial Regex Authorization();

    [GeneratedRegex(@"(?i)(-token=|PHPSESSID""?\s*[=:]\s*""?|/ws/session/|/getwebsocket/|/notifierServer/get/|\b(?:password|passwd|passwort|api[_-]?key|secret|(?:session|access|service|auth)?[_-]?token)""?\s*[=:]\s*""?)[^\s""'&,;}]+")]
    private static partial Regex Labelled();

    [GeneratedRegex(@"eyJ[\w-]{8,}\.[\w-]+\.[\w-]+")]
    private static partial Regex Jwt();

    // an invitation holds the address of the server and a one-time code
    [GeneratedRegex(@"SPTAUTH\d*:[A-Za-z0-9+/=_-]+")]
    private static partial Regex Invitation();

    // the list that the console command "invites" prints
    [GeneratedRegex(@"(#\d+  \w+ +until [^\r\n]*?  note "")[^\r\n]*")]
    private static partial Regex InvitationNote();

    // same alphabet and shape as SetupCodes in the Authenticator
    [GeneratedRegex(@"\b[A-HJ-NP-Z2-9]{4}(?:-[A-HJ-NP-Z2-9]{4}){2,}\b")]
    private static partial Regex SetupCode();

    // ids of SPT and the game start with their creation time (years 2012 to 2027); a random token rarely does
    [GeneratedRegex(@"(?i)(?:(?<=%[0-9a-f]{2})|(?<![0-9a-f]))(?!5[0-9a-f]|6[0-9a-d])[0-9a-f]{24}(?![0-9a-f])")]
    private static partial Regex RandomId();

    [GeneratedRegex(@"(?i)(?:(?<=%[0-9a-f]{2})|(?<![0-9a-f]))(?:[0-9a-f]{32}|[0-9a-f]{40}|[0-9a-f]{64})(?![0-9a-f])")]
    private static partial Regex LongHex();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Mail();

    [GeneratedRegex(@"(?i)([a-z]:[\\/]+users[\\/]+)[^\\/\r\n""']+")]
    private static partial Regex UserFolder();

    [GeneratedRegex(@"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?!\.?\d)(:\d+)?")]
    private static partial Regex V4();

    [GeneratedRegex(@"(?i)(?<![\w:])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![\w:])")]
    private static partial Regex V6();

    public string Clean(string text)
    {
        text = EncodedPath().Replace(text, "$1<path>");
        text = UserFolder().Replace(text, "$1<windows-user>");
        text = Authorization().Replace(text, "$1<removed>");
        text = Labelled().Replace(text, "$1<removed>");
        text = Invitation().Replace(text, "<invitation>");
        text = InvitationNote().Replace(text, "$1<note>\"");
        text = Jwt().Replace(text, "<removed>");
        foreach (var (pattern, replacement) in _known) text = pattern.Replace(text, replacement);
        text = SetupCode().Replace(text, "<setup-code>");
        text = RandomId().Replace(text, "<removed-id>");
        text = LongHex().Replace(text, "<removed-hex>");
        text = Mail().Replace(text, "<mail>");
        var before = text;
        text = V4().Replace(text, m => IsAddress(before, m) ? Address(m.Value.Split(':')[0]) + m.Groups[5].Value : m.Value);
        return V6().Replace(text, m => m.Value is not ("::1" or "::") && IPAddress.TryParse(m.Value, out _) ? Address(m.Value) : m.Value);
    }

    [GeneratedRegex(@"(?i)(?:\bv|\bversion""?\s*[:=]?\s*""?v?)$")]
    private static partial Regex VersionBefore();

    /// <summary>Everything that can be an address is one, except where it is clearly a version: 5.0.0.0, v1.4.2.1, "Version=1.2.3.4".</summary>
    private static bool IsAddress(string text, Match m)
    {
        var parts = Enumerable.Range(1, 4).Select(i => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
        if (parts.Any(p => p > 255) || parts[0] is 0 or 127) return false;
        if (m.Groups[5].Success) return true;
        if (parts[3] == 0 && (parts[2] == 0 || parts[0] < 10)) return false;
        int from = Math.Max(0, m.Index - 16);
        return !VersionBefore().IsMatch(text[from..m.Index]);
    }

    // the same address keeps the same number, so a log can still be followed
    private string Address(string address)
    {
        if (!_addresses.TryGetValue(address, out var name)) _addresses[address] = name = $"<address-{_addresses.Count + 1}>";
        return name;
    }
}
