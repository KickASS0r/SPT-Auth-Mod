using System.IO.Pipes;
using System.Text;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Answers the SPT AUTH launcher of the same folder (see HostLink): it asks for a short stop while it replaces a profile.
/// The player confirmed that in the launcher. The server starts again on request or when the launcher is gone.
/// </summary>
public partial class MainWindow
{
    private volatile CancellationTokenSource _linkMoved = new();

    /// <summary>The server path was changed: the launcher of the new folder asks under another name.</summary>
    private void MoveLink()
    {
        var before = _linkMoved;
        _linkMoved = new CancellationTokenSource();
        before.Cancel();
    }

    private async Task AnswerLauncher()
    {
        while (true)
        {
            var moved = _linkMoved; // read before the path, see MoveLink
            try
            {
                using var pipe = new NamedPipeServerStream(HostLink.PipeName(_settings.ServerExePath), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(moved.Token);
                await ServeLauncher(pipe);
            }
            catch (OperationCanceledException) { } // another server folder: listen under its name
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
        if (await InRaid() is not false and var raid) return raid == true ? "raid" : "busy"; // no answer: somebody may be in a raid
        if (_state != State.Running || _busy || _restarting || _restoring || BackupBusy) return "busy"; // changed while asking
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
