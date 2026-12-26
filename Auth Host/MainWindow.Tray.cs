using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Microsoft.Win32;

namespace SptAuth.Host;

/// <summary>
/// Icon in the notification area (Avalonia TrayIcon, no Windows Forms) and the start with Windows.
/// With "keep running in the notification area", closing the window while the server runs only hides the window;
/// "Exit" in the icon menu takes the normal path (confirm, save, stop, close).
/// The start with Windows is a value under HKCU\...\Run that starts the host with --autostart: hidden, server started.
/// </summary>
public partial class MainWindow
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private TrayIcon? _tray;
    private NativeMenuItem? _trayOpen, _trayStart, _trayStop, _traySic, _trayExit, _trayUpdate;
    private string _trayStatus = "";
    private bool _exitRequested, _trayHintShown;

    /// <summary>Started by Windows (Run key): hide the window and start the server.</summary>
    private static bool AutoStarted => Environment.GetCommandLineArgs().Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));

    private void WireTray()
    {
        try
        {
            _trayOpen = new NativeMenuItem();
            _trayOpen.Click += (_, _) => ShowFromTray();
            _trayStart = new NativeMenuItem();
            _trayStart.Click += async (_, _) => await StartByUser();
            _trayStop = new NativeMenuItem();
            _trayStop.Click += async (_, _) =>
            {
                ShowFromTray();
                if (ForcedStop || await Confirm(Text.T("confirmStop"), Text.T("confirmStopText"), Text.T("yesStop"))) await StopServer();
            };
            _trayUpdate = new NativeMenuItem { IsVisible = false };
            _trayUpdate.Click += (_, _) => OpenFoundUpdate();
            _traySic = new NativeMenuItem();
            _traySic.Click += (_, _) => OpenSic();
            _trayExit = new NativeMenuItem();
            _trayExit.Click += (_, _) => ExitFromTray();
            var menu = new NativeMenu();
            menu.Add(_trayOpen);
            menu.Add(_trayUpdate);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(_trayStart);
            menu.Add(_trayStop);
            menu.Add(_traySic);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(_trayExit);

            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SPT.Auth.Host/assets/icon.ico"))),
                ToolTipText = "SPT AUTH Host",
                Menu = menu,
                IsVisible = true,
            };
            _tray.Clicked += (_, _) => ShowFromTray();
            TrayIcon.SetIcons(Application.Current!, [_tray]);
        }
        catch (Exception ex)
        {
            _tray = null;
            HostLine("Tray: " + ex.Message, LineKind.Warning);
        }
    }

    private void LocalizeTray()
    {
        if (_tray is null) return;
        _trayOpen!.Header = Text.T("trayOpen");
        _trayStart!.Header = Text.T("start");
        _trayStop!.Header = Text.T("stop");
        _traySic!.Header = "SIC";
        _trayExit!.Header = Text.T("trayExit");
        UpdateTray(_trayStatus);
    }

    /// <summary>Menu entries and tooltip follow the server state.</summary>
    private void UpdateTray(string status)
    {
        _trayStatus = status;
        if (_tray is null) return;
        // the message about an update is gone after some seconds, this stays until it is installed
        var update = _foundUpdate is { } found ? Text.T("updTitle") + ": " + found : null;
        _tray.ToolTipText = string.Join("\n", new[] { "SPT AUTH Host" + (status == "" ? "" : " · " + status), update }.OfType<string>());
        _trayUpdate!.Header = update ?? "";
        _trayUpdate.IsVisible = update != null;
        _trayStart!.IsEnabled = StartButton.IsEnabled;
        _trayStop!.IsEnabled = StopButton.IsEnabled;
        _traySic!.IsEnabled = SicButton.IsEnabled;
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Hides the window instead of closing it, while the server keeps running. False: close normally.</summary>
    private bool HideToTray()
    {
        if (_tray is null || _exitRequested || !_settings.CloseToTray || !_server.Running) return false;
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            Toast.Show(Text.T("trayHintTitle"), Text.T("trayHintText"), onClick: ShowFromTray);
        }
        return true;
    }

    /// <summary>
    /// While the server saves, Windows shows this reason and waits. Without one, or without a visible window, it ends the
    /// program after a few seconds. Null: done.
    /// </summary>
    private void HoldShutdown(string? reason)
    {
        if (!IsVisible && reason != null) ShowFromTray();
        if (TryGetPlatformHandle()?.Handle is not { } window || window == IntPtr.Zero) return;
        if (reason != null) ShutdownBlockReasonCreate(window, reason);
        else ShutdownBlockReasonDestroy(window);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr window);

    private void ExitFromTray()
    {
        _exitRequested = true;
        ShowFromTray();
        Close();
        // the confirm dialog may be cancelled: the next close of the window hides it again
        _exitRequested = false;
    }

    private void RemoveTray()
    {
        if (_tray is null) return;
        _tray.IsVisible = false;
        _tray.Dispose();
        _tray = null;
    }

    // ---------- start with Windows ----------

    /// <summary>One value per host folder, so two installations do not replace each other.</summary>
    private static string RunValueName =>
        "SPT AUTH Host " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(HostSettings.BaseDir.ToLowerInvariant())))[..8];

    private static string RunCommand => $"\"{Environment.ProcessPath}\" --autostart";

    /// <summary>True when Windows starts this host (the value points at this exe).</summary>
    internal static bool StartsWithWindows()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(RunValueName) as string, RunCommand, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static string? SetStartWithWindows(bool on)
    {
        if (!OperatingSystem.IsWindows()) return "Windows only";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (on) key.SetValue(RunValueName, RunCommand, RegistryValueKind.String);
            else if (key.GetValue(RunValueName) != null) key.DeleteValue(RunValueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
