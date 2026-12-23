using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Answers the SPT AUTH launcher of the same folder (see HostLink): it asks for a short stop while it replaces a profile.
/// The player confirmed that in the launcher. The server starts again on request or when the launcher is gone.
/// </summary>
public partial class MainWindow
{
    private void WireLauncherLink()
    {
        Opened += (_, _) => _ = Task.Run(AnswerLauncher);
    }

    private async Task AnswerLauncher()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(HostLink.PipeName(_settings.ServerExePath), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                await ServeLauncher(pipe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // a second host for the same server, or the launcher went away: try again later
                await Task.Delay(2000);
            }
        }
    }

    private async Task ServeLauncher(NamedPipeServerStream pipe)
    {
        bool stopped = false;
        try
        {
            using var reader = new StreamReader(pipe, Encoding.ASCII, false, 256, leaveOpen: true);
            using var writer = new StreamWriter(pipe, Encoding.ASCII, 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            while (await reader.ReadLineAsync() is { } word)
            {
                string answer = "failed";
                if (word == "stop" && !stopped)
                {
                    answer = await Dispatcher.UIThread.InvokeAsync(StopForLauncher);
                    stopped = answer == "stopped";
                }
                else if (word == "start" && stopped)
                {
                    stopped = false;
                    answer = await Dispatcher.UIThread.InvokeAsync(StartForLauncher);
                }
                await writer.WriteLineAsync(answer);
            }
        }
        catch (IOException) { }
        finally
        {
            if (stopped) await Dispatcher.UIThread.InvokeAsync(StartForLauncher);
        }
    }

    private async Task<string> StopForLauncher()
    {
        if (!_server.Running) return "foreign"; // started by another program, not ours to stop
        if (_state != State.Running || _busy || _restarting || _restoring || BackupBusy || ForcedStop) return "busy";
        if (await Query("players --json", "players") is { ValueKind: JsonValueKind.Array } players
            && players.EnumerateArray().Any(p => p.TryGetProperty("state", out var s) && s.GetString() == "raid")) return "raid";
        HostLine(Text.T("launcherStop"), LineKind.Host);
        return await StopServer() ? "stopped" : "failed";
    }

    private async Task<string> StartForLauncher()
    {
        // the exit of the old process is handled a moment after it is gone
        for (int i = 0; i < 50 && _state == State.Stopping; i++) await Task.Delay(100);
        if (!_server.Running) StartServer();
        return _server.Running ? "started" : "failed";
    }
}
