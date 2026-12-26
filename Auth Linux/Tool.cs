using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SptAuth.Host;
using SptAuth.Services;

namespace SptAuth.Linux;

/// <summary>The command "sptauth".</summary>
public static class Tool
{
    public const string ErrorMark = "@error ";
    public const BackupParts BackupContent = BackupParts.Profiles | BackupParts.Mods | BackupParts.Settings;
#if SPT41
    private const string Line = "4.1";
#else
    private const string Line = "5.0";
#endif
    private const string Unit = "sptauth";

    public static string Version => Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);

    private static readonly (string Command, string Help)[] Commands =
    [
        ("start | stop | restart", "Start, save and stop, or restart the server"),
        ("status", "State, memory, protection, next restart, players"),
        ("console", "Live output, type commands (Ctrl+C leaves, the server keeps running)"),
        ("logs", "Follow the log, older starts included"),
        ("backup", "Back up profiles, server mods and settings now"),
        ("backups", "List the backups"),
        ("restore <file> [parts]", "Put a backup back; parts: profiles,mods,settings"),
        ("import <file>", "Take over profiles and accounts from a backup of SPT AUTH Host (Windows)"),
        ("schedule restart <HH:mm|off>", "Daily restart, players are warned before"),
        ("schedule backup <HH:mm|off>", "Daily backup, the newest 7 are kept"),
        ("network", "Show address and port"),
        ("network open|local [port]", "Allow other computers, or only this one"),
        ("protect on|off", "Password sign-in for players"),
        ("diagnose", "Which mods loaded, which did not and why"),
        ("update [check]", "Install a new version of SPT AUTH, or only look for one"),
        ("version", "Version of this tool"),
    ];

    public static async Task<int> Run(string[] args)
    {
        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        var rest = args.Skip(1).ToArray();
        switch (command)
        {
            case "version" or "--version": Console.WriteLine($"SPT AUTH for Linux {Version} (SPT {Line})"); return 0;
            case "check": return Check(rest.Length > 0 ? rest[0] : throw Usage("check <SPT_Runtime>"));
            case "run":
                OwnFiles.Mask();
                return await new Service().Run();
            case "help" or "--help" or "-h": return await Help();
        }

        Update.Remember();
        var config = Config.Load();
        bool root = IsRoot;
        if (!OperatingSystem.IsWindows() && !root && Environment.UserName != config.User)
            throw new UserError($"Please run it as root: sudo sptauth {string.Join(' ', args)}");
        switch (command)
        {
            case "start" or "stop" or "restart":
                if (!root) throw new UserError($"Please run it as root: sudo sptauth {command}");
                using (Update.Lock())
                {
                    if (command != "restart") return Service(command);
                    using var unbroken = new Unbroken();
                    return Service(command);
                }
            case "status": return await Status(config);
            // not "-o cat": that prints entries raw, and a mod can write to the journal past the filter of this program
            case "logs": return Execute("journalctl", ["-u", Unit, "-n", "100", "-f", "--no-hostname"]);
            case "console" or "attach": return await Attach(config);
            case "schedule": return Schedule(config, rest);
            case "restore": return Restore(config, rest);
            case "import": return Import(config, rest);
            case "update":
                if (rest is not ([] or ["check"])) throw Usage("update [check]");
                if (!root && !OperatingSystem.IsWindows()) throw new UserError("Please run it as root: sudo sptauth update");
                return await Update.Run(config, rest.Length > 0);
            case "backup":
                // an answer without a word: the service ended before it could say whether there is a backup
                if (await Ask(config, "backup") is { } answer) return answer.Count > 0 ? Show(answer) : throw new UserError(Stopping);
                break; // service stopped: done below without it
            case "backups" or "network" or "protect" or "diagnose" or "offline-restore" or "offline-update": break;
            default:
                return Show(await Ask(config, "command " + string.Join(' ', args)) ?? throw NotRunning());
        }

        // a backup without the service must not read files that are just being replaced
        if (command == "backup" && !root && Update.Running()) throw new UserError(Update.Busy);
        using var single = command == "backup" && root ? Update.Lock() : null;
        // from here on files of the server are touched: never as root, its folders belong to the service user
        if (root && !OperatingSystem.IsWindows()) return Execute("runuser", ["-u", config.User, "--", Environment.ProcessPath!, .. args]);
        OwnFiles.Mask();
        switch (command)
        {
            case "backup":
                using (ServiceLock(config, "The server is just starting, or its files are being replaced. Please try again."))
                    Console.WriteLine(Describe(Backup.Create(config.Runtime, config.BackupFolder, BackupContent, Backup.Manual, Version, null, default)));
                return 0;
            case "backups": return ListBackups(config);
            case "network": return NetworkCommand(config, rest);
            case "protect": return Protect(config, rest);
            case "diagnose": return Diagnose(config);
            case "offline-update": return Update.Offline(config, rest);
            default: return OfflineRestore(config, rest);
        }
    }

    // ---------- helpers ----------

#if SPTAUTH_UPDATE_TEST
    private static bool IsRoot => true;
#else
    private static bool IsRoot => Environment.IsPrivilegedProcess;
#endif
    private static UserError Usage(string text) => new("Usage: sptauth " + text);
    private const string Stopping = "The service has just ended or is stopping. Please try again.";
    private static UserError NotRunning() => new("The service is not running. Start it with: sudo sptauth start");

    /// <summary>
    /// For an update: Ctrl+C and a closed terminal reach every program of the session. "systemctl stop" would end while
    /// systemd goes on stopping the service, so the programs get a session of their own.
    /// They also write through this program: a terminal that is gone would end the installer at its next line.
    /// </summary>
    public static bool Detached { get; set; }

    private static ProcessStartInfo Command(string file, string[] args) =>
        Detached ? new(FullPath("setsid"), ["--wait", FullPath(file), .. args]) { UseShellExecute = false } : new(FullPath(file), args) { UseShellExecute = false };

#if SPTAUTH_UPDATE_TEST
    private static readonly string[] SystemFolders = [Environment.GetEnvironmentVariable("SPTAUTH_TEST_PROGRAMS") ?? ""];
    private const string Suffix = ".exe";
#else
    private static readonly string[] SystemFolders = ["/usr/sbin", "/usr/bin", "/sbin", "/bin"];
    private const string Suffix = "";
#endif

    /// <summary>Programs of the system only from its own folders: .NET does not look for a bare name the way a shell does.</summary>
    private static string FullPath(string file) =>
        Path.IsPathRooted(file) ? file
            : SystemFolders.Select(folder => Path.Combine(folder, file + Suffix)).FirstOrDefault(File.Exists) ?? throw new UserError($"{file} was not found on this system.");

    public static int Execute(string file, string[] args)
    {
        // Ctrl+C ends the child (journalctl), this process waits for it
        ConsoleCancelEventHandler keep = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += keep;
        try
        {
            var start = Command(file, args);
            start.RedirectStandardOutput = start.RedirectStandardError = Detached;
            using var process = Process.Start(start)!;
            Task[] output = Detached ? [Pass(process.StandardOutput, Console.Out), Pass(process.StandardError, Console.Error)] : [];
            process.WaitForExit();
            Task.WaitAll(output, TimeSpan.FromSeconds(5));
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new UserError($"{file}: {ex.Message}"); }
        finally { Console.CancelKeyPress -= keep; }

        // in pieces, not in lines: a question of the installer has no line end
        static async Task Pass(StreamReader from, TextWriter to)
        {
            var buffer = new char[4096];
            while (await from.ReadAsync(buffer) is > 0 and var count) to.Write(new string(buffer, 0, count));
        }
    }

    public static string Output(string file, string[] args)
    {
        try
        {
            var start = Command(file, args);
            start.RedirectStandardOutput = true;
            using var process = Process.Start(start)!;
            var text = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return text;
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new UserError($"{file}: {ex.Message}"); }
    }

    /// <summary>
    /// The server runs or systemd is about to start it again after a crash ("activating"): it has to be stopped before
    /// files are replaced, and started afterwards. While it ends it is not known yet which of both follows.
    /// </summary>
    public static bool Wanted()
    {
        for (int second = 0; ; second++)
        {
            var answer = Output("systemctl", ["show", "-p", "ActiveState", "-p", "Job", Unit]).Split('\n', StringSplitOptions.TrimEntries);
            var state = answer.FirstOrDefault(l => l.StartsWith("ActiveState=", StringComparison.Ordinal))?["ActiveState=".Length..];
            if (string.IsNullOrEmpty(state)) throw new UserError("systemctl does not say whether the server runs. Nothing was changed.");
            if (state == "deactivating" && second < 180) { Thread.Sleep(1000); continue; }
            // a job of a stopped service: it is about to start, for example after the network is there
            return state is "active" or "activating" or "reloading" or "deactivating" || answer.Any(l => l.StartsWith("Job=", StringComparison.Ordinal) && l is not ("Job=" or "Job=0"));
        }
    }

    /// <summary>Only with the lock (<see cref="Update.Lock"/>).</summary>
    public static int Service(string verb)
    {
        if (verb == "restart")
        {
            // in two steps, so that a stop without confirmed saving is not lost in the restart
            int stopped = Service("stop");
            if (stopped is not (0 or Linux.Service.NotSaved)) return stopped;
            return Service("start") is not 0 and var failed ? failed : stopped;
        }
        // "start" after giving up: forget the earlier failures
        if (verb != "stop") Execute("systemctl", ["reset-failed", Unit]);
        bool active = verb == "stop" && Wanted();
        int code = Execute("systemctl", [verb, Unit]);
        if (code == 0 && verb == "stop")
        {
            if (!active) { Console.WriteLine("The server was not running."); return 0; }
            // systemctl reports success as soon as the service has ended, whatever happened to the profiles
            if (Output("systemctl", ["show", "-p", "ExecMainStatus", "--value", Unit]) != "0")
            {
                Console.Error.WriteLine("The server is stopped, but it did NOT confirm that the profiles are saved. The newest progress can be missing, \"sptauth logs\" shows the reason.");
                return Linux.Service.NotSaved;
            }
        }
        if (code == 0) Console.WriteLine(verb == "stop" ? "Server saved and stopped." : "Server is starting, \"sptauth console\" shows the output.");
        return code;
    }

    private static async Task<NetworkStream?> Connect(Config config)
    {
        if (!File.Exists(config.Socket)) return null;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(config.Socket));
            return new NetworkStream(socket, true);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
    }

    /// <summary>Asks the running service; null when there is none.</summary>
    private static async Task<List<string>?> Ask(Config config, string request)
    {
        await using var stream = await Connect(config);
        if (stream is null) return null;
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request.ReplaceLineEndings(" ") + "\n"));
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        var lines = new List<string>();
        try { while (await reader.ReadLineAsync() is { } line) lines.Add(line); }
        catch (IOException) { throw new UserError(Stopping); }
        return lines;
    }

    private static int Show(List<string> lines)
    {
        foreach (var line in lines)
            if (line.StartsWith(ErrorMark, StringComparison.Ordinal)) Console.Error.WriteLine(line[ErrorMark.Length..]);
            else Console.WriteLine(line.StartsWith(Server.SecretMark, StringComparison.Ordinal) ? line[Server.SecretMark.Length..] : line);
        return lines.Any(l => l.StartsWith(ErrorMark, StringComparison.Ordinal)) ? 1 : 0;
    }

    // ---------- commands ----------

    private static async Task<int> Help()
    {
        Console.WriteLine($"SPT AUTH for Linux {Version} (SPT {Line})\n");
        foreach (var (name, help) in Commands) Console.WriteLine($"  sptauth {name,-30} {help}");
        Console.WriteLine("\nEverything else goes to the server console, for example: sptauth players");
        try
        {
            if (await Ask(Config.Load(), "command help") is { } lines && !lines.Any(l => l.StartsWith(ErrorMark, StringComparison.Ordinal)))
                Show(lines);
        }
        catch (Exception ex) when (ex is UserError or IOException or SocketException or UnauthorizedAccessException) { }
        return 0;
    }

    /// <summary>Used by the installer before anything is changed.</summary>
    private static int Check(string runtime)
    {
        var version = Backup.SptVersion(runtime);
        if (version.StartsWith(Line + ".", StringComparison.Ordinal)) { Console.WriteLine($"SPT {version}"); return 0; }
        throw new UserError(version.Length == 0 ? $"No SPT server found in {runtime}" : $"This package is for SPT {Line}, the server is {version}.");
    }

    private static async Task<int> Status(Config config)
    {
        if (await Ask(config, "info") is not { Count: > 0 } info)
        {
            bool stopping = Update.HasSystem && Output("systemctl", ["show", "-p", "ActiveState", Unit]) == "ActiveState=deactivating";
            Console.WriteLine($"Service:    {(stopping ? "stopping, the server is still saving" : "stopped")}{(Update.Running() ? ", an update is running" : "")}");
            return 3;
        }
        Show(info);
        var (ip, port, admin) = Network.Read(config.Runtime);
        Console.WriteLine($"Address:    {ip}:{port}{(ip == "0.0.0.0" ? " (open for other computers)" : "")}");
        if (ip != "127.0.0.1" && admin) Console.WriteLine("WARNING:    the web console accepts the well-known default account from other computers. Fix: sptauth network open");
        if (Network.ConsoleOpen(config.Runtime)) Console.WriteLine("WARNING:    " + ConsoleOpenWarning);
        if (config.BackupTime.Length > 0) Console.WriteLine($"Backup:     daily at {config.BackupTime}, {config.BackupFolder}");
        if (info[0].Contains(" running,", StringComparison.Ordinal) && await Ask(config, "command status") is { } server) Show(server);
        return 0;
    }

    private static async Task<int> Attach(Config config)
    {
        await using var stream = await Connect(config) ?? throw NotRunning();
        Console.WriteLine("Connected. Type \"help\" for commands, Ctrl+C leaves (the server keeps running).");
        var output = Task.Run(async () =>
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false), leaveOpen: true);
            try { while (await reader.ReadLineAsync() is { } line) Show([line]); }
            catch (IOException) { }
        });
        var input = Task.Run(async () =>
        {
            var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync("attach");
            try { while (await Console.In.ReadLineAsync() is { } line) if (line.Trim().Length > 0) await writer.WriteLineAsync(line); }
            catch (IOException) { }
        });
        if (await Task.WhenAny(output, input) == output) Console.WriteLine("The service has ended.");
        else await Task.WhenAny(output, Task.Delay(500)); // piped input: show the last replies
        return 0;
    }

    private static int Schedule(Config config, string[] args)
    {
        if (!IsRoot && !OperatingSystem.IsWindows()) throw new UserError("Please run it as root.");
        const string usage = "schedule restart|backup <HH:mm|off>";
        if (args.Length != 2) throw Usage(usage);
        var time = args[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? "" : args[1];
        if (time.Length > 0 && !Config.TryTime(time, out _)) throw Usage(usage);
        switch (args[0].ToLowerInvariant())
        {
            case "restart": config.RestartTime = time; break;
            case "backup": config.BackupTime = time; break;
            default: throw Usage(usage);
        }
        config.Save();
        Console.WriteLine($"Daily {args[0].ToLowerInvariant()}: {(time.Length > 0 ? time : "off")} (time zone of this computer: {TimeZoneInfo.Local.Id}). More settings: {Config.Path}");
        return 0;
    }

    private const string ConsoleOpenWarning = "the web console is open to everybody who reaches this server: sign-in is switched off in http.json (webAuthenticationConfig.enabled).";

    private static int NetworkCommand(Config config, string[] args)
    {
        var (ip, port, _) = Network.Read(config.Runtime);
        if (args.Length == 0)
        {
            Console.WriteLine($"{ip}:{port}{(ip == "0.0.0.0" ? " (open for other computers)" : ip == "127.0.0.1" ? " (only this computer)" : "")}");
            return 0;
        }
        bool open = args[0].Equals("open", StringComparison.OrdinalIgnoreCase);
        if ((!open && !args[0].Equals("local", StringComparison.OrdinalIgnoreCase)) || args.Length > 2
            || (args.Length == 2 && (!int.TryParse(args[1], out port) || port is < 1024 or > 65535))) throw Usage("network open|local [port 1024-65535]");
        if (Network.FikaPending(config.Runtime)) throw new UserError("Fika has not created its settings yet. Start the server once, then try again.");
        if (open && !(Protection.Installed(config.Runtime) && Protection.Read(config.Runtime).Enabled))
            Console.WriteLine("WARNING: without the password protection everybody who reaches this address can use every profile (sptauth protect on).");
        if (open && Network.ConsoleOpen(config.Runtime)) Console.WriteLine("WARNING: " + ConsoleOpenWarning);
        Network.Write(config.Runtime, open, port);
        Console.WriteLine(open
            ? $"Open on port {port} after the next restart (sudo sptauth restart). Allow TCP {port} in the firewall, e.g.: sudo ufw allow {port}/tcp\n"
              + "The default account of the web console now only works on this computer."
            : $"Only reachable from this computer on port {port} after the next restart (sudo sptauth restart).");
        return 0;
    }

    private static int Protect(Config config, string[] args)
    {
        if (args is not ["on" or "off"]) throw Usage("protect on|off");
        if (!Protection.Installed(config.Runtime)) throw new UserError("The server mod Authenticator is not installed.");
        if (Protection.Write(config.Runtime, args[0] == "on") is { } error) throw new UserError(error);
        Console.WriteLine($"Password protection is {args[0]} after the next restart (sudo sptauth restart).");
        return 0;
    }

    private static int Diagnose(Config config)
    {
        var report = Diagnosis.Server(config.Runtime, "Server", config.ServerLog);
        Console.WriteLine($"Last start: {(report.LogTime is { } time ? time.ToString("yyyy-MM-dd HH:mm") : "none")}");
        if (report.Notice != null) Console.WriteLine(report.Notice);
        foreach (var mod in report.Mods.OrderByDescending(m => m.State))
            Console.WriteLine($"  {(mod.State switch { Health.Ok => "ok", Health.Unknown => "?", Health.Warning => "WARNING", _ => "FAILED" }),-8} {Plain.Line(mod.Name)} {Plain.Line(mod.Version)}{(mod.Reason.Length > 0 && mod.State != Health.Ok ? "\n           " + Plain.Line(mod.Reason) : "")}");
        return report.Problems > 0 ? 1 : 0;
    }

    // ---------- backups ----------

    public static string Describe(BackupInfo info) =>
        Text.F("bakDone", info.File, Backup.FormatSize(info.Size), info.Manifest.Files.Count)
        + (info.Manifest.Skipped.Count > 0 ? " " + Text.F("bakSkipped", info.Manifest.Skipped.Count) + ": " + Plain.Line(string.Join("; ", info.Manifest.Skipped)) : "");

    private static int ListBackups(Config config)
    {
        var list = Backup.List(config.BackupFolder);
        if (list.Count == 0) Console.WriteLine($"No backups in {config.BackupFolder}");
        foreach (var b in list)
            Console.WriteLine($"  {b.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {Plain.Line(b.Manifest.Kind),-14}  SPT {Plain.Line(b.Manifest.SptVersion)}  {Backup.FormatSize(b.Size),8}  {Plain.Line(Path.GetFileName(b.File))}");
        return 0;
    }

    /// <summary>A bare name is one from the list of backups; a file of the current folder only when there is none.</summary>
    private static string BackupPath(Config config, string name)
    {
        var listed = Path.Combine(config.BackupFolder, name);
        return Path.GetFileName(name) == name && File.Exists(listed) || !File.Exists(name) ? listed : Path.GetFullPath(name);
    }

    private static BackupParts Parts(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).Aggregate(BackupParts.None, (all, p) => all | p.Trim().ToLowerInvariant() switch
    {
        "profiles" => BackupParts.Profiles,
        "mods" => BackupParts.Mods,
        "settings" => BackupParts.Settings,
        "accounts" => BackupParts.Accounts,
        _ => throw Usage("restore <file> [profiles,mods,settings]"),
    });

    /// <summary>As root: question, stop, restore as the service user, start again.</summary>
    private static int Restore(Config config, string[] args)
    {
        if (args.Length is < 1 or > 2) throw Usage("restore <file> [profiles,mods,settings]");
        if (!IsRoot && !OperatingSystem.IsWindows()) throw new UserError("Please run it as root.");
        var file = BackupPath(config, args[0]);
        var backup = Backup.Read(file) ?? throw new UserError($"{file} is not a complete SPT AUTH backup.");
        var current = Backup.SptVersion(config.Runtime);
        // server mods and settings of another version can keep the server from starting
        var parts = args.Length == 2 ? args[1] : backup.Manifest.SptVersion == current ? "profiles,mods,settings" : "profiles";
        Parts(parts);
        if (backup.Manifest.SptVersion != current) Console.WriteLine(Text.F("bakOtherSpt", Plain.Line(backup.Manifest.SptVersion), Plain.Line(current)));
        Console.WriteLine($"File: {file}");
        Console.WriteLine($"Restore {parts} from {backup.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}? They are replaced completely; the current state is backed up first. The server stops for this.");
        if (parts.Contains("mods", StringComparison.Ordinal)) Console.WriteLine("Accounts and passwords return to that day, and so do blocks, invitations, codes and service tokens you have revoked since.");
        return Confirmed(config, file, parts);
    }

    private const string AccountData = "SPT_Runtime/user/mods/Authenticator/data/", ModFolder = "SPT_Runtime/user/mods/", ProfileFolder = "SPT_Runtime/user/profiles/";

    /// <summary>Moves a server from Windows to this computer: players and their passwords, but no mods and no settings.</summary>
    private static int Import(Config config, string[] args)
    {
        if (args.Length != 1) throw Usage("import <file>");
        if (!IsRoot && !OperatingSystem.IsWindows()) throw new UserError("Please run it as root.");
        var file = BackupPath(config, args[0]);
        var backup = Backup.Read(file) ?? throw new UserError($"{file} is not a complete SPT AUTH backup.");
        var paths = backup.Manifest.Files.Select(f => f.Path).ToList();
        int profiles = paths.Count(p => p.StartsWith(ProfileFolder, StringComparison.Ordinal) && p.EndsWith(".json", StringComparison.Ordinal) && !p[ProfileFolder.Length..].Contains('/'));
        if (profiles == 0) throw new UserError("The backup contains no profiles.");
        string from = Plain.Line(backup.Manifest.SptVersion), to = Plain.Line(Backup.SptVersion(config.Runtime));
        bool known = System.Version.TryParse(from, out var old) & System.Version.TryParse(to, out var now);
        if (known && old > now) throw new UserError($"The backup is from SPT {from}, this server is {to}. Profiles cannot go back to an older version.");
        bool accounts = Protection.Installed(config.Runtime) && paths.Contains(AccountData + "authenticator.db");

        Console.WriteLine($"File: {file}");
        Console.WriteLine($"Backup of {backup.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}, SPT {from}: {profiles} profile(s), {(accounts ? "accounts, passwords and profile history" : "no accounts")}");
        if (from != to) Console.WriteLine($"Note: this server is SPT {to}. Check SPT's release notes whether it accepts profiles of {from}.");
        if (!accounts) Console.WriteLine("Note: players need a new setup code when the password protection is on (sptauth setupcode <name>).");
        var here = Path.Combine(config.Runtime, "user", "mods");
        var missing = paths.Where(p => p.StartsWith(ModFolder, StringComparison.Ordinal) && p[ModFolder.Length..].Contains('/')).Select(p => p[ModFolder.Length..].Split('/')[0])
            .Distinct().Where(m => !Directory.Exists(Path.Combine(here, m))).Order().ToList();
        if (missing.Count > 0) Console.WriteLine($"Note: these server mods are in the backup but not on this server: {Plain.Line(string.Join(", ", missing))}. If profiles contain items of them, install them first.");
        Console.WriteLine("All profiles and accounts on this server are replaced; the current state is backed up first. Mods and settings stay. The server stops for this.");
        if (accounts) Console.WriteLine("Blocks, invitations, codes and service tokens revoked since then are valid again.");
        return Confirmed(config, file, accounts ? "profiles,accounts" : "profiles");
    }

    public static bool Yes()
    {
        Console.Write("Type \"yes\" to continue: ");
        if (Console.ReadLine()?.Trim().ToLowerInvariant() == "yes") return true;
        Console.WriteLine("Nothing changed.");
        return false;
    }

    private static int Confirmed(Config config, string file, string parts)
    {
        if (!Yes()) return 1;
        if (!Update.HasSystem) return OfflineRestore(config, [file, parts]);
        using var single = Update.Lock();
        using var unbroken = new Unbroken();
        bool active = Wanted();
        try
        {
            // what was not saved is gone in both cases; the backup before the restore holds the state on the disk
            if (active && Service("stop") is not (0 or Linux.Service.NotSaved))
            {
                Console.Error.WriteLine("The server could not be stopped, nothing was changed.");
                return 1;
            }
            return Execute("runuser", ["-u", config.User, "--", Environment.ProcessPath!, "offline-restore", file, parts]);
        }
        // a failed restore has put everything back, so the server may start in both cases
        finally { if (active) Service("start"); }
    }

    /// <summary>After the service got another user, for example because the SPT folder moved.</summary>
    public static string NotMine(Config config) =>
        $"{config.StateFolder} does not belong to the user {Environment.UserName}. Run \"sudo bash install-linux.sh\" in the SPT folder again, it sets the rights.";

    /// <summary>The lock of the service: nobody may write profiles or start the server meanwhile.</summary>
    /// <param name="wait">A backup that was already running may take a while; the caller has stopped the service itself.</param>
    public static FileStream ServiceLock(Config config, string busy = "Stop the server first.", bool wait = false)
    {
        Directory.CreateDirectory(config.StateFolder);
        for (int second = 0; ; second++)
        {
            try { return new FileStream(Path.Combine(config.StateFolder, "service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (wait && second < LockSeconds)
            {
                if (second == 0) Console.WriteLine("Waiting for a running backup ...");
                Thread.Sleep(1000);
            }
            catch (IOException) { throw new UserError(busy); }
            catch (UnauthorizedAccessException) { throw new UserError(NotMine(config)); }
        }
    }

#if SPTAUTH_UPDATE_TEST
    private const int LockSeconds = 5;
#else
    private const int LockSeconds = 300;
#endif

    private static int OfflineRestore(Config config, string[] args)
    {
        if (args.Length != 2) throw Usage("restore <file> [profiles,mods,settings]");
        using var single = ServiceLock(config, wait: true);
        var backup = Backup.Read(args[0]) ?? throw new UserError($"{args[0]} is not a complete SPT AUTH backup or cannot be read by the user {config.User}.");
        BackupInfo safety;
        try
        {
            // first what an earlier restore left behind, so that the safety copy holds the real state
            if (Backup.Recover(config.Runtime)) Console.WriteLine("An interrupted restore was cleaned up first.");
            safety = Backup.Create(config.Runtime, config.BackupFolder, BackupContent, Backup.BeforeRestore, Version, null, default);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { throw new UserError(Text.F("bakRestoreFailed", Plain.Line(ex.Message))); }
        if (safety.Manifest.Skipped.Count > 0) throw new UserError(Text.F("bakRestoreFailed", Text.F("bakSafetyIncomplete", Plain.Line(string.Join("; ", safety.Manifest.Skipped)))));
        List<string> kept;
        try { kept = Backup.Restore(backup, config.Runtime, Parts(args[1]), System.Version.Parse(Version), null); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { throw new UserError(Text.F("bakRestoreFailed", Plain.Line(ex.Message))); }
        if (Backup.LeavesOutGame(backup, config.Runtime, Parts(args[1]))) Console.WriteLine("BepInEx of the backup was left out: this server has no such folder.");
        if (kept.Count > 0) Console.WriteLine($"{string.Join(", ", kept)}: the installed version stays, with the settings and accounts of the backup.");
        Console.WriteLine(Text.F("bakRestored", backup.Manifest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), safety.File));
        return 0;
    }
}
