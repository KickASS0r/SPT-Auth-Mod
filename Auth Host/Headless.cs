using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SptAuth.Host;

/// <summary>
/// Fika headless clients (SPT 4.1 with Fika 2, SPT 5.0 with Fika 3). Everything here works on files and processes; the
/// window part is in MainWindow.Headless.cs.
///
/// Start of one client: FikaHeadlessManager.exe --prepare (patches the client from *.spt-bak and downloads the bundles,
/// then ends), then EscapeFromTarkov.exe with the same arguments the manager would use. The host owns the game process
/// that way: memory, CPU, stop and restart (Fika ends a headless client after "restartAfterAmountOfRaids" raids).
/// </summary>
public static partial class Headless
{
    public const string Config = "HeadlessConfig.json";
    public const string Manager = "FikaHeadlessManager.exe";
    public const string Game = "EscapeFromTarkov.exe";

    public static string FikaFolder(string runtime) => Path.Combine(runtime, "user", "mods", "fika-server");
    public static string FikaConfig(string runtime) => Path.Combine(FikaFolder(runtime), "assets", "configs", "fika.jsonc");
    public static bool HasFika(string runtime) => Directory.Exists(FikaFolder(runtime));

    private static readonly JsonDocumentOptions Jsonc = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // ---------- profiles and Fika settings ----------

    public sealed record Profile(string Id, string Name);

    /// <summary>Headless profiles of the server: Fika names them "headless_&lt;id&gt;"; an alias from fika.jsonc wins.</summary>
    public static List<Profile> Profiles(string runtime)
    {
        var aliases = Aliases(runtime);
        var list = new List<Profile>();
        var folder = Path.Combine(runtime, "user", "profiles");
        if (!Directory.Exists(folder)) return list;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                // the account part comes first in a profile file; enough to tell a headless profile
                using var stream = File.OpenRead(file);
                var buffer = new byte[Math.Min(stream.Length, 8192)];
                int read = stream.Read(buffer, 0, buffer.Length);
                var head = Encoding.UTF8.GetString(buffer, 0, read);
                var match = UserName().Match(head);
                if (!match.Success || !match.Groups[1].Value.StartsWith("headless_", StringComparison.Ordinal)) continue;
                var id = Path.GetFileNameWithoutExtension(file);
                list.Add(new Profile(id, aliases.TryGetValue(id, out var alias) && alias.Length > 0 ? alias : match.Groups[1].Value));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [GeneratedRegex("\"username\"\\s*:\\s*\"([^\"]*)\"")]
    private static partial Regex UserName();

    private static Dictionary<string, string> Aliases(string runtime)
    {
        var result = new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FikaConfig(runtime)), Jsonc);
            if (doc.RootElement.TryGetProperty("headless", out var h) && h.TryGetProperty("profiles", out var p)
                && p.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Object)
                foreach (var alias in a.EnumerateObject())
                    if (alias.Value.ValueKind == JsonValueKind.String) result[alias.Name] = alias.Value.GetString() ?? "";
        }
        catch { }
        return result;
    }

    /// <summary>Fika's web API key (server.apiKey in fika.jsonc), or null.</summary>
    public static string? ApiKey(string runtime)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FikaConfig(runtime)), Jsonc);
            return doc.RootElement.TryGetProperty("server", out var s) && s.TryGetProperty("apiKey", out var k) && k.ValueKind == JsonValueKind.String
                ? k.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A number from the "headless" part of fika.jsonc ("amount" or "restartAfterAmountOfRaids").</summary>
    public static int? FikaNumber(string runtime, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FikaConfig(runtime)), Jsonc);
            if (!doc.RootElement.TryGetProperty("headless", out var h)) return null;
            if (name == "amount") return h.TryGetProperty("profiles", out var p) && p.TryGetProperty("amount", out var a) && a.TryGetInt32(out var v) ? v : null;
            return h.TryGetProperty(name, out var n) && n.TryGetInt32(out var value) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Changes one number in fika.jsonc in place, so its comments and layout stay. Only the first occurrence of the
    /// key after "headless" is touched. Returns an error text or null.
    /// </summary>
    public static string? SetFikaNumber(string runtime, string name, int value)
    {
        try
        {
            var path = FikaConfig(runtime);
            var text = File.ReadAllText(path);
            int headless = text.IndexOf("\"headless\"", StringComparison.Ordinal);
            if (headless < 0) return "fika.jsonc: \"headless\"";
            var key = new Regex("(\"" + Regex.Escape(name) + "\"\\s*:\\s*)(-?\\d+)");
            var match = key.Match(text, headless);
            if (!match.Success) return "fika.jsonc: \"" + name + "\"";
            text = text[..match.Groups[2].Index] + value + text[(match.Groups[2].Index + match.Groups[2].Length)..];
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Sets (or with an empty name removes) the alias of a headless profile in fika.jsonc, headless.profiles.aliases
    /// (profile id → name). Fika shows the alias to players instead of "headless_…". Only the aliases object is
    /// rewritten, so every other value and comment in the file stays as it is. Fika reads it at server start.
    /// </summary>
    public static string? SetAlias(string runtime, string profileId, string? name)
    {
        try
        {
            var path = FikaConfig(runtime);
            var text = File.ReadAllText(path);
            int headless = text.IndexOf("\"headless\"", StringComparison.Ordinal);
            if (headless < 0) return "fika.jsonc: \"headless\"";
            var key = new Regex("\"aliases\"\\s*:\\s*\\{").Match(text, headless);
            if (!key.Success) return "fika.jsonc: \"aliases\"";
            int open = key.Index + key.Length - 1;
            int close = MatchingBrace(text, open);
            if (close < 0) return "fika.jsonc: \"aliases\" }";
            var aliases = new List<KeyValuePair<string, string>>();
            using (var doc = JsonDocument.Parse(text[open..(close + 1)], Jsonc))
                foreach (var alias in doc.RootElement.EnumerateObject())
                    if (alias.Name != profileId && alias.Value.ValueKind == JsonValueKind.String)
                        aliases.Add(new(alias.Name, alias.Value.GetString() ?? ""));
            if (!string.IsNullOrWhiteSpace(name)) aliases.Add(new(profileId, name.Trim()));
            int lineStart = text.LastIndexOf('\n', key.Index) + 1;
            string indent = text[lineStart..key.Index];
            if (indent.Trim().Length > 0) indent = "      ";
            var plain = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            string body = aliases.Count == 0 ? "{}"
                : "{\n" + string.Join(",\n", aliases.Select(a => indent + "  " + JsonSerializer.Serialize(a.Key, plain) + ": " + JsonSerializer.Serialize(a.Value, plain)))
                  + "\n" + indent + "}";
            text = text[..open] + body + text[(close + 1)..];
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Index of the brace closing the one at <paramref name="open"/>, skipping strings and comments; -1 if none.</summary>
    private static int MatchingBrace(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                for (i++; i < text.Length && text[i] != '"'; i++)
                    if (text[i] == '\\') i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return -1;
                i = end + 1;
            }
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return -1;
    }

    [GeneratedRegex("^[0-9a-f]{24}$")]
    private static partial Regex ProfileId();

    /// <summary>
    /// Takes a headless profile away while the server is stopped: Fika's minimum ("amount") goes down first, otherwise Fika
    /// creates a new profile at the next start; then alias and Fika's generated script folder; the profile file itself moves
    /// to <paramref name="keepIn"/>. Refuses every profile that is not a headless one. Returns an error text or null.
    /// </summary>
    public static string? RemoveProfile(string runtime, string profileId, string keepIn)
    {
        var profiles = Profiles(runtime);
        if (!ProfileId().IsMatch(profileId) || profiles.All(p => p.Id != profileId)) return profileId + ": no headless profile";
        try
        {
            int left = profiles.Count - 1;
            if ((FikaNumber(runtime, "amount") ?? 0) > left && SetFikaNumber(runtime, "amount", left) is { } amountError) return amountError;
            if (Aliases(runtime).ContainsKey(profileId) && SetAlias(runtime, profileId, null) is { } aliasError) return aliasError;
            var script = Path.Combine(FikaFolder(runtime), "assets", "scripts", profileId);
            if (Directory.Exists(script)) Directory.Delete(script, true);
            Directory.CreateDirectory(keepIn);
            File.Move(Path.Combine(runtime, "user", "profiles", profileId + ".json"),
                Path.Combine(keepIn, $"{profileId}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json"));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    // ---------- Fika web API ----------

    public sealed record Online(string ProfileId, bool Ready, int Players);

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        // the SPT server has a self-signed certificate; only the server's own address from its config is asked
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
    }) { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Connected headless clients from fika/api/headless; null when the server or the API does not answer.</summary>
    public static async Task<Dictionary<string, Online>?> OnlineAsync(string runtime)
    {
        var json = await ApiAsync(runtime, HttpMethod.Get, "fika/api/headless");
        if (json is not { } root || !root.TryGetProperty("headlessClients", out var clients) || clients.ValueKind != JsonValueKind.Array) return null;
        var result = new Dictionary<string, Online>();
        foreach (var c in clients.EnumerateArray())
        {
            var id = c.TryGetProperty("profileId", out var p) ? p.GetString() ?? "" : "";
            // EHeadlessState: Ready / NotReady, as a number or as text depending on the serializer
            bool ready = c.TryGetProperty("state", out var s) && (s.ValueKind == JsonValueKind.String
                ? s.GetString()?.Equals("Ready", StringComparison.OrdinalIgnoreCase) == true
                : s.ValueKind == JsonValueKind.Number && s.GetInt32() == 0);
            int players = c.TryGetProperty("players", out var n) && n.TryGetInt32(out var count) ? count : 0;
            result[id] = new Online(id, ready, players);
        }
        return result;
    }

    /// <summary>New headless profile (fika/api/createheadlessprofile, no server restart needed); its id or an error.</summary>
    public static async Task<(string? Id, string? Error)> CreateProfileAsync(string runtime)
    {
        try
        {
            var json = await ApiAsync(runtime, HttpMethod.Post, "fika/api/createheadlessprofile", throwOnError: true);
            return json is { } root && root.TryGetProperty("id", out var id) ? (id.GetString(), null) : (null, "no answer");
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<JsonElement?> ApiAsync(string runtime, HttpMethod method, string path, bool throwOnError = false)
    {
        try
        {
            var url = MainWindow.SicUrl(runtime, out _);
            var key = ApiKey(runtime);
            if (url is null || string.IsNullOrEmpty(key)) throw new InvalidOperationException("fika.jsonc: apiKey");
            using var request = new HttpRequestMessage(method, url + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (method == HttpMethod.Post) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode} {body}".Trim());
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        catch when (!throwOnError)
        {
            return null;
        }
    }

    // ---------- one game folder ----------

    public sealed record FolderInfo(bool HasGame, bool HasManager, bool HasPlugin, string? ProfileId, string? BackendUrl);

    public static FolderInfo Inspect(string folder)
    {
        bool game = File.Exists(Path.Combine(folder, Game));
        bool manager = File.Exists(Path.Combine(folder, Manager));
        bool plugin = File.Exists(Path.Combine(folder, "BepInEx", "plugins", "Fika", "Fika.Headless.dll"));
        string? profile = null, backend = null;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, Config)));
            profile = (string?)node?["ProfileId"];
            backend = (string?)node?["BackendUrl"];
        }
        catch { }
        return new FolderInfo(game, manager, plugin, string.IsNullOrWhiteSpace(profile) ? null : profile, backend);
    }

    /// <summary>
    /// Writes HeadlessConfig.json (ProfileId = service token or profile id, BackendUrl) and keeps other keys of an
    /// existing file. The value is a secret when it is a service token: it is only written to this file.
    /// </summary>
    public static string? WriteConfig(string folder, string profileOrToken, string backendUrl)
    {
        try
        {
            var path = Path.Combine(folder, Config);
            JsonObject node;
            try { node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? []; }
            catch { node = []; }
            node["ProfileId"] = profileOrToken;
            node["BackendUrl"] = backendUrl;
            node["StartMinimized"] ??= true;
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Game processes of this folder that run now (started by us, by the manager or by hand).</summary>
    public static List<Process> GameProcesses(string folder)
    {
        var exe = Path.GetFullPath(Path.Combine(folder, Game));
        var found = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Game)))
        {
            try
            {
                if (string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) { found.Add(process); continue; }
            }
            catch { }
            process.Dispose();
        }
        return found;
    }

    // ---------- second game folder ----------

    /// <summary>True for an existing folder without any entry.</summary>
    public static bool IsEmptyFolder(string path) => Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any();

    public sealed record ClonePlan(string Source, string Target, int Links, int Copies, long CopyBytes, long LinkBytes, bool OwnGame);

    /// <summary>
    /// Plan for a new game folder next to <paramref name="source"/>: big read-only game data (EscapeFromTarkov_Data
    /// without Managed, the bundle cache, files that already are hard links) becomes hard links, so the new folder
    /// costs little space; everything a client writes (the files SPT patches, BepInEx, configs, logs) is copied.
    /// From SPT_Runtime only what a client uses is taken: SPT_Data\Launcher (patches), user\cache and the bundles of the
    /// server mods. Never followed: junctions and other reparse points.
    /// <paramref name="ownGame"/>: the source is the player's own game folder, which holds more than a client needs (server,
    /// tools, backups): only the known parts of the game are taken. On another drive everything is copied.
    /// </summary>
    public static ClonePlan PlanClone(string source, string? target = null, bool ownGame = false)
    {
        source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        if (target != null)
        {
            target = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
            if (!IsEmptyFolder(target)) throw new IOException(target + ": not empty");
            if (target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException(Text.F("hlCloneInside", source));
        }
        else
        {
            target = source + (ownGame ? "-Headless" : "-2");
            for (int n = ownGame ? 2 : 3; Directory.Exists(target) || File.Exists(target); n++) target = source + (ownGame ? "-Headless" : "-") + n;
        }
        int links = 0, copies = 0;
        long copyBytes = 0, linkBytes = 0;
        foreach (var (file, link) in CloneFiles(source, target, ownGame))
        {
            long size = new FileInfo(file).Length;
            if (link) { links++; linkBytes += size; }
            else { copies++; copyBytes += size; }
        }
        long free = new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace;
        if (free < copyBytes + (1L << 30)) throw new IOException(Text.F("hlCloneSpace", Path.GetPathRoot(target), free / 1073741824.0, copyBytes / 1073741824.0));
        return new ClonePlan(source, target, links, copies, copyBytes, linkBytes, ownGame);
    }

    public static async Task<string?> CloneAsync(ClonePlan plan, string backendUrl, IProgress<int> progress)
    {
        return await Task.Run(() =>
        {
            try
            {
                // an empty folder the user picked is fine, anything else is never written into
                if (File.Exists(plan.Target) || (Directory.Exists(plan.Target) && !IsEmptyFolder(plan.Target))) return plan.Target + ": not empty";
                Directory.CreateDirectory(plan.Target);
                int done = 0, total = plan.Links + plan.Copies;
                foreach (var (file, link) in CloneFiles(plan.Source, plan.Target, plan.OwnGame))
                {
                    var rel = Path.GetRelativePath(plan.Source, file);
                    var destination = Path.Combine(plan.Target, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if (link)
                    {
                        if (!CreateHardLink(destination, file, IntPtr.Zero))
                            throw new IOException($"{rel}: hard link failed ({Marshal.GetLastWin32Error()})");
                    }
                    else
                    {
                        // shared read: a running client keeps some of its files open
                        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
                        input.CopyTo(output);
                    }
                    if (++done % 200 == 0) progress.Report(done * 100 / Math.Max(1, total));
                }
                // a fresh config without the source's token: it gets its own profile and token in "Set up"
                return WriteConfig(plan.Target, "", backendUrl);
            }
            catch (Exception ex)
            {
                // a half-made folder is of no use; removing it deletes only its own copies and the link names
                try { if (Directory.Exists(plan.Target)) Directory.Delete(plan.Target, true); } catch { }
                return ex.Message;
            }
        });
    }

    /// <summary>
    /// Folders EFT reads from its own folder that a headless folder may lack. Without NLog\NLog.config EFT throws in
    /// AbstractApplication.Awake, never reaches the main menu and so never registers with Fika (found 20.12.2026).
    /// </summary>
    public static readonly string[] GameFolders = ["NLog"];

    /// <summary>Copies files of <see cref="GameFolders"/> that are missing in the headless folder. Never overwrites.</summary>
    public static int EnsureGameFiles(string gameRoot, string folder)
    {
        if (string.Equals(Path.GetFullPath(gameRoot).TrimEnd('\\'), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return 0;
        int copied = 0;
        foreach (var name in GameFolders)
        {
            var source = Path.Combine(gameRoot, name);
            if (!Directory.Exists(source)) continue;
            foreach (var file in Walk(source))
            {
                var destination = Path.Combine(folder, name, Path.GetRelativePath(source, file));
                if (File.Exists(destination)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
                copied++;
            }
        }
        return copied;
    }

    /// <summary>
    /// SPT 5.0 keeps the game's registry values in user\sptRegistry\registry.json. Fika.Headless 2.0.0 marks the season
    /// intro as seen at the end of its Load(), but UnityEngine.PlayerPrefs throws there with SPT 5.0.0, so a fresh headless
    /// folder waits for that intro forever and never registers with Fika (found 22.12.2026). Writes the same value before
    /// the start; other values stay, an unreadable file is left alone. Returns true when it wrote something.
    /// </summary>
    public static bool SkipSeasonIntro(string folder)
    {
        const string key = "seasons_intro_shown";
        if (!Directory.Exists(Path.Combine(folder, "BepInEx", "plugins", "sptushonka"))) return false;
        var path = Path.Combine(folder, "SPT_Runtime", "user", "sptRegistry", "registry.json");
        JsonObject values = [];
        if (File.Exists(path))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject existing) return false;
                values = existing;
            }
            catch (JsonException) { return false; }
        }
        if (values.ContainsKey(key)) return false;
        values[key] = 1;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, values.ToJsonString());
        File.Move(temporary, path, true);
        return true;
    }

    /// <summary>Folders of a game folder a client needs (both game lines). Everything else there is not part of the game.</summary>
    private static readonly string[] ClientFolders = ["escapefromtarkov_data", "bepinex", "spt_runtime", "d3d12", "dotnet", "monobleedingedge", "nlog"];

    /// <summary>Graphics mods Fika.Headless refuses to run with (same as in the default sync rules).</summary>
    private const string GraphicsMod = "bepinex\\plugins\\amandsgraphics";

    private static bool PartOfGame(string lower)
    {
        int slash = lower.IndexOf('\\');
        if (slash > 0) return ClientFolders.Contains(lower[..slash]) && !lower.StartsWith(GraphicsMod, StringComparison.Ordinal);
        return lower == Game.ToLowerInvariant() || lower == Manager.ToLowerInvariant() || lower.StartsWith("license", StringComparison.Ordinal)
            || lower.StartsWith("fikaheadlessmanager", StringComparison.Ordinal) || Path.GetExtension(lower) is ".dll" or ".ini" or ".config" or ".spt-bak";
    }

    /// <summary>
    /// Files SPT patches (one .delta each). A client patches them again before every start, so they must never be the same
    /// file as in the player's game: 4.1 Managed\Assembly-CSharp.dll, 5.0 GameAssembly.dll and global-metadata.dat.
    /// </summary>
    private static HashSet<string> PatchedFiles(string source)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var patches = Path.Combine(source, "SPT_Runtime", "SPT_Data", "Launcher", "Patches");
        if (!Directory.Exists(patches)) return result;
        foreach (var set in Directory.GetDirectories(patches))
            foreach (var delta in Directory.EnumerateFiles(set, "*.delta", SearchOption.AllDirectories))
                result.Add(Path.GetRelativePath(set, delta)[..^".delta".Length]);
        return result;
    }

    private static IEnumerable<(string File, bool Link)> CloneFiles(string source, string target, bool ownGame)
    {
        var patched = PatchedFiles(source);
        // hard links only exist within one drive
        bool sameDrive = string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        foreach (var file in Walk(source, ownGame ? folder => ClientFolders.Contains(Path.GetFileName(folder).ToLowerInvariant()) : null))
        {
            var rel = Path.GetRelativePath(source, file).Replace('/', '\\');
            var lower = rel.ToLowerInvariant();
            if (ownGame && !PartOfGame(lower)) continue;
            if (lower == Config.ToLowerInvariant() || lower.EndsWith(".log", StringComparison.Ordinal) || lower.StartsWith("logs\\", StringComparison.Ordinal)
                || lower.StartsWith("bepinex\\logoutput", StringComparison.Ordinal) || lower.StartsWith("bepinex\\cache\\", StringComparison.Ordinal))
                continue;
            if (lower.StartsWith("spt_runtime\\", StringComparison.Ordinal))
            {
                // the client part only, never the server itself (a test copy keeps its server in the same folder)
                if (lower.StartsWith("spt_runtime\\spt_data\\launcher\\", StringComparison.Ordinal)) { yield return (file, false); continue; }
                // of the player's own cache only the bundles: a file somebody writes to must not be shared
                if (lower.StartsWith(ownGame ? "spt_runtime\\user\\cache\\bundles\\" : "spt_runtime\\user\\cache\\", StringComparison.Ordinal)) { yield return (file, sameDrive); continue; }
                if (lower.StartsWith("spt_runtime\\user\\mods\\", StringComparison.Ordinal)
                    && (ownGame ? lower.Contains("\\bundles\\", StringComparison.Ordinal) : LinkCount(file) > 1)) { yield return (file, sameDrive); continue; }
                continue;
            }
            bool data = lower.StartsWith("escapefromtarkov_data\\", StringComparison.Ordinal) && !lower.StartsWith("escapefromtarkov_data\\managed\\", StringComparison.Ordinal);
            if (patched.Contains(rel) || lower.EndsWith(".spt-bak", StringComparison.Ordinal) || lower.StartsWith("escapefromtarkov_data\\il2cpp_data\\metadata\\", StringComparison.Ordinal))
            {
                yield return (file, false);
                continue;
            }
            yield return (file, sameDrive && (data || (!ownGame && LinkCount(file) > 1)));
        }
    }

    private static IEnumerable<string> Walk(string folder, Func<string, bool>? top = null)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(current);
                folders = Directory.GetDirectories(current);
            }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var file in files)
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return file;
            foreach (var sub in folders)
                if ((top is null || current != folder || top(sub)) && (new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(sub);
        }
    }

    private static uint LinkCount(string file)
    {
        try
        {
            using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info) ? info.NumberOfLinks : 1;
        }
        catch
        {
            return 1;
        }
    }

    // BY_HANDLE_FILE_INFORMATION: FILETIME is two DWORDs (4-byte aligned), so no 64-bit fields here; a long would add
    // padding after FileAttributes and NumberOfLinks would read the wrong field
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);
}

/// <summary>One running headless client: prepare with the manager, then the game process.</summary>
public sealed class HeadlessRun
{
    public required HeadlessSetting Setting { get; init; }
    public Process? Game { get; private set; }
    /// <summary>Set by the host before the mod sync, so that a stop also reaches a client that is not started yet.</summary>
    public bool Preparing { get; set; }
    public bool UserStop { get; set; }
    /// <summary>Counts the stops: a start that waits for the end of this run is called off by another one.</summary>
    public int Stops { get; private set; }
    public DateTime StartedAt { get; private set; }
    public readonly List<DateTime> QuickEnds = [];
    private TimeSpan _lastCpu;
    private DateTime _lastCpuAt;
    private (long Bytes, double Cpu)? _lastUsage;
    private Process? _manager;

    public bool Running => Preparing || Game is { HasExited: false };

    /// <summary>Runs "FikaHeadlessManager.exe --prepare" (patch, bundles) and then the game. Returns an error text or null.</summary>
    public async Task<string?> StartAsync(Action<string> line, Action<int> exited)
    {
        var folder = Setting.Folder;
        var info = Headless.Inspect(folder);
        if (!info.HasGame || !info.HasManager) return Text.F("hlNoGame", folder);
        if (info.ProfileId is null || info.BackendUrl is null) return Text.T("hlNotSetUp");
        Preparing = true;
        try
        {
            var prepare = new ProcessStartInfo(Path.Combine(folder, Headless.Manager), "--prepare")
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using (var manager = _manager = Process.Start(prepare))
            {
                if (manager is null) return Headless.Manager;
                // redirected input: the manager does not wait for a key when it gives up
                manager.StandardInput.Close();
                manager.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) line(Ansi.Strip(e.Data).Trim()); };
                manager.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) line(Ansi.Strip(e.Data).Trim()); };
                manager.BeginOutputReadLine();
                manager.BeginErrorReadLine();
                await manager.WaitForExitAsync();
                _manager = null;
                if (UserStop) return null;
                if (manager.ExitCode != 0) return Text.F("hlPrepareFailed", manager.ExitCode);
            }

            // as the manager does: keep the previous client log
            var log = Path.Combine(folder, "BepInEx", "LogOutput.log");
            try { if (File.Exists(log)) File.Move(log, Path.Combine(folder, "BepInEx", "LogOutput_prev.log"), true); } catch { }

            var game = new ProcessStartInfo(Path.Combine(folder, Headless.Game))
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                // same arguments as FikaHeadlessManager (HeadlessRunner.BuildStartArguments), without graphics
                Arguments = $"-token={info.ProfileId} -config={{'BackendUrl':'{info.BackendUrl}','Version':'live'}} -nographics -batchmode --enable-console true",
            };
            var process = Process.Start(game);
            if (process is null) return Headless.Game;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                int code;
                try { code = process.ExitCode; } catch { code = -1; }
                exited(code);
            };
            Game = process;
            StartedAt = DateTime.Now;
            _lastCpuAt = default;
            _lastUsage = null;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            Preparing = false;
        }
    }

    public void Stop()
    {
        UserStop = true;
        Stops++;
        try { if (_manager is { HasExited: false } manager) manager.Kill(true); } catch { }
        try { if (Game is { HasExited: false } game) game.Kill(true); } catch { }
    }

    public void Release()
    {
        Game?.Dispose();
        Game = null;
    }

    /// <summary>Memory and CPU share; cards and monitor ask in the same second and get the same value.</summary>
    public (long Bytes, double Cpu)? Usage()
    {
        var process = Game;
        if (process is null) return null;
        try
        {
            if (process.HasExited) return null;
            process.Refresh();
            var now = DateTime.UtcNow;
            if (_lastUsage != null && now - _lastCpuAt < TimeSpan.FromMilliseconds(500)) return _lastUsage;
            var cpu = process.TotalProcessorTime;
            double share = 0;
            if (_lastCpuAt != default && now > _lastCpuAt)
                share = (cpu - _lastCpu).TotalMilliseconds / ((now - _lastCpuAt).TotalMilliseconds * Environment.ProcessorCount) * 100;
            _lastCpu = cpu;
            _lastCpuAt = now;
            return _lastUsage = (process.WorkingSet64, Math.Clamp(share, 0, 100));
        }
        catch
        {
            return null;
        }
    }
}
