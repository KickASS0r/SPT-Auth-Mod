using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SptAuth.Host;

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
            case "run": return await new Service().Run();
            case "help" or "--help" or "-h": return await Help();
        }

        var config = Config.Load();
        bool root = IsRoot;
        if (!OperatingSystem.IsWindows() && !root && Environment.UserName != config.User)
            throw new UserError($"Please run it as root: sudo sptauth {string.Join(' ', args)}");
        switch (command)
        {
            case "start" or "stop" or "restart": return Service(command);
            case "status": return await Status(config);
            case "logs": return Execute("journalctl", ["-u", Unit, "-n", "100", "-f", "-o", "cat"]);
            case "console" or "attach": return await Attach(config);
            case "schedule": return Schedule(config, rest);
            case "restore": return Restore(config, rest);
            case "import": return Import(config, rest);
            case "backup":
                if (await Ask(config, "backup") is { } answer) return Show(answer);
                break; // service stopped: done below without it
            case "backups" or "network" or "protect" or "diagnose" or "offline-restore": break;
            default:
                return Show(await Ask(config, "command " + string.Join(' ', args)) ?? throw NotRunning());
        }

        // from here on files of the server are touched: never as root, its folders belong to the service user
        if (root && !OperatingSystem.IsWindows()) return Execute("runuser", ["-u", config.User, "--", Environment.ProcessPath!, .. args]);
        switch (command)
        {
            case "backup":
                Console.WriteLine(Describe(Backup.Create(config.Runtime, config.BackupFolder, BackupContent, Backup.Manual, Version, null, default)));
                return 0;
            case "backups": return ListBackups(config);
            case "network": return NetworkCommand(config, rest);
            case "protect": return Protect(config, rest);
            case "diagnose": return Diagnose(config);
            default: return OfflineRestore(config, rest);
        }
    }

    // ---------- helpers ----------

    private static bool IsRoot => Environment.IsPrivilegedProcess;
    private static UserError Usage(string text) => new("Usage: sptauth " + text);
    private static UserError NotRunning() => new("The service is not running. Start it with: sudo sptauth start");

    private static int Execute(string file, string[] args)
    {
        // Ctrl+C ends the child (journalctl), this process waits for it
        ConsoleCancelEventHandler keep = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += keep;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false })!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new UserError($"{file}: {ex.Message}"); }
        finally { Console.CancelKeyPress -= keep; }
    }

    private static int Service(string verb)
    {
        if (!IsRoot) throw new UserError($"Please run it as root: sudo sptauth {verb}");
        // "start" after giving up: forget the earlier failures
        if (verb != "stop") Execute("systemctl", ["reset-failed", Unit]);
        int code = Execute("systemctl", [verb, Unit]);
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
        while (await reader.ReadLineAsync() is { } line) lines.Add(line);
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
        if (await Ask(config, "info") is not { } info)
        {
            Console.WriteLine("Service:    stopped");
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
            Console.WriteLine($"  {(mod.State switch { Health.Ok => "ok", Health.Unknown => "?", Health.Warning => "WARNING", _ => "FAILED" }),-8} {mod.Name} {mod.Version}{(mod.Reason.Length > 0 && mod.State != Health.Ok ? "\n           " + mod.Reason : "")}");
        return report.Problems > 0 ? 1 : 0;
    }

    // ---------- backups ----------

    public static string Describe(BackupInfo info) =>
        Text.F("bakDone", info.File, Backup.FormatSize(info.Size), info.Manifest.Files.Count)
        + (info.Manifest.Skipped.Count > 0 ? " " + Text.F("bakSkipped", info.Manifest.Skipped.Count) + ": " + string.Join("; ", info.Manifest.Skipped) : "");

    private static int ListBackups(Config config)
    {
        var list = Backup.List(config.BackupFolder);
        if (list.Count == 0) Console.WriteLine($"No backups in {config.BackupFolder}");
        foreach (var b in list)
            Console.WriteLine($"  {b.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {b.Manifest.Kind,-14}  SPT {b.Manifest.SptVersion}  {Backup.FormatSize(b.Size),8}  {Path.GetFileName(b.File)}");
        return 0;
    }

    private static string BackupPath(Config config, string name) => File.Exists(name) ? Path.GetFullPath(name) : Path.Combine(config.BackupFolder, name);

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
        if (backup.Manifest.SptVersion != current) Console.WriteLine(Text.F("bakOtherSpt", backup.Manifest.SptVersion, current));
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
        string from = backup.Manifest.SptVersion, to = Backup.SptVersion(config.Runtime);
        bool known = System.Version.TryParse(from, out var old) & System.Version.TryParse(to, out var now);
        if (known && old > now) throw new UserError($"The backup is from SPT {from}, this server is {to}. Profiles cannot go back to an older version.");
        bool accounts = Protection.Installed(config.Runtime) && paths.Contains(AccountData + "authenticator.db");

        Console.WriteLine($"Backup of {backup.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}, SPT {from}: {profiles} profile(s), {(accounts ? "accounts, passwords and profile history" : "no accounts")}");
        if (from != to) Console.WriteLine($"Note: this server is SPT {to}. Check SPT's release notes whether it accepts profiles of {from}.");
        if (!accounts) Console.WriteLine("Note: players need a new setup code when the password protection is on (sptauth setupcode <name>).");
        var here = Path.Combine(config.Runtime, "user", "mods");
        var missing = paths.Where(p => p.StartsWith(ModFolder, StringComparison.Ordinal) && p[ModFolder.Length..].Contains('/')).Select(p => p[ModFolder.Length..].Split('/')[0])
            .Distinct().Where(m => !Directory.Exists(Path.Combine(here, m))).Order().ToList();
        if (missing.Count > 0) Console.WriteLine($"Note: these server mods are in the backup but not on this server: {string.Join(", ", missing)}. If profiles contain items of them, install them first.");
        Console.WriteLine("All profiles and accounts on this server are replaced; the current state is backed up first. Mods and settings stay. The server stops for this.");
        if (accounts) Console.WriteLine("Blocks, invitations, codes and service tokens revoked since then are valid again.");
        return Confirmed(config, file, accounts ? "profiles,accounts" : "profiles");
    }

    private static int Confirmed(Config config, string file, string parts)
    {
        Console.Write("Type \"yes\" to continue: ");
        if (Console.ReadLine()?.Trim().ToLowerInvariant() != "yes") { Console.WriteLine("Nothing changed."); return 1; }
        if (OperatingSystem.IsWindows()) return OfflineRestore(config, [file, parts]);
        bool active = Execute("systemctl", ["is-active", "--quiet", Unit]) == 0;
        if (active && Service("stop") != 0) return 1;
        int code = Execute("runuser", ["-u", config.User, "--", Environment.ProcessPath!, "offline-restore", file, parts]);
        // a failed restore has put everything back, so the server may start in both cases
        if (active) Service("start");
        return code;
    }

    private static int OfflineRestore(Config config, string[] args)
    {
        if (args.Length != 2) throw Usage("restore <file> [profiles,mods,settings]");
        // the lock of the service: nobody may write the profiles meanwhile
        Directory.CreateDirectory(config.StateFolder);
        FileStream single;
        try { single = new FileStream(Path.Combine(config.StateFolder, "service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new UserError("Stop the server first."); }
        using var _ = single;
        var backup = Backup.Read(args[0]) ?? throw new UserError($"{args[0]} is not a complete SPT AUTH backup or cannot be read by the user {config.User}.");
        var safety = Backup.Create(config.Runtime, config.BackupFolder, BackupContent, Backup.BeforeRestore, Version, null, default);
        if (safety.Manifest.Skipped.Count > 0) throw new UserError(Text.F("bakRestoreFailed", Text.F("bakSafetyIncomplete", string.Join("; ", safety.Manifest.Skipped))));
        try { Backup.Restore(backup, config.Runtime, Parts(args[1]), null); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { throw new UserError(Text.F("bakRestoreFailed", ex.Message)); }
        Console.WriteLine(Text.F("bakRestored", backup.Manifest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), safety.File));
        return 0;
    }
}
