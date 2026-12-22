using System.Security.Cryptography;
using System.Text;
using Avalonia;

namespace SptAuth.Host;

internal static class Program
{
    private static Mutex? _mutex;

    /// <summary>Set when a second start asks this window to come to the front.</summary>
    public static EventWaitHandle? ShowRequest { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // one host per folder: two hosts would fight over the same server
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(HostSettings.BaseDir.ToLowerInvariant())))[..16];
        _mutex = new Mutex(true, @"Local\SPT.Auth.Host." + id, out var first);
        if (!first)
        {
            if (OperatingSystem.IsWindows())
            try
            {
                using var other = EventWaitHandle.OpenExisting(@"Local\SPT.Auth.Host.Show." + id);
                other.Set();
            }
            catch
            {
                // the first window is still starting
            }
            return;
        }
        ShowRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SPT.Auth.Host.Show." + id);

        var builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        // like the launcher: no GPU needed, software rendering avoids broken DXVK or drivers
        if (args.Any(a => a.Equals("--software-render", StringComparison.OrdinalIgnoreCase)))
            builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        builder.StartWithClassicDesktopLifetime(args);
        GC.KeepAlive(_mutex);
    }
}
