using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SptAuth.Host;
using SptAuth.Shared;

namespace SptAuth.Linux;

/// <summary>One run of the SPT server. Commands go to its standard input, where the SptAuth.Server mod reads them.</summary>
public sealed partial class Server
{
    public const string Prefix = ConsoleChannel.Prefix;
    private const string Secret = Prefix + "@secret ", Sync = Prefix + "@json sync ", Upload = Prefix + "@json upload ", Security = Prefix + "@json security ", Install = Prefix + ModInstall.Message;

    // colours, and sequences that set the title or write to the clipboard of a terminal
    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B[\]PX^_][^\x07\x1B]*(?:\x07|\x1B\\)?")]
    private static partial Regex Ansi();

    /// <summary>The whole answer to an end mark. The mark alone also could be the name of a player.</summary>
    [GeneratedRegex("^\\[Console\\] Unknown command \"(?<mark>sptauth-end-[0-9a-f]{32})\"\\. Type \"help\" for a list\\.$")]
    private static partial Regex EndAnswer();

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SendSignal(int pid, int signal);

    private readonly Process _process;
    private readonly string _key = ConsoleChannel.NewKey();
    private volatile bool _started;
    private readonly StreamWriter _input;
    private readonly Action<string> _line;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _sync = new();
    private readonly string _runtime;
    private List<string>? _reply;
    private string _mark = "";
    private TaskCompletionSource? _replyDone;
    private (TimeSpan Cpu, DateTime At) _last;

    /// <summary>The console commands can be used.</summary>
    public bool Ready { get; private set; }
    /// <summary>One bad mod made the server start without any mod.</summary>
    public bool ModsOff { get; private set; }
    private volatile bool _installWanted;
    /// <summary>Mods chosen in the SIC are checked and wait for a restart.</summary>
    public bool InstallWanted { get => _installWanted; set => _installWanted = value; }
    private long _failedAt; // Environment.TickCount64, 0 = no sign of it
    /// <summary>
    /// The start ended with an exception; the server then waits for a key press that never comes. One line in the log is no
    /// proof, it can come from a client: the server also must not get ready for a while.
    /// </summary>
    public bool StartFailed => StartSuspect && Environment.TickCount64 - Interlocked.Read(ref _failedAt) > Diagnosis.StartFailureGrace.TotalMilliseconds;
    /// <summary>The log says the start failed, and the server is not ready.</summary>
    public bool StartSuspect => !_started && !ModsOff && Interlocked.Read(ref _failedAt) != 0;
    public DateTime StartedAt { get; } = DateTime.Now;
    public int Id => _process.Id;
    public bool Running => !_process.HasExited;
    public int ExitCode => _process.ExitCode;
    public Task Exited { get; }
    private volatile bool _stopAsked, _saved;
    /// <summary>It was stopped by <see cref="Stop"/>, but never said that all profiles are saved.</summary>
    public bool StoppedUnsaved => _stopAsked && !_saved;

    /// <param name="line">Every output line without colours; secrets are already hidden.</param>
    public Server(string exe, Action<string> line)
    {
        _line = line;
        _runtime = Path.GetDirectoryName(exe)!;
        var utf8 = new UTF8Encoding(false);
        _process = new Process
        {
            StartInfo = new ProcessStartInfo(exe)
            {
                WorkingDirectory = _runtime, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
            },
        };
        _process.StartInfo.Environment[ConsoleChannel.Variable] = _key;
        _process.StartInfo.Environment[ModInstall.Variable] = "1";
        _process.OutputDataReceived += (_, e) => OnLine(e.Data);
        _process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        if (!_process.Start()) throw new IOException("The server could not be started.");
        _input = _process.StandardInput;
        _input.AutoFlush = true;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        Exited = _process.WaitForExitAsync();
    }

    private void OnLine(string? data)
    {
        if (data is null) return;
        // the log contains text of players, and it ends up in the terminal of an administrator
        var text = ConsoleChannel.Clean(Ansi().Replace(data, ""));
        bool ready = text.StartsWith(Prefix + "Server ready", StringComparison.Ordinal);
        text = ConsoleChannel.Accept(text, _key, out bool genuine);
        if (ready && !genuine && !_started)
        {
            _started = true;
            _line("SptAuth.Server is older than this service, so commands do not work. Please unpack the whole package again and run install-linux.sh.");
        }
        lock (_sync)
        {
            if (text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (EndAnswer().Match(text) is { Success: true } end)
                {
                    if (end.Groups["mark"].Value == _mark) _replyDone?.TrySetResult();
                    return;
                }
                if (text.StartsWith(Prefix + "Server ready", StringComparison.Ordinal)) Ready = _started = true;
                else if (text.StartsWith(Sync, StringComparison.Ordinal) || text.StartsWith(Upload, StringComparison.Ordinal)) return; // progress for the window of SPT AUTH Host
                else if (text.StartsWith(Install, StringComparison.Ordinal)) { InstallWanted = true; return; }
                else if (text.StartsWith(Security, StringComparison.Ordinal))
                {
                    // comes at any time, also in the middle of an answer: into the log of the service, not into the answer
                    _line("Security notice: " + text[Security.Length..]);
                    return;
                }
                else _reply?.Add(text[Prefix.Length..]);
            }
        }
        if (!_started && Diagnosis.IsStartFailure(text)) Interlocked.CompareExchange(ref _failedAt, Environment.TickCount64, 0);
        // once the server listens the line can come from a client; whether the protection works is asked by the service anyway
        if (!_started && !ModsOff && Diagnosis.IsAllModsOff(_runtime, text) && !Listening()) ModsOff = true;
        _line(text.StartsWith(Secret, StringComparison.Ordinal) ? Secret + "(hidden)" : text);
    }

    private bool Listening()
    {
        try { return Diagnosis.IsListening(Network.Read(_runtime).Port); }
        catch (Exception) { return true; } // unreadable settings of any kind must not end the thread that reads the output
    }

    public const string SecretMark = "@secret ";

    /// <summary>
    /// Runs one console command and returns its reply lines. The mod answers in order, so the answer to an unknown
    /// command sent right after it marks the end. Secret lines keep the prefix <see cref="SecretMark"/>.
    /// </summary>
    public async Task<List<string>> Run(string command)
    {
        if (!Ready || !Running) throw new UserError("The server console is not ready.");
        command = command.ReplaceLineEndings(" ").Trim();
        await _gate.WaitAsync();
        try
        {
            var reply = new List<string>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                _reply = reply;
                _mark = $"sptauth-end-{Guid.NewGuid():N}";
                _replyDone = done;
            }
            _line("> " + command);
            await _input.WriteLineAsync(command);
            await _input.WriteLineAsync(_mark);
            // "stop" ends the process before the mark is answered
            await Task.WhenAny(done.Task, Exited, Task.Delay(TimeSpan.FromMinutes(2)));
            lock (_sync)
            {
                _reply = null;
                _mark = "";
                if (!done.Task.IsCompleted && Running) reply.Add("No answer from the server within 2 minutes.");
                return [.. reply];
            }
        }
        catch (IOException)
        {
            throw new UserError("The server has ended.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Saves and stops. False when the server refused because saving failed (it keeps running then), except with
    /// <paramref name="force"/>: the whole service is shutting down and systemd would end the process anyway.
    /// </summary>
    public async Task<bool> Stop(bool force)
    {
        // one that is still starting has nothing to save
        if (Ready || ModsOff) _stopAsked = true;
        if (Ready && !ModsOff)
        {
            try
            {
                var reply = await Run("stop");
                if (reply.Any(l => l.StartsWith("All profiles saved", StringComparison.Ordinal))) _saved = true;
                if (reply.Any(l => l.StartsWith("Save failed", StringComparison.Ordinal)))
                {
                    if (!force) return false;
                }
                else
                {
                    await Task.WhenAny(Exited, Task.Delay(TimeSpan.FromSeconds(60)));
                }
            }
            catch (UserError) { }
        }
        await End();
        return true;
    }

    /// <summary>Ends the process: SIGTERM first, then hard.</summary>
    public async Task End()
    {
        if (!Running) return;
        if (!OperatingSystem.IsWindows())
        {
            SendSignal(_process.Id, 15);
            await Task.WhenAny(Exited, Task.Delay(TimeSpan.FromSeconds(15)));
        }
        try { if (Running) _process.Kill(true); }
        catch (InvalidOperationException) { }
        await Exited;
    }

    /// <summary>Memory and CPU share since the last call.</summary>
    public (long Bytes, double Cpu) Usage()
    {
        _process.Refresh();
        var now = (Cpu: _process.TotalProcessorTime, At: DateTime.UtcNow);
        var from = _last.At == default ? (Cpu: TimeSpan.Zero, At: StartedAt.ToUniversalTime()) : _last;
        _last = now;
        double share = (now.Cpu - from.Cpu) / (now.At - from.At) / Environment.ProcessorCount * 100;
        return (_process.WorkingSet64, Math.Clamp(share, 0, 100));
    }
}
