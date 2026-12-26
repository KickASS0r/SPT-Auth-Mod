using System.Globalization;
using System.Net.NetworkInformation;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SptAuth.Services;

namespace SptAuth.Host;

public enum Health { Ok, Unknown, Warning, Failed }

/// <summary>One mod in the diagnosis: what happened to it at the last start, and why.</summary>
public sealed record ModHealth(string Name, string? Version, Health State, string Reason);

/// <summary>The mods of one place: the server, the game on this PC or a headless folder.</summary>
public sealed record HealthReport(string Title, DateTime? LogTime, string? Notice, List<ModHealth> Mods)
{
    // the notice sums up the mods below it, it only counts when none of them is to blame
    public int Problems => Math.Max(Mods.Count(m => m.State is Health.Failed or Health.Warning), Notice != null ? 1 : 0);
}

/// <summary>
/// Compares the installed mods with what the server and BepInEx wrote at their last start. Mod code is never loaded.
/// Server messages are localised: they are recognised by the message templates in the server's own language files.
/// </summary>
public static partial class Diagnosis
{
    // ---------- server ----------

    private static readonly string[] Keys =
    [
        "modloader-loaded_mod", "modloader-no_mods_loaded", "modloader-outdated_sptversion_field", "modloader-incompatible_mod_found",
        "modloader-missing_dependency", "modloader-outdated_dependency", "modloader-x_duplicates_found", "modloader-cyclic_dependency",
        "modloader-self_dependency", "modloader-self_incompatibility",
    ];

    private static (string Runtime, List<(string Key, Regex Pattern)> List)? _templates;

    private static List<(string Key, Regex Pattern)> Templates(string runtime)
    {
        if (_templates is { } cached && cached.Runtime == runtime) return cached.List;
        var list = new List<(string, Regex)>();
        var seen = new HashSet<string>();
        var folder = Path.Combine(runtime, "SPT_Data", "database", "locales", "server");
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    foreach (var key in Keys)
                        if (document.RootElement.TryGetProperty(key, out var value) && value.GetString() is { Length: > 8 } text && seen.Add(key + text))
                            list.Add((key, Pattern(text)));
                }
                catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
            }
        _templates = (runtime, list);
        return list;
    }

    /// <summary>"Mod: {{name}} by: %s" → a pattern with one named group per {{name}} and "arg" for %s.</summary>
    private static Regex Pattern(string template)
    {
        var used = new HashSet<string>();
        var pattern = new StringBuilder("^");
        int last = 0;
        foreach (Match hole in Regex.Matches(template, @"\{\{(\w+)\}\}|%s"))
        {
            pattern.Append(Literal(template[last..hole.Index]));
            var name = hole.Groups[1].Success ? hole.Groups[1].Value : "arg";
            // "{{modName}} {{modVersion}}": the name may contain spaces, the version does not
            pattern.Append(!used.Add(name) ? $@"\k<{name}>" : name == "modVersion" ? $@"(?<{name}>\S+)" : $"(?<{name}>.+?)");
            last = hole.Index + hole.Length;
        }
        pattern.Append(Literal(template[last..])).Append(@"\s*$");
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

        // the log joins wrapped lines, so any run of white space matches any other
        static string Literal(string text) => Regex.Replace(Regex.Escape(text), @"(\\ |\\n|\\r|\\t|\s)+", @"\s+");
    }

    [GeneratedRegex(@"^(\S+)\s+\(GUID:\s*(.+?)\s*\|")]
    private static partial Regex GuidPart();

    [GeneratedRegex(@"^\s+at (?<type>[\w.`+<>]+)\.[\w<>.`|]+(\[[^\]]*\])?\(")]
    private static partial Regex Frame();

    /// <summary>The server writes this one in English only and goes on without that mod.</summary>
    [GeneratedRegex(@"^Mod `([^`]{1,100})` was built for a different version")]
    private static partial Regex OtherSpt();

    private const string LoadFailed = "Exception occured while loading a mod at path:";

    /// <summary>True for a line after which the server ran without any mod (one bad mod switches all of them off).</summary>
    public static bool IsAllModsOff(string runtime, string line) =>
        line.Length > 20 && !line.StartsWith('[') && Templates(runtime).Any(t => t.Key == "modloader-no_mods_loaded" && t.Pattern.IsMatch(line));

    /// <summary>
    /// True when somebody can already connect to the port. The log then may contain text of clients. The mod loader runs long
    /// before that, so its message about the mods is only genuine while nothing listens yet.
    /// </summary>
    public static bool IsListening(int port)
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port); }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or IOException) { return true; }
    }

    /// <summary>
    /// How long a failed start is only a suspicion: a line in the log can come from a client. A server that really failed
    /// never reports ready, a healthy one does so within seconds after it began to listen.
    /// </summary>
    public static readonly TimeSpan StartFailureGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The mods of SPT AUTH that this server cannot load because they were built for a newer SPT: .NET refuses a mod that
    /// asks for a newer server dll than the installed one. Only reads the files, so no text in the log can cause it.
    /// </summary>
    public static List<(string Mod, Version Needed, Version Installed)> NeedNewerSpt(string runtime)
    {
        var result = new List<(string, Version, Version)>();
        const string core = "SPTarkov.Server.Core";
        if (Read(Path.Combine(runtime, core + ".dll"), m => m.GetAssemblyDefinition().Version) is not { } installed) return result;
        foreach (var mod in new[] { "SptAuth.Server", "Authenticator" })
        {
            var needed = Read(Path.Combine(runtime, "user", "mods", mod, mod + ".dll"), m => m.AssemblyReferences
                .Select(m.GetAssemblyReference).Where(r => m.GetString(r.Name) == core).Select(r => r.Version).FirstOrDefault());
            if (needed != null && needed > installed) result.Add((mod, needed, installed));
        }
        return result;

        // a damaged file fails in many ways (also with an overflow) and must not hide what the other files tell
        static Version? Read(string dll, Func<MetadataReader, Version?> pick)
        {
            try
            {
                if (!File.Exists(dll)) return null;
                using var pe = new PEReader(File.OpenRead(dll));
                return pe.HasMetadata ? pick(pe.GetMetadataReader()) : null;
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>The last frame of an exception that ended the start. The server then waits for a key nobody can press.</summary>
    public static bool IsStartFailure(string line) => line.StartsWith("   at SPTarkov.Server.Program.Main(", StringComparison.Ordinal);

    private const string StartMark = "[SPT AUTH] Log started ", StartFormat = "yyyy-MM-dd HH:mm:ss zzz";

    /// <summary>First line of a new server log. The date of the file is no help: it changes with every line.</summary>
    public static string StartLine(DateTimeOffset time) => StartMark + time.ToString(StartFormat, CultureInfo.InvariantCulture);

    /// <summary>When the server of this log was started; logs of older versions only have the date of the file.</summary>
    private static DateTime StartTime(List<string> lines, string logPath) =>
        lines.Count > 0 && lines[0].StartsWith(StartMark, StringComparison.Ordinal)
        && DateTimeOffset.TryParseExact(lines[0][StartMark.Length..], StartFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.LocalDateTime : File.GetLastWriteTime(logPath);

    /// <summary>Reads the log of the last server start.</summary>
    public static HealthReport Server(string runtime, string title, string logPath)
    {
        var modsFolder = Path.Combine(runtime, "user", "mods");
        var installed = ModScanner.Scan(ModSide.Server, modsFolder, null);
        var folders = Directory.Exists(modsFolder) ? Directory.GetDirectories(modsFolder).Select(p => Path.GetFileName(p)).ToList() : [];
        var lines = ReadLog(logPath);
        var mods = new List<ModHealth>();
        // a dll straight in user/mods is never looked at
        if (Directory.Exists(modsFolder))
            foreach (var dll in Directory.EnumerateFiles(modsFolder, "*.dll"))
                mods.Add(new(Path.GetFileName(dll), null, Health.Failed, Text.T("dgLoose")));
        if (lines == null)
        {
            mods.AddRange(installed.Select(m => new ModHealth(m.Name, m.Version, Health.Unknown, Text.T("dgNoServerLog"))));
            return new(title, null, null, mods);
        }

        var templates = Templates(runtime);
        var loaded = new List<(string Name, string Version)>();
        var failedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool off = false, crashed = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (IsStartFailure(line)) crashed = true;
            if (line.StartsWith(LoadFailed, StringComparison.Ordinal))
            {
                // path and message, wrapped at 80 characters when the console mod is not loaded yet
                var block = new List<string> { line[LoadFailed.Length..] };
                while (i + 1 < lines.Count && !lines[i + 1].StartsWith("   at ", StringComparison.Ordinal) && block.Count < 12) block.Add(lines[++i]);
                var text = Squeeze(string.Join(" ", block)).Replace('\\', '/');
                var folder = folders.Where(f => text.Contains("user/mods/" + f, StringComparison.OrdinalIgnoreCase)).MaxBy(f => f.Length);
                if (folder == null) { mods.Add(new(Squeeze(block[0]), null, Health.Failed, text)); continue; }
                failedFolders.Add(folder);
                var reason = text.Contains("No Assemblies found", StringComparison.Ordinal) ? Text.T("dgNoDll")
                    : text.Contains("IModMetadata", StringComparison.Ordinal) ? Text.T("dgNoMetadata")
                    : text.Contains("Bad IL format", StringComparison.Ordinal) ? Text.T("dgBadDll")
                    : Shorten(Regex.Replace(text, @"^\s*\./user/mods/" + Regex.Escape(folder), "").Trim());
                mods.Add(new(folder, installed.FirstOrDefault(m => m.Name == folder)?.Version, Health.Failed, reason));
                continue;
            }
            // the mod loader is the first thing that runs
            if (i > 800 || line.Length == 0 || line[0] is '[' or ' ' or '>') continue;
            if (OtherSpt().Match(line) is { Success: true } other)
            {
                failedFolders.Add(other.Groups[1].Value);
                mods.Add(new(other.Groups[1].Value, installed.FirstOrDefault(m => m.Name.Equals(other.Groups[1].Value, StringComparison.OrdinalIgnoreCase))?.Version, Health.Failed, Text.T("dgOtherSpt")));
                continue;
            }
            // without the console mod long messages are wrapped: try the line alone, then joined with the next ones
            for (int join = 0; join < 5 && i + join < lines.Count; join++)
            {
                var text = join == 0 ? line : Squeeze(string.Join(" ", lines.Skip(i).Take(join + 1)));
                if (join > 0 && lines[i + join - 1].Length < 30) break;
                var (key, match) = Match(templates, text);
                if (match == null) continue;
                i += join;
                string G(string name) => match.Groups[name].Value;
                switch (key)
                {
                    case "modloader-loaded_mod":
                        loaded.Add((G("name"), GuidPart().Match(G("version")) is { Success: true } v ? v.Groups[1].Value : G("version")));
                        break;
                    case "modloader-no_mods_loaded": off = true; break;
                    case "modloader-outdated_sptversion_field":
                        mods.Add(new(G("modName"), G("modVersion"), Health.Failed, Text.F("dgWrongSpt", G("desiredSptVersion"), Backup.SptVersion(runtime))));
                        break;
                    case "modloader-incompatible_mod_found":
                        mods.Add(new(G("name"), null, Health.Failed, Text.F("dgIncompatible", G("incompatibleModName"))));
                        break;
                    case "modloader-missing_dependency":
                        mods.Add(new(G("mod"), null, Health.Failed, Text.F("dgMissingDep", G("modDependency"))));
                        break;
                    case "modloader-outdated_dependency":
                        mods.Add(new(G("mod"), null, Health.Failed, Text.F("dgOldDep", G("modDependency"), G("requiredVersion"), G("currentVersion"))));
                        break;
                    case "modloader-x_duplicates_found":
                        mods.Add(new(G("arg"), null, Health.Failed, Text.T("dgDuplicate")));
                        break;
                    default:
                        mods.Add(new(G("mod") is { Length: > 0 } own ? own : "?", null, Health.Failed, Shorten(text)));
                        break;
                }
                break;
            }
        }

        // errors at run time: the stack names the code, the metadata of the dlls says which mod it belongs to
        var types = new Lazy<Dictionary<string, string>>(() => TypesByMod(modsFolder, folders));
        var errors = new Dictionary<string, (string Message, int Count)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith("   at ", StringComparison.Ordinal) || lines[i - 1].StartsWith("   at ", StringComparison.Ordinal)) continue;
            var message = Shorten(lines[i - 1].Trim());
            for (int k = i; k < lines.Count && lines[k].StartsWith("   at ", StringComparison.Ordinal); k++)
            {
                if (Frame().Match(lines[k]) is not { Success: true } frame || Owner(types.Value, frame.Groups["type"].Value) is not { } owner) continue;
                errors[owner] = errors.TryGetValue(owner, out var e) ? (e.Message, e.Count + 1) : (message, 1);
                break;
            }
        }
        foreach (var (folder, error) in errors)
            mods.Add(new(folder, installed.FirstOrDefault(m => m.Name.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Version,
                crashed ? Health.Failed : Health.Warning, crashed ? Text.F("dgStartFailed", error.Message) : Text.F("dgErrors", error.Count, error.Message)));

        foreach (var (mod, needed, have) in NeedNewerSpt(runtime))
        {
            failedFolders.Add(mod);
            mods.RemoveAll(m => m.State == Health.Failed && m.Name.Equals(mod, StringComparison.OrdinalIgnoreCase)); // this reason is the exact one
            mods.Add(new(mod, installed.FirstOrDefault(m => m.Name.Equals(mod, StringComparison.OrdinalIgnoreCase))?.Version, Health.Failed, Text.F("dgNeedsNewerSpt", needed.ToString(3), have.ToString(3))));
        }

        // the mod loader names "author-name" or the id, the user needs to know which folder that is
        var strings = new Dictionary<string, HashSet<string>>();
        for (int i = 0; i < mods.Count; i++)
        {
            if (mods[i].State != Health.Failed || folders.Contains(mods[i].Name, StringComparer.OrdinalIgnoreCase) || mods[i].Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            var found = folders.Where(f => Names(strings.TryGetValue(f, out var s) ? s : strings[f] = StringsOf(Path.Combine(modsFolder, f)), mods[i].Name)).ToList();
            if (found.Count is 0 or > 5) continue;
            failedFolders.UnionWith(found);
            mods[i] = mods[i] with
            {
                Version = mods[i].Version ?? (found.Count == 1 ? installed.FirstOrDefault(m => m.Name == found[0])?.Version : null),
                Reason = mods[i].Reason + " " + Text.F("dgFolder", string.Join(", ", found.Select(f => @"user\mods\" + f))),
            };
        }

        if (!off)
            foreach (var (name, version) in loaded) mods.Add(new(name, version, Health.Ok, Text.T("dgLoaded")));
        else
            foreach (var mod in installed.Where(m => !failedFolders.Contains(m.Name)))
                mods.Add(new(mod.Name, mod.Version, Health.Unknown, Text.T("dgSwitchedOff")));
        var notice = off ? Text.T(Protection.Installed(runtime) ? "dgAllOffOpen" : "dgAllOff") : crashed ? Text.T("dgStartAborted") : null;
        return new(title, StartTime(lines, logPath), notice, Sort(mods));
    }

    private static (string Key, Match? Match) Match(List<(string Key, Regex Pattern)> templates, string text)
    {
        foreach (var (key, pattern) in templates)
            try
            {
                if (pattern.Match(text) is { Success: true } match) return (key, match);
            }
            catch (RegexMatchTimeoutException) { }
        return ("", null);
    }

    /// <summary>True when the texts of a mod contain this id, or the author and the name of "author-name".</summary>
    private static bool Names(HashSet<string> strings, string name)
    {
        if (strings.Contains(name)) return true;
        for (int dash = name.IndexOf('-'); dash > 0; dash = name.IndexOf('-', dash + 1))
            if (strings.Contains(name[..dash]) && strings.Contains(name[(dash + 1)..])) return true;
        return false;
    }

    /// <summary>The string literals in the dlls of a mod folder: id, author and name of the mod are among them.</summary>
    private static HashSet<string> StringsOf(string folder)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dll in Directory.EnumerateFiles(folder, "*.dll"))
        {
            try
            {
                using var pe = new PEReader(File.OpenRead(dll));
                if (!pe.HasMetadata) continue;
                var metadata = pe.GetMetadataReader();
                if (metadata.GetHeapSize(HeapIndex.UserString) == 0) continue;
                for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
                    if (metadata.GetUserString(handle) is { Length: > 0 and < 200 } text) result.Add(text);
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or OverflowException) { }
        }
        return result;
    }

    private static string? Owner(Dictionary<string, string> types, string type)
    {
        // "Mod.Class.<Method>d__3" and "Mod.Class+Inner" belong to Mod.Class
        for (var name = type.Split('+', '<')[0].TrimEnd('.'); name.Contains('.'); name = name[..name.LastIndexOf('.')])
            if (types.TryGetValue(name, out var owner)) return owner;
        return null;
    }

    private static Dictionary<string, string> TypesByMod(string modsFolder, List<string> folders)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in folders)
            foreach (var dll in Directory.EnumerateFiles(Path.Combine(modsFolder, folder), "*.dll"))
            {
                try
                {
                    using var pe = new PEReader(File.OpenRead(dll));
                    if (!pe.HasMetadata) continue;
                    var metadata = pe.GetMetadataReader();
                    foreach (var handle in metadata.TypeDefinitions)
                    {
                        var type = metadata.GetTypeDefinition(handle);
                        var space = metadata.GetString(type.Namespace);
                        // compiler helpers and bundled libraries say nothing about the mod
                        if (space.Length == 0 || space.StartsWith("System", StringComparison.Ordinal) || space.StartsWith("Microsoft", StringComparison.Ordinal)) continue;
                        result.TryAdd(space + "." + metadata.GetString(type.Name), folder);
                    }
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or OverflowException) { }
            }
        return result;
    }

    // ---------- client and headless ----------

    [GeneratedRegex(@"^\[(?<level>\w+)\s*:\s*(?<source>.*?)\] (?<text>.*)$")]
    private static partial Regex LogLine();

    [GeneratedRegex(@"^Loading \[(?<name>.+) (?<version>\S+)\]$")]
    private static partial Regex Loading();

    [GeneratedRegex(@"^(?:Could not load|Skipping|Error loading) \[(?<name>.+?) (?<version>\d\S*)\](?<rest>.*)$")]
    private static partial Regex NotLoaded();

    [GeneratedRegex(@"^Plugin \[(?<name>.+?) (?<version>\d\S*)\] targets a wrong version of BepInEx")]
    private static partial Regex WrongBepInEx();

    /// <summary>Reads BepInEx/LogOutput.log of a game folder; null when the folder has no BepInEx.</summary>
    public static HealthReport? Client(string gameFolder, string title, bool headless)
    {
        var plugins = Path.Combine(gameFolder, "BepInEx", "plugins");
        if (!Directory.Exists(plugins)) return null;
        var installed = ModScanner.Scan(ModSide.Client, plugins, null);
        var logPath = Path.Combine(gameFolder, "BepInEx", "LogOutput.log");
        var lines = ReadLog(logPath);
        if (lines == null || lines.Count == 0)
            return new(title, null, null, installed.Select(m => new ModHealth(m.Name, m.Version, Health.Unknown, Text.T("dgNoClientLog"))).ToList());

        var loaded = new Dictionary<string, string>();
        var failed = new Dictionary<string, (string Name, string Version, string Reason)>();
        var errors = new Dictionary<string, (string Message, int Count)>();
        bool complete = false;
        string? last = null;
        foreach (var line in lines)
        {
            if (LogLine().Match(line) is not { Success: true } entry) continue;
            string level = entry.Groups["level"].Value, source = entry.Groups["source"].Value.Trim(), text = entry.Groups["text"].Value.Trim();
            // the loader is called BepInEx in 4.1 and BepInXDX in 5.0
            if (source.StartsWith("BepIn", StringComparison.OrdinalIgnoreCase))
            {
                if (text == "Chainloader startup complete") complete = true;
                else if (Loading().Match(text) is { Success: true } l) loaded[Key(last = l.Groups["name"].Value)] = l.Groups["version"].Value;
                else if (NotLoaded().Match(text) is { Success: true } n) failed[Key(n.Groups["name"].Value)] = (n.Groups["name"].Value, n.Groups["version"].Value, Explain(n.Groups["rest"].Value));
                else if (WrongBepInEx().Match(text) is { Success: true } w) errors[Key(w.Groups["name"].Value)] = (Text.T("dgWrongBepInEx"), 0);
                continue;
            }
            if (level is not ("Error" or "Fatal") || source.StartsWith("Unity", StringComparison.Ordinal) || text.Length == 0) continue;
            var key = Key(source);
            errors[key] = errors.TryGetValue(key, out var e) && e.Count > 0 ? (e.Message, e.Count + 1) : (Shorten(text), 1);
        }

        var logTime = File.GetLastWriteTime(logPath);
        var mods = new List<ModHealth>();
        var used = new HashSet<string>();
        foreach (var mod in installed)
        {
            var key = Key(mod.Name);
            if (failed.TryGetValue(key, out var why) && !loaded.ContainsKey(key)) mods.Add(new(mod.Name, mod.Version, Health.Failed, why.Reason));
            else if (loaded.ContainsKey(key))
            {
                // plugins name their log source freely: "SAIN" for "SAIN", "Fika.Core" for "Fika.Core", "WTT-ClientCommonLib" …
                var error = errors.FirstOrDefault(e => e.Key == key);
                if (error.Key != null) used.Add(error.Key);
                mods.Add(error.Key == null ? new(mod.Name, mod.Version, Health.Ok, Text.T("dgLoaded"))
                    : new(mod.Name, mod.Version, Health.Warning, error.Value.Count == 0 ? error.Value.Message : Text.F("dgErrors", error.Value.Count, error.Value.Message)));
            }
            else if (mod.Path != null && File.Exists(mod.Path) && Newest(mod.Path) > logTime)
                mods.Add(new(mod.Name, mod.Version, Health.Unknown, Text.T("dgNewer")));
            else mods.Add(new(mod.Name, mod.Version, complete ? Health.Failed : Health.Unknown, Text.T(complete ? "dgNoTrace" : "dgNotReached")));
        }
        // skipped dlls the scan does not know (e.g. removed since then) and errors of sources without a plugin of that name
        foreach (var (key, why) in failed.Where(f => installed.All(m => Key(m.Name) != f.Key))) mods.Add(new(why.Name, why.Version, Health.Failed, why.Reason));
        foreach (var (key, error) in errors.Where(e => !used.Contains(e.Key) && e.Value.Count > 0 && installed.All(m => Key(m.Name) != e.Key)))
            mods.Add(new(SourceName(lines, key), null, Health.Warning, Text.F("dgErrors", error.Count, error.Message)));

        // a client that is still starting has no complete line yet: only an old log means a stuck start
        string? notice = complete || DateTime.Now - logTime < TimeSpan.FromMinutes(3) ? null : last == null ? Text.T("dgLoaderFailed") : Text.F("dgStuck", last);
        if (headless)
        {
            if (installed.FirstOrDefault(m => Key(m.Name) is "amandsgraphics" or "amandssense") is { } graphics) notice = Text.F("dgHeadlessGraphics", graphics.Name);
            else if (!File.Exists(Path.Combine(gameFolder, "NLog", "NLog.config"))) notice = Text.T("dgHeadlessNLog");
        }
        return new(title, logTime, notice, Sort(mods));
    }

    private static string Explain(string rest)
    {
        rest = rest.Trim();
        string After(string mark) => rest[(rest.IndexOf(mark, StringComparison.Ordinal) + mark.Length)..].Trim();
        if (rest.Contains("missing dependencies: ")) return Text.F("dgMissingDep", After("missing dependencies: "));
        if (rest.Contains("incompatible version: ")) return Text.F("dgClientOldDep", After("incompatible version: "));
        if (rest.Contains("incompatible with: ")) return Text.F("dgIncompatible", After("incompatible with: "));
        if (rest.Contains("dependency that was not loaded")) return Text.T("dgDepFailed");
        if (rest.Contains("newer version exists")) return Text.T("dgNewerExists");
        return Shorten(rest.TrimStart(':', ' '));
    }

    private static string SourceName(List<string> lines, string key) =>
        lines.Select(l => LogLine().Match(l)).Where(m => m.Success && Key(m.Groups["source"].Value) == key).Select(m => m.Groups["source"].Value.Trim()).FirstOrDefault() ?? key;

    private static DateTime Newest(string file) =>
        // the copy keeps the date of the build, the creation time says when it was put here
        new[] { File.GetLastWriteTime(file), File.GetCreationTime(file) }.Max();

    // ---------- shared ----------

    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static List<ModHealth> Sort(List<ModHealth> mods) =>
        mods.OrderByDescending(m => m.State).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static string Squeeze(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    /// <summary>A log another program may still write; null when there is none. Long logs: the first 6 MB hold the start.</summary>
    internal static List<string>? ReadLog(string path, int maxBytes = 6 * 1024 * 1024)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            long size = 0;
            while (size < maxBytes && reader.ReadLine() is { } line)
            {
                lines.Add(line);
                size += line.Length + 2;
            }
            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
