using SptAuth.Services;

namespace SptAuth.Linux;

/// <summary>
/// "sudo sptauth update". Root looks for a new version, checks the signature and stops the service. The server mods are
/// replaced by the service user (root never writes into a folder of the server), program and service by the installer of
/// the new package. When one of the two fails, both go back. Nothing is downloaded without the answer "yes".
/// </summary>
public static class Update
{
#if SPTAUTH_UPDATE_TEST
    // test builds only: a folder instead of the system, with stand-ins for systemctl, runuser and bash (SPTAUTH_TEST_PROGRAMS)
    private static readonly string Fake = Environment.GetEnvironmentVariable("SPTAUTH_TEST_SYSTEM") ?? "";
    private static readonly string Lib = Fake + "/lib", Unit = Fake + "/sptauth.service", Command = Fake + "/sptauth", Processes = Fake + "/proc", Marker = Fake + "/update.pid";
    private static readonly bool ModsOnly = Fake.Length == 0;
#else
    // fixed like in install-linux.sh; belongs to root, everybody may read it
    private const string Lib = "/usr/local/lib/sptauth", Unit = "/etc/systemd/system/sptauth.service", Command = "/usr/local/bin/sptauth", Processes = "/proc", Marker = "/run/sptauth-update.pid";
    private static readonly bool ModsOnly = OperatingSystem.IsWindows();
#endif
    private static string Stage => ModsOnly ? Path.Combine(Path.GetTempPath(), "sptauth-update-" + Environment.ProcessId) : Lib + "/update";

    private static string Previous => Path.Combine(Stage, "previous");
    /// <summary>The program and service from before an update that could not be taken back, until one succeeds.</summary>
    private static string Kept => Lib + "/previous";
    private static string Log => Lib + "/update.log";

    public const string Busy = "An update of SPT AUTH is running. Please try again when it is done.";

    /// <summary>False on Windows, where only the server mods are replaced (development).</summary>
    public static bool HasSystem => !ModsOnly;

    /// <summary>
    /// For the service, which may not touch the lock of root: another process replaces files right now. A service that
    /// starts then would take the new mods back while the program is still replaced. The process is checked too, so that
    /// an update that was killed blocks nothing; who takes the lock afterwards also removes its mark.
    /// </summary>
    public static bool Running()
    {
        if (ModsOnly) return false;
        System.Diagnostics.Process process;
        int id;
        try { process = System.Diagnostics.Process.GetProcessById(id = int.Parse(File.ReadAllText(Marker))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException) { return false; }
        using (process)
            // no name: /proc hides the processes of root (hidepid), but this one exists
            try { return id != Environment.ProcessId && process.ProcessName is "SPT.Auth.Linux" or ""; }
            catch (InvalidOperationException) { return true; }
    }

    private static (DateTime, long) _program;
    private static (DateTime, long) Program() => new FileInfo(Lib + "/SPT.Auth.Linux") is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : default;

    /// <summary>At the start of the command: which program is installed.</summary>
    public static void Remember() => _program = Program();

    /// <summary>
    /// One lock for everything that stops or starts the server or replaces its files, also taken by install-linux.sh. Each
    /// of them looks whether the server runs, stops it and starts it again; two at once would leave it stopped. Taken after
    /// the question, so that a forgotten window blocks nothing.
    /// </summary>
    public static FileStream? Lock()
    {
        if (ModsOnly) return null;
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        // others must not be able to hold the lock
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        FileStream single;
        try { single = new FileStream(Lib + "/update.lock", options); }
        catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new UserError($"Another command of SPT AUTH (for example update, restart, restore) or install-linux.sh is running. Please try again when it is done. What an update does: {Log}\n{ex.Message}");
        }
        if (Program() != _program)
        {
            single.Dispose();
            throw new UserError("SPT AUTH was replaced meanwhile. Please try again.");
        }
        File.Delete(Marker); // of an update that was killed
        return single;
    }

    public static SelfUpdate.Place Place(string runtime) => SelfUpdate.FindLinux(runtime, System.Version.Parse(Tool.Version));

    /// <summary>For the search: older server mods count as an older installation, so that the package of the own version repairs them.</summary>
    private static SelfUpdate.Place Oldest(string runtime)
    {
        var place = Place(runtime);
        return SelfUpdate.OtherMods(place).Select(m => m.Version).Append(place.Parts[0].Version).Min() is { } oldest && oldest < place.Parts[0].Version
            ? SelfUpdate.FindLinux(runtime, oldest) : place;
    }

    /// <summary>
    /// What can be installed now, and a newer version that needs a newer SPT first. With older server mods the own version
    /// counts as new, too. Between older mods and the program there may be versions, too: the program
    /// never goes back.
    /// </summary>
    private static async Task<(SelfUpdate.Offer? Ready, SelfUpdate.Offer? Later, List<string> Unsigned)> Search(string runtime, CancellationToken cancel = default)
    {
        var place = Place(runtime);
        var from = Oldest(runtime);
        var releases = await SelfUpdate.ReleasesAsync(cancel);
        var (offers, unsigned) = await SelfUpdate.CheckAsync(from, releases.Where(r => r.Release.Version >= place.Parts[0].Version).ToList(), cancel);
        return (offers.FirstOrDefault(o => !o.NeedsNewerSpt(place)), offers.FirstOrDefault(o => o.NeedsNewerSpt(place)), unsigned);
    }

    /// <summary>Null when the server mods belong to the program.</summary>
    public static string? OtherMods(string runtime)
    {
        try
        {
            var place = Place(runtime);
            var others = SelfUpdate.OtherMods(place);
            // the update never takes the program or a mod back: it repairs older mods only
            var repair = others.Any(m => m.Version < place.Parts[0].Version) ? "\"sudo sptauth update\" can repair that, or unpack" : "Unpack";
            return others.Count == 0 ? null
                : $"WARNING: the server mods do not belong to SPT AUTH {Tool.Version}: {string.Join(", ", others.Select(m => $"{m.Mod} {m.Version}"))}. {repair} the package of SPT AUTH and run install-linux.sh.";
        }
        catch (UpdateException) { return null; } // no complete SPT, the server says so itself
    }

    /// <summary>For the log of the service: what to say about new versions, and the version that can be installed now. Loads no package.</summary>
    public static async Task<(string? Version, List<string> Lines)> Look(string runtime, CancellationToken cancel)
    {
        var place = Place(runtime);
        var (ready, later, unsigned) = await Search(runtime, cancel);
        var lines = unsigned.Select(Unsigned).ToList();
        if (later != null) lines.Add(NeedsSpt(later, place));
        if (ready is not { } offer) return (null, lines);
        lines.Add($"SPT AUTH {offer.Release.Version} is available. Install it with: sudo sptauth update");
        return (offer.Release.Version.ToString(), lines);
    }

    private static string Unsigned(string tag) => $"WARNING: the release {tag} has no valid signature. Do not install it, not by hand either.";
    private static string NeedsSpt(SelfUpdate.Offer offer, SelfUpdate.Place place) =>
        $"SPT AUTH {offer.Release.Version} is available, but it needs SPT {offer.Signed.MinSpt} or newer. This server is {place.Spt}, update SPT first.";

    public static async Task<int> Run(Config config, bool checkOnly)
    {
        try { return await Start(config, checkOnly); }
        catch (UpdateException ex) { throw new UserError(Explain(ex)); }
    }

    /// <summary>What Program.cs would show; needed earlier where the output still goes to the log.</summary>
    private static string Message(Exception ex) => ex switch
    {
        UpdateException update => Explain(update),
        UserError or IOException or UnauthorizedAccessException or InvalidDataException => ex.Message,
        _ => $"Unexpected error {ex.GetType().Name}: {ex.Message}",
    };

    private static async Task<int> Start(Config config, bool checkOnly)
    {
        var place = Place(config.Runtime);
        Console.WriteLine($"Installed: SPT AUTH {Tool.Version}. Looking for a new version on GitHub ...");
        if (OtherMods(config.Runtime) is { } others) Console.Error.WriteLine(others);
        var (ready, later, unsigned) = await Search(config.Runtime);
        foreach (var tag in unsigned) Console.Error.WriteLine(Unsigned(tag));
        if (later != null) Console.WriteLine(NeedsSpt(later, place));
        if (ready is not { } offer)
        {
            if (later != null) return checkOnly ? 0 : 1;
            Console.WriteLine("No newer version.");
            return 0;
        }
        Console.WriteLine($"New: SPT AUTH {offer.Release.Version}, {offer.Signed.Size / 1048576.0:0.0} MB, signature valid\n{offer.Release.Url}\n");
        Console.WriteLine("Text of the release on GitHub (not signed):");
        Console.WriteLine(SelfUpdate.Notes(offer.Release.Notes, false) + "\n");
        if (checkOnly) { Console.WriteLine("Install it with: sudo sptauth update"); return 0; }
        if (!ModsOnly && OtherServer() is { } other)
        {
            Console.Error.WriteLine($"Another SPT server is running (process {other}). Please stop it first, nothing was changed.");
            return 1;
        }
        Console.WriteLine("The server is saved and stopped, updated and started again. Players lose the connection. Accounts, profiles and settings stay.");
        if (!Tool.Yes()) return 1;
        using var single = Lock();

        var archive = await SelfUpdate.DownloadAsync(offer, null);
        var files = SelfUpdate.SystemFiles(archive);
        Console.WriteLine("Downloaded, signature and content are fine.");
        // the running program is replaced below
        SelfUpdate.LoadLibraries();
        if (!ModsOnly) Console.WriteLine($"From here on the update also finishes without this connection. Its output is kept in {Log}");
        using var unbroken = new Unbroken(ModsOnly ? null : OpenLog());
        Console.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} SPT AUTH {Tool.Version} -> {offer.Release.Version}");
        bool keep = false;
        try
        {
            var zip = Unpack(offer.Signed, archive, files);
            return ModsOnly ? Offline(config, [zip]) : Install(config, place, offer, zip, out keep);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(Message(ex));
            return 1;
        }
        finally { Clean(keep); }
    }

    private static StreamWriter? OpenLog()
    {
        try { return new StreamWriter(Log, false) { AutoFlush = true }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("No log: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The installer refuses to work next to any other SPT server. Found here, the players do not lose the connection for
    /// nothing. The server of the service itself does not count.
    /// </summary>
    private static string? OtherServer()
    {
        string found;
        try { found = Tool.Output("pgrep", ["-f", @"SPT\.Server\.Linux"]); }
        catch (UserError) { return null; } // not installed, the installer cannot look either
        foreach (var id in found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            try
            {
                if (!File.ReadAllText($"{Processes}/{id}/cgroup").Contains("/sptauth.service", StringComparison.Ordinal)) return id;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // has ended
        return null;
    }

    /// <summary>Everything into a new folder of root; the service user only reads the archive from there.</summary>
    private static string Unpack(SelfUpdate.Signed signed, byte[] archive, List<(string Name, byte[] Data)> files)
    {
        Clean();
        Folder(Stage);
        Folder(Path.Combine(Stage, "package"));
        Folder(Path.Combine(Stage, "package", "sptauth-linux"));
        foreach (var (name, data) in files) Write(Path.Combine(Stage, "package", name), data);
        var zip = Path.Combine(Stage, signed.File);
        Write(zip, archive);
        Write(zip + ".update", signed.Note);
        return zip;

        static void Folder(string path)
        {
            Directory.CreateDirectory(path);
            Mode(path, true);
        }
        static void Write(string path, byte[] data)
        {
            File.WriteAllBytes(path, data);
            Mode(path, false);
        }
    }

    private static void Mode(string path, bool execute)
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode read = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(path, execute ? read | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute : read);
    }

    /// <summary>keepPrevious: everything except the saved program and service, they may be the only copy.</summary>
    private static void Clean(bool keepPrevious = false)
    {
        try
        {
            if (!Directory.Exists(Stage)) return;
            if (!keepPrevious) { Directory.Delete(Stage, true); return; }
            foreach (var folder in Directory.GetDirectories(Stage)) if (folder != Previous) Directory.Delete(folder, true);
            foreach (var file in Directory.GetFiles(Stage)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("Not removed: " + ex.Message); }
    }

    private static int Install(Config config, SelfUpdate.Place place, SelfUpdate.Offer offer, string zip, out bool keep)
    {
        keep = false;
        // the previous program and service, for the way back
        Directory.CreateDirectory(Previous);
        Mode(Previous, true);
        string[] system = [Lib + "/SPT.Auth.Linux", Unit, Command];
        foreach (var file in system) File.Copy(file, Path.Combine(Previous, Path.GetFileName(file)));

        // Looked at twice: from the mark on a service that systemd starts ends at once and would look as if nobody wanted it,
        // up to the mark somebody can still start it.
        bool active = Tool.Wanted();
        // the installer stops when this program was killed: nobody would take care of the rest any more
        Environment.SetEnvironmentVariable("SPTAUTH_UPDATE_PID", Environment.ProcessId.ToString());
        try
        {
            File.WriteAllText(Marker, Environment.ProcessId.ToString());
            Mode(Marker, false); // the service reads it as its own user
            active |= Tool.Wanted();
            return Replace(config, place, offer, zip, system, active, out keep);
        }
        finally { File.Delete(Marker); }
    }

    private static int Replace(Config config, SelfUpdate.Place place, SelfUpdate.Offer offer, string zip, string[] system, bool active, out bool keep)
    {
        keep = false;
        if (active && Tool.Service("stop") is not (0 or Service.NotSaved))
        {
            // it may still be on its way down; systemd then starts it afterwards
            Console.Error.WriteLine("The server could not be stopped, nothing was changed.");
            File.Delete(Marker);
            Tool.Service("start");
            return 1;
        }
        bool back = true, updated = false;
        try
        {
            Console.WriteLine("Replacing the server mods ...");
            if (AsServer(zip) != 0) back = AsServer("recover") == 0;
            else
            {
                Console.WriteLine("Replacing program and service ...");
                updated = Tool.Execute("bash", [Path.Combine(Stage, "package", "install-linux.sh"), "--into", place.Root]) == 0;
                if (!updated) back = TakeBack();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UserError)
        {
            Console.WriteLine(ex.Message);
            back = false;
        }
        if (updated) Forget();
        else if (!back) keep = !Keep();
        Console.WriteLine(updated ? $"SPT AUTH {offer.Release.Version} is installed."
            : back ? $"The update failed, nothing changed: SPT AUTH {Tool.Version} is back."
            : $"The update failed and could not be taken back completely. The previous server mods are in {place.Work}/backup, the previous program and service in {(keep ? Previous : Kept)}. Unpack the package by hand and run install-linux.sh.");
        File.Delete(Marker);
        if (!active) Console.WriteLine("The server was not running before and stays stopped. Start it with: sudo sptauth start");
        // half an update can mean a server without password protection
        if (active && (updated || back)) return Tool.Service("start") is not 0 and var code ? code : updated ? 0 : 1;
        if (active) Console.WriteLine("The server stays stopped.");
        return updated ? 0 : 1;

        // the saved copy: the installed program may be half written after a failed installer
        int AsServer(string what) => Tool.Execute("runuser", ["-u", config.User, "--", Path.Combine(Previous, "SPT.Auth.Linux"), "offline-update", what]);

        // one file that resists keeps neither the others nor the mods from going back
        bool TakeBack()
        {
            Clean(true); // a full disk may be the reason
            bool all = true;
            foreach (var file in system)
                try { PutBack(Path.Combine(Previous, Path.GetFileName(file)), file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"Not put back: {file}: {ex.Message}");
                    all = false;
                }
            Tool.Execute("systemctl", ["daemon-reload"]);
            return AsServer("undo") == 0 && all;
        }
    }

    /// <summary>
    /// Out of the way of the next update, which starts with an empty folder. What an earlier failed update kept is older
    /// and complete, so it stays. False when the copy is still in its old place.
    /// </summary>
    private static bool Keep()
    {
        try
        {
            if (!Directory.Exists(Kept)) Directory.Move(Previous, Kept);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Forget()
    {
        try { if (Directory.Exists(Kept)) Directory.Delete(Kept, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("Not removed: " + ex.Message); }
    }

    /// <summary>By renaming: a running program can be replaced but not written to.</summary>
    private static void PutBack(string copy, string target)
    {
        var fresh = target + ".sptauth-new";
        try
        {
            File.Copy(copy, fresh, true);
            File.Move(fresh, target, true);
        }
        catch
        {
            try { File.Delete(fresh); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>"offline-update", as the service user while the service is stopped: replaces the server mods or puts them back.</summary>
    public static int Offline(Config config, string[] args)
    {
        if (args.Length != 1) throw new UserError("Please use: sudo sptauth update");
        using var single = Tool.ServiceLock(config, wait: true);
        try
        {
            var place = Place(config.Runtime);
            switch (args[0])
            {
                case "recover": SelfUpdate.Recover(place); return 0;
                case "undo": SelfUpdate.Revert(place); return 0;
                // from the installer, after a package was unpacked by hand
                case "unpacked":
                    if (SelfUpdate.Unpacked(place)) return 0;
                    throw new UserError($"An update was cut off and the server mods are not those of SPT AUTH {Tool.Version}. Unpack the whole package over the SPT folder, then run install-linux.sh again.");
            }
            SelfUpdate.Recover(place);
            // checked again: this command alone must not install anything else either
            var name = Path.GetFileName(args[0]);
            var signed = SelfUpdate.Verify(File.ReadAllBytes(args[0] + ".update"), name);
            var archive = File.ReadAllBytes(args[0]);
            var version = System.Text.RegularExpressions.Regex.Match(name, @"^SPT\.Auth\.Linux-(\d+\.\d+\.\d+)(-SPT4\.1)?\.zip\z");
            if (!signed.Fits(archive) || !version.Success || version.Groups[2].Success != (place.Line == "4.1")) throw new UpdateException(UpdateProblem.Signature, name);
            var offer = new SelfUpdate.Offer(place.Parts[0], new("", System.Version.Parse(version.Groups[1].Value), "", new Dictionary<string, long>()), signed);
            if (offer.NeedsNewerSpt(place)) throw new UserError(NeedsSpt(offer, place));
            SelfUpdate.Install(place, [(offer, archive)]);
            return 0;
        }
        catch (UpdateException ex) { throw new UserError(Explain(ex)); }
    }

    /// <summary>Start of the service: an update that was cut off goes back. Without that a mod may be missing, even the one that asks for passwords.</summary>
    public static bool Recover(string runtime)
    {
        try { return SelfUpdate.Recover(Place(runtime)); }
        catch (UpdateException ex) when (ex.Problem == UpdateProblem.Place) { return false; } // the start of the server says what is wrong
        catch (UpdateException ex) { throw new UserError(Explain(ex)); }
    }

    private static string Explain(UpdateException ex) => ex.Problem switch
    {
        UpdateProblem.Place => $"No SPT 4.1 or 5.0 server found: {ex.Detail}",
        UpdateProblem.Network => $"GitHub cannot be reached: {ex.Detail}",
        UpdateProblem.Signature => $"The signature is missing or wrong, nothing was installed: {ex.Detail}",
        UpdateProblem.Package => $"The package contains something an update must not touch, nothing was installed: {ex.Detail}",
        UpdateProblem.Running => $"Still running, please stop it first: {ex.Detail}",
        UpdateProblem.Locked => "Another update is running.",
        UpdateProblem.Changed => "The installed version has changed meanwhile, please try again.",
        UpdateProblem.Write => $"The server mods could not be replaced, the previous ones are back: {ex.Detail}",
        _ => $"An update was cut off and the previous server mods could not be put back: {ex.Detail}",
    };
}
