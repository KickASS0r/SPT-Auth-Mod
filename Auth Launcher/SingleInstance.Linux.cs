using System.IO.Pipes;

namespace SptAuth;

/// <summary>Named events do not exist outside Windows: a locked file marks the running launcher, a pipe wakes it.</summary>
public static partial class SingleInstance
{
    private static FileStream? _lock;

    private static string PipeName => "SPT.Auth.Launcher.Show." + Environment.UserName;

    private static bool TryLock()
    {
        var folder = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = Path.GetTempPath();
        try
        {
            // released by the system when the launcher ends, also after a crash
            _lock = new FileStream(Path.Combine(folder, $"spt-auth-launcher-{Environment.UserName}.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return true; } // no place for the lock: better two launchers than none
    }

    private static void SignalPipe()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { }
    }

    private static async Task ListenPipeAsync(Action onShow)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                onShow();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(5000); }
        }
    }
}
