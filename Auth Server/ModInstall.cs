using System.Text.Json;

namespace SptAuth.Shared;

/// <summary>
/// Hands mods the server owner chose in the SIC from the Authenticator to the program that starts the server (SPT AUTH
/// Host, SPT AUTH for Linux). The mod only stages the checked files; they are moved into place while the server is off,
/// and taken out again when the server does not come up with them. Nothing that exists is ever replaced, so taking them
/// out is all it needs to be back at the state before.
/// Everything lies in SPT_Runtime/user/SptAuthInstall. Shared source file, linked into each project.
/// </summary>
internal static class ModInstall
{
    /// <summary>Set by the starting program: it can put staged mods in place and restart the server.</summary>
    public const string Variable = "SPT_AUTH_INSTALLER";
    /// <summary>Line of the mod for the starting program: "@json modinstall {...}".</summary>
    public const string Message = "@json modinstall ";

    public const string Ready = "ready", Trial = "trial";
    /// <summary>So long the server has to go on after it first worked with the new mods.</summary>
    public static readonly TimeSpan Proof = TimeSpan.FromSeconds(30);
    private const int MaxUnits = 200;

    /// <param name="Units">Topmost new files and folders, "SPT_Runtime/user/mods/X" or "BepInEx/plugins/Y", always with '/'.</param>
    public sealed record Package(string Guid, string Name, string Version, List<string> Units);
    public sealed record Plan(string Id, string By, DateTime Utc, string State, List<Package> Packages)
    {
        public IEnumerable<string> Units => Packages.SelectMany(p => p.Units);
        public string Mods => string.Join(", ", Packages.Select(p => $"{p.Name} {p.Version}"));
    }

    /// <param name="Problem">null: in place. Otherwise mods-off, not-ready, ended, protection, timeout, interrupted, exists or files.</param>
    /// <param name="Left">Client files that could not be taken out again (in use), to be deleted by hand.</param>
    public sealed record Outcome(string Id, DateTime Utc, string Mods, string By, string? Problem, List<string>? Left = null);

    /// <summary>The only folders a package may add to.</summary>
    public static readonly string[] Roots = ["SPT_Runtime/user/mods", "BepInEx/plugins", "BepInEx/patchers", "BepInEx/config"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Folder(string runtime) => Path.Combine(runtime, "user", "SptAuthInstall");
    /// <summary>The staged files, below it the same tree as in the game folder.</summary>
    public static string Staged(string runtime) => Path.Combine(Folder(runtime), "new");
    /// <summary>What was taken out last, kept until the next installation.</summary>
    public static string Removed(string runtime) => Path.Combine(Folder(runtime), "removed");
    public static string PlanFile(string runtime) => Path.Combine(Folder(runtime), "plan.json");
    private static string OutcomeFile(string runtime) => Path.Combine(Folder(runtime), "result.json");

    /// <summary>What was taken out by which installation, so that a second try does not throw away what the first one kept.</summary>
    private static string RemovedBy(string runtime) => Path.Combine(Folder(runtime), "removed.id");

    /// <summary>The file could be read, but it is no plan: waiting does not help.</summary>
    public sealed class DamagedException(Exception? inner = null) : IOException("plan.json is damaged", inner);

    /// <summary>Null when there is none. A file that is there but cannot be read throws <see cref="IOException"/>.</summary>
    public static Plan? Read(string runtime)
    {
        string text;
        try { text = File.ReadAllText(PlanFile(runtime)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
        try
        {
            var plan = JsonSerializer.Deserialize<Plan>(text);
            if (plan is not { Id: not null, By: not null, State: Ready or Trial, Packages: { Count: > 0 } packages }
                || packages.Any(p => p is not { Guid: not null, Name: not null, Version: not null, Units: { Count: > 0 } units } || !units.All(IsUnit))
                || plan.Units.Count() > MaxUnits || plan.Units.Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Units.Count())
                throw new DamagedException();
            return plan;
        }
        catch (JsonException ex) { throw new DamagedException(ex); }
    }

    public static Outcome? Last(string runtime)
    {
        try { return JsonSerializer.Deserialize<Outcome>(File.ReadAllText(OutcomeFile(runtime))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The files are staged: from now on the next start puts them in place.</summary>
    public static void Announce(string runtime, Plan plan) => Write(PlanFile(runtime), plan);

    /// <summary>Drops a plan that is not in place yet. False when there is none, or when it is being tried out.</summary>
    public static bool Cancel(string runtime)
    {
        if (Read(runtime) is not { State: Ready }) return false;
        Retry(() => File.Delete(PlanFile(runtime)));
        Delete(Staged(runtime));
        return true;
    }

    /// <summary>Puts a damaged plan aside. False when it is not damaged.</summary>
    public static bool Discard(string runtime)
    {
        try { Read(runtime); return false; }
        catch (DamagedException) { }
        Retry(() => File.Move(PlanFile(runtime), PlanFile(runtime) + ".broken", true));
        Delete(Staged(runtime));
        return true;
    }

    /// <param name="Trial">In place now: ends with <see cref="Confirm"/> or <see cref="Undo"/>.</param>
    /// <param name="Outcome">Decided before the start: something was in the way, or an interrupted attempt was taken back.</param>
    /// <param name="Warning">The plan could not be used, nothing of it is in place.</param>
    /// <param name="Blocked">Untested server mods are in place and cannot be taken out: the server must not start.</param>
    /// <param name="Unread">With Blocked: the plan cannot be read, so nobody knows whether there are such mods.</param>
    public sealed record Begun(Plan? Trial = null, Outcome? Outcome = null, string? Warning = null, string? Blocked = null, bool Unread = false);

    /// <summary>Right before each start, server off. Never throws because of a file.</summary>
    public static Begun Begin(string runtime)
    {
        Plan? plan = null;
        try { Retry(() => plan = Read(runtime)); }
        catch (DamagedException ex) { return new(Warning: $"{PlanFile(runtime)}: {ex.Message}"); }
        catch (IOException ex) { return new(Blocked: ex.Message, Unread: true); }
        if (plan is null) return new();
        try
        {
            if (plan.State == Trial) return new(Outcome: Undo(runtime, plan, "interrupted"));
            return Apply(runtime, plan) is { } problem ? new(Outcome: problem) : new(Trial: plan with { State = Trial });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool placed;
            try { placed = Read(runtime) is { State: Trial }; }
            catch (IOException) { placed = true; }
            return placed ? new(Blocked: ex.Message) : new(Warning: ex.Message);
        }
    }

    /// <summary>
    /// Server off: moves the staged files into place. Null when that worked, otherwise what is in the way; then nothing
    /// of it is in place. Call <see cref="Confirm"/> or <see cref="Undo"/> afterwards.
    /// </summary>
    public static Outcome? Apply(string runtime, Plan plan)
    {
        foreach (var unit in plan.Units)
        {
            if (Exists(Target(runtime, unit))) return Drop("exists");
            if (!Exists(Source(runtime, unit))) return Drop("files");
        }
        // first the note, then the files: after a power cut the next start takes them out again
        plan = plan with { State = Trial };
        Write(PlanFile(runtime), plan);
        try
        {
            foreach (var unit in plan.Units) Move(Source(runtime, unit), Target(runtime, unit));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Undo(runtime, plan, "files"); }

        Outcome Drop(string problem)
        {
            var outcome = Finish(runtime, plan, problem);
            Delete(Staged(runtime));
            return outcome;
        }
    }

    /// <summary>The server runs with the new mods.</summary>
    public static Outcome Confirm(string runtime, Plan plan)
    {
        var outcome = Finish(runtime, plan, null);
        Delete(Staged(runtime));
        return outcome;
    }

    /// <summary>
    /// Server off: takes everything out again. Throws <see cref="IOException"/> when a server mod cannot be moved: the
    /// server must not start then, and the next call tries again.
    /// </summary>
    public static Outcome Undo(string runtime, Plan plan, string problem)
    {
        var left = new List<string>();
        ClearRemoved(runtime, plan.Id);
        foreach (var unit in plan.Units)
        {
            // still staged: it never got there, whatever lies at the target is not ours
            if (Exists(Source(runtime, unit)) || !Exists(Target(runtime, unit))) continue;
            try
            {
                string to = Path.Combine(Removed(runtime), unit);
                // from an earlier attempt that could not be deleted
                for (int n = 2; Exists(to); n++) to = Path.Combine(Removed(runtime) + n, unit);
                Move(Target(runtime, unit), to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a client plugin a running game holds does not stop the server
                if (unit.StartsWith("SPT_Runtime/", StringComparison.Ordinal)) throw new IOException($"{unit}: {ex.Message}", ex);
                left.Add(unit);
            }
        }
        var outcome = Finish(runtime, plan, problem, left);
        Delete(Staged(runtime));
        return outcome;
    }

    private static Outcome Finish(string runtime, Plan plan, string? problem, List<string>? left = null)
    {
        var outcome = new Outcome(plan.Id, DateTime.UtcNow, plan.Mods, plan.By, problem, left is { Count: > 0 } ? left : null);
        // the result is only a note for the owner; the plan has to go in any case
        try { Write(OutcomeFile(runtime), outcome); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Retry(() => File.Delete(PlanFile(runtime)));
        return outcome;
    }

    private static string Source(string runtime, string unit) => Path.Combine(Staged(runtime), unit);

    public static string Target(string runtime, string unit) => unit.StartsWith("SPT_Runtime/", StringComparison.Ordinal)
        ? Path.Combine(runtime, unit["SPT_Runtime/".Length..])
        : Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime))) ?? runtime, unit);

    /// <summary>One new entry directly below one of the allowed folders, and none of SPT AUTH itself.</summary>
    public static bool IsUnit(string? unit) => unit is not null
        && Roots.FirstOrDefault(r => unit.StartsWith(r + "/", StringComparison.Ordinal)) is { } root
        && IsName(unit[(root.Length + 1)..])
        && !(root == Roots[0] && unit[(root.Length + 1)..].ToLowerInvariant() is "authenticator" or "sptauth.server" or "authenticator.dll" or "sptauth.server.dll");

    /// <summary>A plain file name on Windows and on Linux.</summary>
    public static bool IsName(string name)
    {
        if (name.Length is 0 or > 200 || name[^1] is '.' or ' ' || name[0] == ' ') return false;
        // GetInvalidFileNameChars allows nearly everything on Linux, and invisible characters everywhere
        if (name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c) || char.IsControl(c)
            || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.PrivateUse)) return false;
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && (char.IsDigit(stem[3]) || stem[3] is '¹' or '²' or '³'));
    }

    /// <summary>Also a different spelling counts on Linux, and a broken link everywhere.</summary>
    public static bool Exists(string path)
    {
        if (Path.Exists(path)) return true;
        string? folder = Path.GetDirectoryName(path);
        if (folder is null || !Directory.Exists(folder)) return false;
        string name = Path.GetFileName(path);
        return Directory.EnumerateFileSystemEntries(folder).Any(e => string.Equals(Path.GetFileName(e), name, StringComparison.OrdinalIgnoreCase));
    }

    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Retry(() =>
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        });
    }

    /// <summary>A virus scanner looks into new files, and Windows lets go of those of an ended server a moment later.</summary>
    private static void Retry(Action action)
    {
        for (int n = 1; ; n++)
        {
            try { action(); return; }
            catch (Exception ex) when (n < 6 && ex is (IOException or UnauthorizedAccessException) and not DamagedException) { Thread.Sleep(300); }
            catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
        }
    }

    /// <summary>Deletes what earlier installations left in "removed", "removed2" and so on, but nothing of this one.</summary>
    private static void ClearRemoved(string runtime, string id)
    {
        try
        {
            if (File.Exists(RemovedBy(runtime)) && File.ReadAllText(RemovedBy(runtime)) == id) return;
            Delete(Removed(runtime));
            for (int n = 2; n < 100 && Directory.Exists(Removed(runtime) + n); n++) Delete(Removed(runtime) + n);
            File.WriteAllText(RemovedBy(runtime), id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Leftovers do no harm, so a locked file is no error here.</summary>
    public static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Write<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(true);
            }
            Retry(() => File.Move(temp, file, true));
        }
        catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
    }
}
