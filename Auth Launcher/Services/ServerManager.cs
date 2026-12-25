using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace SptAuth.Services;

/// <summary>Поднимает SPT.Server.exe в фоне и ждёт, пока он ответит на ping.</summary>
public sealed partial class ServerManager
{
    private const int TailSize = 8;

    private Process? _process;
    private StreamWriter? _log;
    private readonly Queue<string> _tail = new(); // последние строки консоли сервера для окна ошибки

    /// <summary>true, если сервер запустили мы (значит, нам его и гасить).</summary>
    public bool StartedByUs => _process is { HasExited: false };

    private static bool IsRunning(string expected)
    {
        var matches=Process.GetProcessesByName(ModManager.ProcessName(expected));
        try
        {
            foreach(var process in matches)
                try
                {
                    if(string.Equals(process.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))return true;
                }
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
            return false;
        }
        finally{foreach(var process in matches)process.Dispose();}
    }

    public async Task EnsureRunningAsync(SptApi api, string serverExe, IProgress<string> progress,
        CancellationToken ct = default)
    {
        serverExe=Path.GetFullPath(serverExe);
        if(!File.Exists(serverExe))throw new FileNotFoundException(Loc.F("errServerNotFound",serverExe));
        ServerPorts.VerifyOwner(api.Address,serverExe);
        if (await api.PingAsync())
        {
            progress.Report(Loc.T("serverAlreadyRunning"));
            return;
        }

        if(api.PendingFingerprint!=null) throw new IOException(Loc.Message("Certificate verification failed."));
        if(_process is { HasExited:true })Release();
        ServerPorts.VerifyConfiguration(serverExe,api.Address);
        var alreadyBooting = IsRunning(serverExe);

        if (!alreadyBooting)
        {
            if (!File.Exists(serverExe))
                throw new FileNotFoundException(Loc.F("errServerNotFound", serverExe));

            Start(serverExe, progress);
        }
        else
        {
            progress.Report(Loc.T("serverBooting"));
        }

        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            if (_process is { HasExited: true })
                throw new InvalidOperationException(
                    Loc.F("errServerCrashed", _process.ExitCode, Settings.ServerLogPath) + TailText());

            if (await api.PingAsync()){ServerPorts.VerifyOwner(api.Address,serverExe);return;}
            if(api.PendingFingerprint!=null) throw new IOException(Loc.Message("Certificate verification failed."));

            // ждали чужой «висящий» сервер, а он закрылся — запускаем свой, а не ждём впустую
            if (_process is null && !IsRunning(serverExe) && File.Exists(serverExe))
            {
                alreadyBooting = false;
                Start(serverExe, progress);
            }

            await Task.Delay(1000, ct);
        }

        var pingError = api.LastPingError is null ? "" : "\n\n" + Loc.F("lastPingError", api.LastPingError);

        // сервер висел в фоне ещё до нас и так и не ответил — скорее всего, завис с прошлого раза
        if (alreadyBooting)
            throw new TimeoutException(Loc.F("errServerStuck", Path.GetFileName(serverExe)) + pingError);

        throw new TimeoutException(Loc.F("errServerTimeout", Settings.ServerLogPath) + pingError + TailText());
    }

    private string TailText()
    {
        lock (_tail)
        {
            if (_tail.Count == 0) return "";
            return "\n\n" + Loc.T("serverOutputTail") + "\n" + string.Join("\n", _tail);
        }
    }

    private void Start(string serverExe, IProgress<string> progress)
    {
        Release();
        if (SelfUpdate.Unfinished(Path.GetDirectoryName(serverExe)!))
            throw new IOException(Loc.Message("An SPT AUTH update is not finished, the server does not start. Close SPT AUTH and open it again. The previous files are in SptAuth-update\\backup. If that does not help: close SPT AUTH, copy the contents of its newest subfolder over the game folder and only then delete SptAuth-update\\journal.json."));
        LinuxGame.MakeExecutable(serverExe);
        lock (_tail) _tail.Clear();
        _log = new StreamWriter(Settings.ServerLogPath, append: false, Encoding.UTF8) { AutoFlush = true };

        var psi = new ProcessStartInfo(serverExe)
        {
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        PrepareSaveChannel(psi);
        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        void OnLine(object? _, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            var line = AnsiRegex().Replace(e.Data, "");
            WriteLog(line);
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (_tail)
            {
                _tail.Enqueue(line.Length > 200 ? line[..200] + "…" : line);
                while (_tail.Count > TailSize) _tail.Dequeue();
            }
            progress.Report(line);
        }

        _process.OutputDataReceived += OnLine;
        _process.ErrorDataReceived += OnLine;
        try
        {
            if(!_process.Start())throw new IOException(Loc.Message("Unable to start SPT server"));
        }
        catch { Release(); throw; }
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        progress.Report(Loc.T("startingServer"));
    }

    /// <param name="gamePath">Game folder of this launcher: only its EFT process blocks the shutdown.</param>
    public async Task StopAsync(string gamePath)
    {
        var p=_process;
        if(p==null) return;
        if (!p.HasExited)
        {
            if (ModManager.GameRunning(gamePath)) throw new InvalidOperationException(Loc.T("exitGameRunning"));
            if (HasSaveChannel)
            {
                // SPT AUTH server mod: save and graceful shutdown in one step
                await StopThroughChannel(p,30000);
                WriteLog("[launcher] server stopped gracefully (SPT AUTH server mod)");
            }
            else
            {
                await ConfirmServerSave();
                if (ModManager.GameRunning(gamePath)) throw new InvalidOperationException(Loc.T("exitGameRunning"));
                if(!await Task.Run(()=>TrySoftStop(p,10000)) && !p.HasExited)
                    throw new IOException(Loc.Message("Server did not stop within 10 seconds. Forced shutdown was cancelled to protect saved data."));
                WriteLog("[launcher] server stopped gracefully (Ctrl+C)");
            }
        }
        Release();
    }

    private void Release()
    {
        EndSaveChannel();
        _process?.Dispose();
        _process=null;
        var log=_log;
        _log=null;
        if(log!=null) lock(log) log.Dispose();
    }

    private void WriteLog(string line)
    {
        try
        {
            if (_log is { } log) lock (log) log.WriteLine(line);
        }
        catch
        {
            // лог не критичен
        }
    }

    /// <summary>
    /// Шлёт серверу Ctrl+C в его (скрытую) консоль и ждёт, пока он закроется сам.
    /// У лаунчера своей консоли нет, поэтому ненадолго цепляемся к консоли сервера.
    /// </summary>
    private static bool TrySoftStop(Process p, int timeoutMs)
    {
        if (!OperatingSystem.IsWindows()) return LinuxGame.Terminate(p) && p.WaitForExit(timeoutMs);
        if (GetConsoleWindow() != IntPtr.Zero) return false; // у нас самих есть консоль (запуск из терминала) — не трогаем

        var ignoring = false;
        try
        {
            if (!AttachConsole((uint)p.Id)) return false;
            try
            {
                // сами Ctrl+C игнорируем, иначе он прибьёт и лаунчер
                ignoring = SetConsoleCtrlHandler(IntPtr.Zero, true);
                if (!GenerateConsoleCtrlEvent(CtrlCEvent, 0)) return false;
            }
            finally
            {
                FreeConsole();
            }
            return p.WaitForExit(timeoutMs);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (ignoring) SetConsoleCtrlHandler(IntPtr.Zero, false);
        }
    }

    private const uint CtrlCEvent = 0;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiRegex();
}
