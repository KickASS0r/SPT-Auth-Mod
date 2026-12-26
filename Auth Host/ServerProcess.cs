using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using SptAuth.Shared;

namespace SptAuth.Host;

/// <summary>
/// Runs SPT.Server.exe without a console window and passes its output on line by line.
/// Commands go to the server's standard input, where the SptAuth.Server mod reads them (the server itself reads none).
/// The 5.0 server ignores Ctrl+C after startup, so the only clean way to stop it is the mod's "stop" command,
/// which saves all profiles first and does not stop when the save fails.
/// </summary>
public sealed class ServerProcess
{
    private Process? _process;
    private StreamWriter? _log;
    private StreamWriter? _input;
    private string _key = "";

    /// <summary>A line of server output; the flag is true for standard error.</summary>
    public event Action<string, bool>? Line;

    /// <summary>A server process ended, with its exit code. It may no longer be the current one, see <see cref="IsCurrent"/>.</summary>
    public event Action<Process, int>? Exited;

    /// <summary>False for a process whose successor was started before its end was handled.</summary>
    public bool IsCurrent(Process process) => ReferenceEquals(process, _process);

    /// <summary>Reply lines with secrets (setup codes); see Authenticator AccountConsoleCommandProvider.</summary>
    public const string SecretPrefix = "[Console] @secret ";
    private const string InvitesPrefix = "[Console] @json invites ";

    /// <summary>Machine-readable reply lines: "[Console] @json &lt;kind&gt; &lt;json&gt;".</summary>
    public const string JsonPrefix = "[Console] @json ";

    private TimeSpan _lastCpu;
    private DateTime _lastCpuAt;

    public bool Running => _process is { HasExited: false };

    /// <summary>What the stopping server is waiting for, in the words of the mod; null when it did not say.</summary>
    public string? ShutdownWaits { get; private set; }

    /// <summary>The last stop was refused because saving failed: the server keeps running.</summary>
    public bool StopRefused { get; private set; }

    /// <summary>Memory (working set) and CPU share of the server since the last call; null when it does not run.</summary>
    public (long Bytes, double Cpu)? Usage()
    {
        var process = _process;
        if (process is null) return null;
        try
        {
            if (process.HasExited) return null;
            process.Refresh();
            var now = DateTime.UtcNow;
            var cpu = process.TotalProcessorTime;
            double share = 0;
            if (_lastCpuAt != default && now > _lastCpuAt)
                share = (cpu - _lastCpu).TotalMilliseconds / ((now - _lastCpuAt).TotalMilliseconds * Environment.ProcessorCount) * 100;
            _lastCpu = cpu;
            _lastCpuAt = now;
            return (process.WorkingSet64, Math.Clamp(share, 0, 100));
        }
        catch
        {
            return null;
        }
    }
    public int? ProcessId => Running ? _process!.Id : null;
    public DateTime StartedAt { get; private set; }

    /// <summary>
    /// SptAuth.Server next to the server is older than 1.10.2 and does not mark its lines. Then only "Server ready" is
    /// believed; replies and live views are ignored until the mod is updated (it is in the same package as this program).
    /// </summary>
    public bool OutdatedMod { get; private set; }

    private static bool IsOutdated(string serverExe)
    {
        try
        {
            var dll = Path.Combine(Path.GetDirectoryName(serverExe)!, "user", "mods", "SptAuth.Server", "SptAuth.Server.dll");
            return File.Exists(dll) && AssemblyName.GetAssemblyName(dll).Version < new Version(1, 10, 2);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>True when user/mods/SptAuth.Server is next to the server (console commands and a clean stop).</summary>
    public static bool HasConsoleMod(string serverExe) =>
        File.Exists(Path.Combine(Path.GetDirectoryName(serverExe)!, "user", "mods", "SptAuth.Server", "SptAuth.Server.dll"));

    /// <summary>A server from this exe that was not started by us (other host, launcher, console window).</summary>
    public static int? FindForeign(string serverExe, int? own)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(serverExe));
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.Id != own && string.Equals(process.MainModule?.FileName, serverExe, StringComparison.OrdinalIgnoreCase))
                        return process.Id;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    public void Start(string serverExe)
    {
        if (Running) throw new InvalidOperationException("The server is already running.");
        Release();
        if (!File.Exists(serverExe)) throw new FileNotFoundException(Text.F("errNoServer", serverExe), serverExe);
        try
        {
            _log = new StreamWriter(HostSettings.ServerLogPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            _log.WriteLine(Diagnosis.StartLine(DateTimeOffset.Now));
        }
        catch
        {
            _log = null; // a second program holds the log: run without it
        }

        var start = new ProcessStartInfo(serverExe)
        {
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        _key = ConsoleChannel.NewKey();
        start.Environment[ConsoleChannel.Variable] = _key;
        start.Environment[ModInstall.Variable] = "1";
        OutdatedMod = IsOutdated(serverExe);
        ShutdownWaits = null;
        StopRefused = false;
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnLine(e.Data, false);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, true);
        process.Exited += (_, _) =>
        {
            int code;
            try { code = process.ExitCode; }
            catch { code = -1; }
            Write($"[SPT AUTH Host] server exited with code {code}");
            Exited?.Invoke(process, code);
        };
        if (!process.Start())
        {
            process.Dispose();
            throw new IOException(Text.T("errStart"));
        }
        _process = process;
        _input = process.StandardInput;
        _input.AutoFlush = true;
        StartedAt = DateTime.Now;
        _lastCpuAt = default;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private void OnLine(string? data, bool error)
    {
        if (data is null) return;
        var stripped = Ansi.Strip(data);
        var clean = ConsoleChannel.Accept(stripped, _key, out bool genuine);
        if (genuine)
        {
            data = clean;
            const string waits = ConsoleChannel.Prefix + ConsoleChannel.ShutdownWaits;
            if (clean.StartsWith(waits, StringComparison.Ordinal)) ShutdownWaits = clean[waits.Length..];
            if (clean.StartsWith(ConsoleChannel.Prefix + "Save failed", StringComparison.Ordinal)) StopRefused = true;
        }
        else if (OutdatedMod && stripped.StartsWith(ConsoleChannel.Prefix + "Server ready", StringComparison.Ordinal)) clean = stripped;
        else if (clean != stripped) data = " " + data;
        // a setup code from the Authenticator: shown once in the window, never written to the log file
        // invitations: their notes often name people
        Write(clean.StartsWith(SecretPrefix, StringComparison.Ordinal) ? SecretPrefix + "(hidden)" : clean.StartsWith(InvitesPrefix, StringComparison.Ordinal) ? InvitesPrefix + "(hidden)" : clean);
        try { Line?.Invoke(data, error); }
        catch { /* a broken listener must not end the reader */ }
    }

    private void Write(string line)
    {
        var log = _log;
        if (log is null) return;
        try
        {
            lock (log) log.WriteLine(line);
        }
        catch
        {
            // the log is not critical
        }
    }

    /// <summary>Sends one command line to the server. False when the server is gone.</summary>
    public bool Send(string command)
    {
        var input = _input;
        if (!Running || input is null) return false;
        // one command is one line, whatever text went into it
        command = string.Concat(command.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c));
        try
        {
            lock (input) input.WriteLine(command);
            // address and note of an invitation
            Write("> " + (command.TrimStart().StartsWith("invite ", StringComparison.OrdinalIgnoreCase) ? "invite (hidden)" : command));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Asks the mod to save and shut the server down and waits for the exit. False: still running after the timeout.</summary>
    public async Task<bool> StopAsync(TimeSpan timeout)
    {
        var process = _process;
        if (process is null || process.HasExited) return true;
        StopRefused = false;
        if (!Send("stop")) return process.HasExited;
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancel.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }

    /// <summary>Ends the process without saving. Only after the user confirmed it.</summary>
    public void Kill()
    {
        try
        {
            if (Running) _process!.Kill(entireProcessTree: true);
        }
        catch
        {
            // already gone
        }
    }

    /// <summary>Like <see cref="Kill"/>, and waits until the process is really gone. False: it still runs.</summary>
    public async Task<bool> KillAsync()
    {
        var process = _process;
        if (process is null) return true;
        Kill();
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(cancel.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return !Running;
        }
        catch (InvalidOperationException)
        {
            return true; // its end was handled meanwhile
        }
    }

    public void Release()
    {
        try { _input?.Dispose(); } catch { }
        _input = null;
        _process?.Dispose();
        _process = null;
        var log = _log;
        _log = null;
        if (log != null) lock (log) log.Dispose();
    }
}
