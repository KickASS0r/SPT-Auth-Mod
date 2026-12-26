using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using SptAuth.Host;
using SptAuth.Services;

namespace SptAuth.Linux;

/// <summary>
/// "sptauth run", started by systemd: keeps the server running, restarts it after a crash and once a day, makes the
/// daily backup and answers the command line through a Unix socket that only root and the service user can open.
/// </summary>
public sealed partial class Service
{
    /// <summary>systemd does not try again after this code (see sptauth.service).</summary>
    public const int GiveUp = 3;
    /// <summary>Stopped on request, but the server did not confirm that the profiles are saved ("sptauth stop" says so).</summary>
    public const int NotSaved = 4;
    private const string Unsaved = "WARNING: the server did not confirm that the profiles are saved before it ended";
    private const int MaxCrashes = 3, PostponeMinutes = 5, MaxPostpones = 6, MissedMinutes = 15, History = 200;

    private Config _config = Config.Load();
    private DateTime _configTime;
    private Server? _server;
    private StreamWriter? _log;
    private readonly Lock _output = new();
    private readonly Queue<string> _recent = new();
    private readonly List<Channel<string>> _listeners = [];
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private volatile bool _stopWanted, _restartWanted, _unprotected;
    /// <summary>"active", "off", or null while the server has not answered yet.</summary>
    private volatile string? _protection;

    private DateTime? _restartDue;
    /// <summary>UTC, so that the change to summer time does not look like a sleeping computer.</summary>
    private DateTime _restartCheckedAt = DateTime.UtcNow;
    private readonly HashSet<int> _warned = [];
    private int _postponed;
    private bool _restarting;
    private DateTime _nextBackupCheck, _nextUpdateCheck = DateTime.Now.AddMinutes(1);
    private volatile string? _newVersion;

    public async Task<int> Run()
    {
        // between old and new files; the update starts the service itself when it ran before
        if (Update.Running())
        {
            Say(Update.Busy);
            return GiveUp;
        }
        Directory.CreateDirectory(_config.StateFolder);
        FileStream single;
        try { single = new FileStream(Path.Combine(_config.StateFolder, "service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new UserError("The service is already running."); }
        catch (UnauthorizedAccessException) { throw new UserError(Tool.NotMine(_config)); }
        using var _ = single;
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Quit);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Quit);
        _configTime = File.GetLastWriteTimeUtc(Config.Path);

        if (Backup.Recover(_config.Runtime)) Say("An interrupted restore was cleaned up, please check the state.");
        try { if (Update.Recover(_config.Runtime)) Say("An interrupted update was taken back, please run \"sudo sptauth update\" again."); }
        catch (UserError ex)
        {
            Say(ex.Message + "\nThe server is not started, the password protection may be missing. Unpack the package of SPT AUTH by hand and run install-linux.sh.");
            return GiveUp;
        }
        if (OwnFiles.Close(_config.Runtime) is { } open) Say(open);
        if (Update.OtherMods(_config.Runtime) is { } others) Say(others);
        using var socket = Listen();
        var accept = Accept(socket);
        var clock = Clock();
        try { return await Loop(); }
        finally
        {
            _shutdown.Cancel();
            socket.Dispose();
            try { File.Delete(_config.Socket); } catch (IOException) { }
            await Task.WhenAll(accept, clock);
            // a backup that is being written removes its unfinished file first
            await _backupGate.WaitAsync();
        }
    }

    private void Quit(PosixSignalContext context)
    {
        context.Cancel = true;
        _stopWanted = true;
        _shutdown.Cancel();
    }

    private async Task<int> Loop()
    {
        var crashes = new List<DateTime>();
        while (true)
        {
            if (!File.Exists(_config.ServerExe)) { Say(_config.ServerExe + " not found."); return GiveUp; }
            _restartWanted = _unprotected = false;
            _protection = null;
            bool unsaved = false;
            lock (_output)
            {
                _log?.Dispose();
                _log = new StreamWriter(_config.ServerLog, false, new UTF8Encoding(false)) { AutoFlush = true };
                try { _log.WriteLine(Diagnosis.StartLine(DateTimeOffset.Now)); } catch (IOException) { }
            }
            if (!PrepareInstall()) return GiveUp;
            Say($"Starting SPT {Backup.SptVersion(_config.Runtime)}");
            // a restart that fell due while no server ran is made up for by this start
            ResetSchedule();
            var server = new Server(_config.ServerExe, Print);
            _server = server;
            var guard = Task.WhenAll(Guard(server), Trial(server));
            try { await server.Exited.WaitAsync(_shutdown.Token); }
            catch (OperationCanceledException)
            {
                Say("Stopping the server");
                await server.Stop(force: true);
                unsaved = server.StoppedUnsaved;
                if (unsaved) Say(Unsaved);
            }
            await guard;
            _server = null;
            Say($"Server ended with code {server.ExitCode}");
            bool wanted = _shutdown.IsCancellationRequested || _stopWanted;
            if (_trial is not null)
            {
                bool back = EndTrial(wanted || _restartWanted);
                if (!wanted && !back) return GiveUp;
                if (!wanted) continue;
            }
            if (_unprotected && !wanted) return GiveUp;
            if (wanted) return unsaved ? NotSaved : 0;
            if (_restartWanted) continue;

            crashes.RemoveAll(t => t < DateTime.Now.AddMinutes(-10));
            crashes.Add(DateTime.Now);
            if (crashes.Count > MaxCrashes)
            {
                Say($"The server ended unexpectedly {crashes.Count} times in 10 minutes, giving up. \"sptauth diagnose\" shows broken mods, \"sptauth start\" tries again.");
                return GiveUp;
            }
            Say("The server ended unexpectedly, starting it again in 5 seconds");
            try { await Task.Delay(5000, _shutdown.Token); }
            catch (OperationCanceledException) { return 0; }
        }
    }

    // ---------- is the password protection really on ----------

    /// <summary>
    /// SPT starts without its mods when one of them is broken, and then everybody could sign in without a password.
    /// So the running server is asked, and stopped when the protection is switched on but does not answer.
    /// </summary>
    private async Task Guard(Server server)
    {
        bool expected = Protection.Wanted(_config.Runtime);
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromSeconds(5) };
        bool told = false;
        while (server.Running && !_shutdown.IsCancellationRequested)
        {
            if (server.StartFailed) { _trialProblem ??= "not-ready"; await Task.Delay(1000); await server.End(); return; }
            HttpStatusCode? answer = null;
            if (server.ModsOff) answer = HttpStatusCode.NotFound;
            else
                try
                {
                    var (ip, port, _) = Network.Read(_config.Runtime);
                    using var response = await http.GetAsync($"https://{Network.LocalHost(ip)}:{port}/authenticator/v1/session", _shutdown.Token);
                    answer = response.StatusCode;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { }
                catch (Exception ex)
                {
                    // for example a damaged address or port in the settings: keep trying, never end this check silently
                    if (!told) Say("The password protection cannot be checked, address and port of the server are not readable (http.json, fika.jsonc): " + ex.Message);
                    told = true;
                }
            if (answer is { } status)
            {
                bool active = status is HttpStatusCode.Unauthorized or HttpStatusCode.OK;
                if (expected && !active)
                {
                    if (_trial is not null)
                    {
                        await FailTrial(server, server.ModsOff ? "mods-off" : "protection");
                        return;
                    }
                    Say("The password protection is switched on but not active" + (server.ModsOff ? " (a broken mod switched all mods off)" : "")
                        + ". The server is stopped. \"sptauth diagnose\" shows the reason.");
                    _unprotected = true;
                    await server.Stop(force: true);
                    return;
                }
                if (_protection is null) Say(active ? "Password protection is active" : "Password protection is off");
                _protection = active ? "active" : "off";
                if (!server.StartSuspect) return;
            }
            try { await Task.Delay(1000, _shutdown.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    // ---------- output ----------

    private void Say(string text) => Print("[SPT AUTH] " + text);

    private void Print(string line)
    {
        lock (_output)
        {
            Console.WriteLine(line);
            try { _log?.WriteLine(line); } catch (IOException) { }
            _recent.Enqueue(line);
            if (_recent.Count > History) _recent.Dequeue();
            foreach (var listener in _listeners) listener.Writer.TryWrite(line);
        }
    }

    // ---------- schedule ----------

    private async Task Clock()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            try
            {
                Reload();
                CheckRestart();
                CheckInstall();
                if (_config.CheckUpdates && DateTime.Now >= _nextUpdateCheck)
                {
                    _nextUpdateCheck = DateTime.Now.AddDays(1);
                    _ = CheckUpdate();
                }
                if (DateTime.Now >= _nextBackupCheck)
                    try { await CheckBackup(); }
                    finally { _restartCheckedAt = DateTime.UtcNow; } // a long backup is no sleep, it only delays the restart
            }
            catch (Exception ex) { Say("Schedule: " + ex.Message); }
            try { await Task.Delay(1000, _shutdown.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Reload()
    {
        var time = File.GetLastWriteTimeUtc(Config.Path);
        if (time == _configTime) return;
        _configTime = time;
        var fresh = Config.Load();
        // the folders belong to the running service, they change with its next start
        (fresh.Runtime, fresh.StateFolder, fresh.Socket) = (_config.Runtime, _config.StateFolder, _config.Socket);
        _config = fresh;
        ResetSchedule();
        _nextBackupCheck = default;
        Say("Settings read again");
    }

    private void ResetSchedule()
    {
        _restartDue = null;
        _warned.Clear();
        _postponed = 0;
    }

    private DateTime? NextRestart()
    {
        if (!Config.TryTime(_config.RestartTime, out var time)) return null;
        var today = DateTime.Today + time;
        return today > DateTime.Now ? today : today.AddDays(1);
    }

    /// <summary>Same rules as in SPT AUTH Host: warnings by mail, waits up to 6 times 5 minutes for running raids.</summary>
    private void CheckRestart()
    {
        bool slept = DateTime.UtcNow - _restartCheckedAt > TimeSpan.FromMinutes(1);
        _restartCheckedAt = DateTime.UtcNow;
        _restartDue ??= NextRestart();
        // nobody was warned, so the restart waits for the next day
        if (slept && !_restarting && _restartDue is { } missed && DateTime.Now - missed > TimeSpan.FromMinutes(MissedMinutes))
        {
            if (_server is not null) Say($"The computer was asleep at {missed:HH:mm}, the daily restart is skipped today");
            ResetSchedule();
            return;
        }
        if (_restartDue is not { } due || _restarting || _server is not { Ready: true } server || _backupGate.CurrentCount == 0) return;
        var left = due - DateTime.Now;
        if (left <= TimeSpan.Zero && (!_warned.Contains(1) || left < TimeSpan.FromMinutes(-1)))
        {
            // a backup was in the way: the last warning is missing or long out of date, so warn the players now
            _warned.Remove(1);
            _restartDue = DateTime.Now.AddMinutes(1);
            return;
        }
        foreach (int minutes in new[] { Math.Clamp(_config.RestartWarnMinutes, 0, 60), 1 }.Distinct())
        {
            if (minutes <= 0 || left > TimeSpan.FromMinutes(minutes) || left <= TimeSpan.FromMinutes(minutes - 1) || !_warned.Add(minutes)) continue;
            _ = Tell(server, $"Scheduled server restart in {minutes} minute{(minutes == 1 ? "" : "s")}. Please finish your raid and return to the menu.");
        }
        if (left <= TimeSpan.Zero) _ = ScheduledRestart(server);
    }

    private static async Task Tell(Server server, string text)
    {
        try { await server.Run("msg all " + text); }
        catch (UserError) { }
    }

    private async Task ScheduledRestart(Server server)
    {
        _restarting = true;
        try
        {
            // no answer is no "nobody plays": it waits as well, but not for ever
            if (_postponed < MaxPostpones && await InRaid(server) is var raid and not false)
            {
                _postponed++;
                _restartDue = DateTime.Now.AddMinutes(PostponeMinutes);
                _warned.Clear();
                _warned.Add(Math.Clamp(_config.RestartWarnMinutes, 0, 60));
                _warned.Remove(1); // the last warning always comes
                if (raid is null) Say($"The server did not say whether a raid is running, the restart waits {PostponeMinutes} minutes");
                await Tell(server, raid == true ? $"Server restart waits for running raids ({PostponeMinutes} more minutes)."
                    : $"Server restart postponed by {PostponeMinutes} minutes.");
                return;
            }
            Say("Scheduled restart");
            _restartWanted = true;
            if (!await server.Stop(force: false))
            {
                _restartWanted = false;
                Say("Saving failed, the scheduled restart is skipped");
            }
            else if (server.StoppedUnsaved) Say(Unsaved);
            Done();
        }
        catch (Exception ex)
        {
            Done();
            Say("Scheduled restart: " + ex.Message);
        }
        finally { _restarting = false; }

        void Done()
        {
            _restartDue = null; // next day
            _warned.Clear();
            _postponed = 0;
        }
    }

    /// <summary>Null when the server did not answer.</summary>
    private static async Task<bool?> InRaid(Server server)
    {
        const string kind = "@json players ";
        try
        {
            var line = (await server.Run("players --json")).FirstOrDefault(l => l.StartsWith(kind, StringComparison.Ordinal));
            if (line is null) return null;
            using var json = JsonDocument.Parse(line[kind.Length..]);
            return json.RootElement.EnumerateArray().Any(p => p.GetProperty("state").GetString() == "raid");
        }
        catch (Exception ex) when (ex is UserError or JsonException) { return null; }
    }

    /// <summary>Also makes up for a backup that was missed while the computer was off.</summary>
    private async Task CheckBackup()
    {
        if (!Config.TryTime(_config.BackupTime, out var time)) { _nextBackupCheck = DateTime.MaxValue; return; }
        // not during the start: wait for the console
        if (_server is not { Ready: true } || _restarting) return;
        var due = DateTime.Today + time;
        if (due > DateTime.Now) due = due.AddDays(-1);
        var root = Backup.RootOf(_config.Runtime);
        var last = Backup.List(_config.BackupFolder).FirstOrDefault(b => b.Manifest.Kind == Backup.Auto && b.Manifest.Root == root);
        if (last != null && last.Manifest.CreatedUtc.ToLocalTime() >= due) { _nextBackupCheck = due.AddDays(1); return; }
        // after a failure try again in an hour
        _nextBackupCheck = DateTime.Now.AddHours(1);
        var (ok, text) = await MakeBackup(Backup.Auto);
        Say(text);
        if (!ok) return;
        _nextBackupCheck = due.AddDays(1);
        int deleted = Backup.Prune(_config.BackupFolder, _config.Runtime, _config.BackupKeep);
        if (deleted > 0) Say($"{deleted} old automatic backup(s) deleted");
    }

    private async Task<(bool Ok, string Text)> MakeBackup(string kind)
    {
        await _backupGate.WaitAsync();
        try
        {
            var note = "";
            if (_server is { Ready: true } server && !(await server.Run("save")).Contains("All profiles saved."))
                note = " " + Text.T("bakNotSaved");
            var info = await Task.Run(() => Backup.Create(_config.Runtime, _config.BackupFolder, Tool.BackupContent, kind, Tool.Version, null, _shutdown.Token));
            return (true, Tool.Describe(info) + note);
        }
        catch (Exception ex) { return (false, Text.F("bakFailed", ex.Message)); }
        finally { _backupGate.Release(); }
    }

    /// <summary>Only a note in the log. Without internet it stays silent and tries again tomorrow.</summary>
    private async Task CheckUpdate()
    {
        try
        {
            var (version, lines) = await Update.Look(_config.Runtime, _shutdown.Token);
            _newVersion = version;
            foreach (var line in lines) Say(line);
        }
        catch (Exception ex) when (ex is UpdateException or OperationCanceledException) { }
        catch (Exception ex) { Say("Looking for a new version: " + ex.Message); }
    }

    // ---------- command line ----------

    private Socket Listen()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_config.Socket)!);
        File.Delete(_config.Socket); // left over after a power cut; the lock above rules out a second service
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(_config.Socket));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_config.Socket, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        socket.Listen(8);
        return socket;
    }

    private async Task Accept(Socket socket)
    {
        while (true)
        {
            Socket client;
            try { client = await socket.AcceptAsync(_shutdown.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (!_shutdown.IsCancellationRequested) continue;
                // saving can take minutes: who asks meanwhile must not wait for an answer that never comes
                socket.Dispose();
                try { File.Delete(_config.Socket); } catch (IOException) { }
                return;
            }
            _ = Serve(client);
        }
    }

    private async Task Serve(Socket client)
    {
        try
        {
            await using var stream = new NetworkStream(client, true);
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            var request = await reader.ReadLineAsync(_shutdown.Token) ?? "";
            var (kind, rest) = request.IndexOf(' ') is > 0 and var at ? (request[..at], request[(at + 1)..]) : (request, "");
            switch (kind)
            {
                case "info": await writer.WriteLineAsync(Info()); break;
                case "backup":
                    var (ok, text) = await MakeBackup(Backup.Manual);
                    await writer.WriteLineAsync((ok ? "" : Tool.ErrorMark) + text);
                    break;
                case "command":
                    foreach (var line in await Command(rest)) await writer.WriteLineAsync(line);
                    break;
                case "attach": await Attach(reader, writer); break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { } // the other side is gone
        catch (Exception ex) { Say("Command line: " + ex.Message); }
    }

    private async Task<List<string>> Command(string command)
    {
        if (_server is not { } server) return [Tool.ErrorMark + "The server is not running."];
        // typed in the console: the service ends with the server instead of starting it again
        bool stop = command.Trim().ToLowerInvariant() is "stop" or "exit" or "quit";
        if (stop) _stopWanted = true;
        try
        {
            var reply = await server.Run(command);
            if (stop && reply.Any(l => l.StartsWith("Save failed", StringComparison.Ordinal))) _stopWanted = false;
            return reply;
        }
        catch (UserError ex)
        {
            if (stop) _stopWanted = false;
            return [Tool.ErrorMark + ex.Message];
        }
    }

    private async Task Attach(StreamReader reader, StreamWriter writer)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(5000) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_output)
        {
            foreach (var line in _recent) channel.Writer.TryWrite(line);
            _listeners.Add(channel);
        }
        using var end = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var send = Send();
        try
        {
            while (await reader.ReadLineAsync(end.Token) is { } command)
                // normal replies arrive with the output, only secrets and refusals are for this window alone
                foreach (var line in await Command(command))
                    if (line.StartsWith(Server.SecretMark, StringComparison.Ordinal) || line.StartsWith(Tool.ErrorMark, StringComparison.Ordinal)) channel.Writer.TryWrite(line);
        }
        finally
        {
            lock (_output) _listeners.Remove(channel);
            channel.Writer.TryComplete();
            end.Cancel();
            await send;
        }

        async Task Send()
        {
            try { await foreach (var line in channel.Reader.ReadAllAsync(end.Token)) await writer.WriteLineAsync(line); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private string Info()
    {
        var text = new StringBuilder();
        if (_server is { Running: true } server)
        {
            var (bytes, cpu) = server.Usage();
            var up = DateTime.Now - server.StartedAt;
            text.AppendLine($"Server:     {(server.ModsOff ? "running without mods" : server.Ready ? "running" : _protection is null ? "starting" : "running, console commands not available")}, PID {server.Id}, up {(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}, {Backup.FormatSize(bytes)} RAM, {cpu:0} % CPU");
            text.AppendLine($"Protection: {_protection ?? "not checked yet"}");
        }
        else text.AppendLine("Server:     not running");
        if ((_restartDue ?? NextRestart()) is { } due) text.AppendLine($"Restart:    {due:yyyy-MM-dd HH:mm}");
        if (_newVersion is { } version) text.AppendLine($"Update:     SPT AUTH {version} is available (sudo sptauth update)");
        return text.ToString().TrimEnd();
    }
}
