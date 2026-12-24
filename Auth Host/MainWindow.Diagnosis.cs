using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SptAuth.Host;

/// <summary>Third tab of the mods window: which mods did not load and why, for the server, the game on this PC and headless clients.</summary>
public partial class MainWindow
{
    private bool _diagnosisTab, _diagnosing;
    private int _serverProblems;

    /// <summary>The server runs without any mod (one bad mod switches all of them off): no console, no password protection.</summary>
    private volatile bool _modsOff;
    private volatile bool _startFailed;
    private DateTime _startSuspect;

    private void WireDiagnosis()
    {
        ModsDiagnosisTab.Click += async (_, _) => { _diagnosisTab = true; RenderMods(); await Diagnose(); };
        ModsClientTab.Click += (_, _) => { _diagnosisTab = false; RenderMods(); };
        ModsServerTab.Click += (_, _) => { _diagnosisTab = false; RenderMods(); };
        SupportButton.Click += async (_, _) => await CreateSupportPackage();
    }

    private void LocalizeDiagnosis()
    {
        SupportButton.Content = Text.T("dgPackage");
        UpdateModsButton();
    }

    private void UpdateModsButton()
    {
        ModsButton.Content = Text.T("mods") + (_serverProblems > 0 ? $"  ⚠ {_serverProblems}" : "");
        ModsDiagnosisTab.Content = Text.T("dgTab") + (_serverProblems > 0 ? $"  ⚠ {_serverProblems}" : "");
    }

    private void RenderDiagnosisTab()
    {
        ModsDiagnosisTab.Classes.Set("primary", _diagnosisTab);
        if (_diagnosisTab)
        {
            ModsClientTab.Classes.Set("primary", false);
            ModsServerTab.Classes.Set("primary", false);
        }
        ModsListArea.IsVisible = ModsFolderText.IsVisible = ModsSearchBox.IsVisible = !_diagnosisTab;
        DiagnosisArea.IsVisible = SupportButton.IsVisible = _diagnosisTab;
    }

    private List<HealthReport> AllReports(string runtime, List<(string Name, string Folder)> headless)
    {
        var reports = new List<HealthReport> { Diagnosis.Server(runtime, Text.T("dgServer"), HostSettings.ServerLogPath) };
        if (Diagnosis.Client(Backup.RootOf(runtime), Text.T("dgClient"), headless: false) is { } client) reports.Add(client);
        foreach (var (name, folder) in headless)
            if (Diagnosis.Client(folder, "Headless: " + name, headless: true) is { } report) reports.Add(report);
        return reports;
    }

    private List<(string Name, string Folder)> HeadlessFolders()
    {
        if (!HasFika) return [];
        var profiles = Headless.Profiles(RuntimeFolder);
        return _settings.Headless.Where(h => h.Folder.Length > 0 && Directory.Exists(h.Folder))
            .Select(h => (profiles.FirstOrDefault(p => p.Id == h.ProfileId)?.Name ?? Path.GetFileName(h.Folder), h.Folder)).ToList();
    }

    private async Task Diagnose()
    {
        if (_diagnosing) return;
        _diagnosing = true;
        ModsRefreshButton.IsEnabled = false;
        try
        {
            var runtime = RuntimeFolder;
            var headless = HeadlessFolders();
            var reports = await Task.Run(() => AllReports(runtime, headless));
            _serverProblems = reports[0].Problems;
            UpdateModsButton();
            DiagnosisList.Children.Clear();
            foreach (var report in reports) DiagnosisList.Children.Add(ReportView(report));
        }
        catch (Exception ex)
        {
            DiagnosisList.Children.Clear();
            DiagnosisList.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap });
        }
        finally
        {
            _diagnosing = false;
            ModsRefreshButton.IsEnabled = true;
        }
    }

    private static Control ReportView(HealthReport report)
    {
        int ok = report.Mods.Count(m => m.State == Health.Ok), bad = report.Mods.Count(m => m.State is Health.Failed or Health.Warning);
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 6), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = report.Title, FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Brush("Heading") });
        panel.Children.Add(new TextBlock
        {
            Text = (report.LogTime is { } time ? Text.F("dgStand", time.ToString("dd.MM.yyyy HH:mm")) : Text.T("dgNoLog")) + "  ·  " + Text.F("dgCount", ok, bad),
            FontSize = 12, Foreground = AppTheme.Brush("Muted"),
        });
        if (report.Notice != null)
            panel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#33E5534B")), BorderBrush = new SolidColorBrush(Color.Parse("#E5534B")), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2), Padding = new Thickness(12, 8), Child = new TextBlock { Text = report.Notice, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
            });
        foreach (var mod in report.Mods.Where(m => m.State != Health.Ok)) panel.Children.Add(ModRow(mod));
        var loaded = report.Mods.Where(m => m.State == Health.Ok).ToList();
        if (loaded.Count > 0)
        {
            var names = new TextBlock
            {
                Text = string.Join("\n", loaded.Select(m => $"{m.Name}  {m.Version}")), FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush("Text"),
            };
            panel.Children.Add(new Expander { Header = Text.F("dgLoadedList", loaded.Count), Content = names, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 4) });
        }
        return panel;
    }

    private static Control ModRow(ModHealth mod)
    {
        var dot = new Border
        {
            Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.Parse(mod.State switch { Health.Failed => "#E5534B", Health.Warning => "#C69026", _ => "#6E7681" })),
        };
        var texts = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = $"{mod.Name}  {mod.Version}".TrimEnd(), FontSize = 14, Foreground = AppTheme.Brush("Heading"), TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = mod.Reason, FontSize = 13, Foreground = AppTheme.Brush("Text"), TextWrapping = TextWrapping.Wrap },
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 3) };
        Grid.SetColumn(texts, 1);
        grid.Children.AddRange([dot, texts]);
        return grid;
    }

    // ---------- without being asked ----------

    /// <summary>After "Server ready": names mods that did not load in the console and on the button.</summary>
    private async Task CheckServerMods()
    {
        try
        {
            var runtime = RuntimeFolder;
            var report = await Task.Run(() => Diagnosis.Server(runtime, "", HostSettings.ServerLogPath));
            _serverProblems = report.Problems;
            UpdateModsButton();
            foreach (var mod in report.Mods.Where(m => m.State == Health.Failed)) HostLine(Text.F("dgLine", mod.Name, mod.Reason), LineKind.Warning);
        }
        catch (Exception ex)
        {
            HostLine(ex.Message, LineKind.Warning);
        }
    }

    /// <summary>A headless client ended soon after its start: says what its log shows.</summary>
    private async Task CheckHeadlessMods(HeadlessSetting setting)
    {
        var report = await Task.Run(() => Diagnosis.Client(setting.Folder, "", headless: true));
        if (report == null) return;
        if (report.Notice != null) HeadlessLine(setting, report.Notice, LineKind.Warning);
        foreach (var mod in report.Mods.Where(m => m.State == Health.Failed)) HeadlessLine(setting, Text.F("dgLine", mod.Name, mod.Reason), LineKind.Warning);
    }

    /// <summary>
    /// The message comes from the log. As soon as the server listens, a client could have written it: then the server itself
    /// is asked whether the Authenticator answers.
    /// </summary>
    private async Task CheckAllModsOff()
    {
        if (_modsOff) return;
        var url = SicUrl(RuntimeFolder, out _);
        if (url != null && Diagnosis.IsListening(new Uri(url).Port))
        {
            bool wanted = Protection.Installed(RuntimeFolder) && Protection.Read(RuntimeFolder).Enabled;
            var started = _server.StartedAt;
            if (wanted ? await ProtectionAnswers(url) : await ReadyInTime()) return;
            if (_modsOff || !_server.Running || _server.StartedAt != started) return;
        }
        OnAllModsOff();
    }

    private async Task<bool> ReadyInTime()
    {
        await Task.Delay(Diagnosis.StartFailureGrace);
        return _state != State.Starting;
    }

    private static async Task<bool> ProtectionAnswers(string url)
    {
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await http.GetAsync(url + "authenticator/v1/session");
            return response.StatusCode == HttpStatusCode.Unauthorized; // asked without a sign-in
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return false; }
    }

    /// <summary>
    /// The server goes on without any mod when one of them is for another SPT version. With password protection wanted it would be
    /// open to everyone, and profiles would lose the items of missing mods: it is ended before anybody can sign in.
    /// </summary>
    private void OnAllModsOff()
    {
        if (_modsOff) return;
        _modsOff = true;
        _ = CheckServerMods();
        if (Protection.Installed(RuntimeFolder) && Protection.Read(RuntimeFolder).Enabled)
        {
            _userStop = true;
            _server.Kill();
            HostLine(Text.T("dgAllOffStopped"), LineKind.Error);
            Notice(Text.T("dgAllOffStopped"));
            Notify(Text.T("dgAllOffTitle"), Text.T("dgAllOffStopped"), problem: true);
            return;
        }
        SetState(State.Running);
        HostLine(Text.T("dgAllOff"), LineKind.Error);
        Notice(Text.T("dgAllOff"));
        Notify(Text.T("dgAllOffTitle"), Text.T("dgAllOff"), problem: true);
    }

    /// <summary>The start ended with an exception; the server then waits for a key press that cannot come.</summary>
    private void OnStartFailed()
    {
        if (_startSuspect == _server.StartedAt) return;
        var started = _startSuspect = _server.StartedAt;
        DispatcherTimer.RunOnce(() =>
        {
            if (_startFailed || _state != State.Starting || !_server.Running || _server.StartedAt != started) return;
            _startFailed = true;
            _ = CheckServerMods();
            Notice(Text.T("dgServerFailed"));
            _server.Kill();
        }, Diagnosis.StartFailureGrace);
    }

    // ---------- support package ----------

    private async Task CreateSupportPackage()
    {
        if (!await Confirm(Text.T("dgPackage").TrimEnd('…'), Text.T("dgPackageText"), Text.T("dgPackageYes"))) return;
        SupportButton.IsEnabled = false;
        try
        {
            var runtime = RuntimeFolder;
            var headless = HeadlessFolders();
            var summary = Summary(runtime);
            var file = await Task.Run(() => SupportPackage.Create(runtime, headless.Select(h => h.Folder), summary, AllReports(runtime, headless)));
            HostLine(Text.F("dgPackageDone", file), LineKind.Host);
            ModCopyStatus.Text = Text.F("dgPackageDone", Path.GetFileName(file));
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose();
        }
        catch (Exception ex)
        {
            ModCopyStatus.Text = Text.F("dgPackageFailed", ex.Message);
            HostLine(ModCopyStatus.Text, LineKind.Error);
        }
        finally
        {
            SupportButton.IsEnabled = true;
        }
    }

    private string Summary(string runtime)
    {
        static string Version(string file) => File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "?" : "not found";
        var root = Backup.RootOf(runtime);
        var text = new StringBuilder();
        text.AppendLine("SPT AUTH support package, created " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        text.AppendLine("Tokens, setup codes, keys, profile ids, names and network addresses are removed automatically. Look through it before you pass it on.");
        text.AppendLine();
        text.AppendLine("SPT AUTH Host      " + VersionText.Text);
        text.AppendLine("SPT AUTH Launcher  " + Version(Path.Combine(runtime, "SPT.Auth.Launcher.exe")));
        text.AppendLine("SptAuth.Server     " + Version(Path.Combine(runtime, "user", "mods", "SptAuth.Server", "SptAuth.Server.dll")));
        text.AppendLine("Authenticator      " + Version(Path.Combine(runtime, "user", "mods", "Authenticator", "Authenticator.dll")));
        text.AppendLine("SPT server         " + Version(Path.Combine(runtime, "SPT.Server.exe")));
        text.AppendLine("Game               " + Version(Path.Combine(root, "EscapeFromTarkov.exe")));
        text.AppendLine("Windows            " + RuntimeInformation.OSDescription + "  " + RuntimeInformation.OSArchitecture);
        text.AppendLine(".NET               " + RuntimeInformation.FrameworkDescription);
        text.AppendLine($"Memory             {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0:0.0} GB, {Environment.ProcessorCount} CPU threads");
        text.AppendLine();
        text.AppendLine("Server state       " + _state + (_modsOff ? " (all mods off)" : ""));
        text.AppendLine("Password protection " + (!Protection.Installed(runtime) ? "not installed" : Protection.Read(runtime).Enabled ? "on" : "off"));
        text.AppendLine($"Headless clients   {_settings.Headless.Count}, with server {_settings.HeadlessWithServer}, restart {_settings.HeadlessRestart}");
        text.AppendLine($"Start on open {_settings.StartOnOpen}, restart after crash {_settings.RestartAfterCrash}, daily restart {_settings.DailyRestart} {_settings.DailyRestartTime}, daily backup {_settings.BackupDaily} {_settings.BackupTime}");
        return text.ToString();
    }
}
