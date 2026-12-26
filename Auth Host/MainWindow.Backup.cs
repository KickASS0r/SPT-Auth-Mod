using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>Backups: by button, daily, and the way back. The work itself is in <see cref="Backup"/>.</summary>
public partial class MainWindow
{
    private const BackupParts BaseParts = BackupParts.Profiles | BackupParts.Mods | BackupParts.Settings;
    private readonly DateTime _openedAt = DateTime.Now;
    private CancellationTokenSource? _backupRun;
    private bool _restoring;
    private DateTime _backupRetryAt;
    private int _backupsEpoch;

    private bool BackupBusy => _backupRun != null || _restoring;

    private string BackupFolder => _settings.BackupFolder is { Length: > 0 } chosen ? chosen : Path.Combine(Backup.RootOf(RuntimeFolder), "SptAuth-Backups");

    private void WireBackup()
    {
        BackupButton.Click += (_, _) => ShowBackups();
        BackupNowButton.Click += async (_, _) => { SaveBackupSettings(); await RunBackup(Backup.Manual, SelectedParts); };
        BackupCancelButton.Click += (_, _) => _backupRun?.Cancel();
        BackupBrowseButton.Click += async (_, _) => await ChooseBackupFolder();
        BackupOpenButton.Click += (_, _) => Open(BackupFolder);
        BackupClientBox.Click += (_, _) => SaveBackupSettings();
        BackupDailyBox.Click += (_, _) => SaveBackupSettings();
        BackupTimeBox.LostFocus += (_, _) => SaveBackupSettings();
        BackupKeepBox.LostFocus += (_, _) => SaveBackupSettings();
        CloseBackupButton.Click += (_, _) => { SaveBackupSettings(); HideModal(); };
    }

    private void LocalizeBackup()
    {
        BackupButton.Content = BackupTitle.Text = Text.T("bakTitle");
        BackupInfoText.Text = Text.T("bakInfo");
        BackupFolderLabel.Text = Text.T("bakFolder");
        BackupBrowseButton.Content = Text.T("browse");
        BackupOpenButton.Content = Text.T("bakOpen");
        BackupClientBox.Content = Text.T("bakClientMods");
        BackupDailyBox.Content = Text.T("bakDaily");
        BackupKeepLabel.Text = Text.T("bakKeep");
        BackupNowButton.Content = Text.T("bakNow");
        BackupCancelButton.Content = Text.T("cancel");
        CloseBackupButton.Content = Text.T("close");
    }

    private BackupParts SelectedParts => BaseParts | (_settings.BackupClientMods ? BackupParts.ClientMods : 0);

    private void ShowBackups()
    {
        if (DialogOpen) return;
        BackupFolderBox.Text = BackupFolder;
        BackupClientBox.IsChecked = _settings.BackupClientMods;
        BackupDailyBox.IsChecked = _settings.BackupDaily;
        BackupTimeBox.Text = _settings.BackupTime;
        BackupKeepBox.Text = _settings.BackupKeep.ToString();
        if (!BackupBusy) BackupStatus.Text = "";
        ShowPanel(BackupPanel);
        UpdateBackupButtons();
        _ = LoadBackups();
        _ = ShowClientSize();
    }

    private async Task ShowClientSize()
    {
        var runtime = RuntimeFolder;
        try
        {
            long size = await Task.Run(() => Backup.Size(runtime, BackupParts.ClientMods));
            BackupClientBox.Content = Text.T("bakClientMods") + (size > 0 ? $"  ({Backup.FormatSize(size)})" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void SaveBackupSettings()
    {
        _settings.BackupClientMods = BackupClientBox.IsChecked == true;
        if (int.TryParse(BackupKeepBox.Text?.Trim(), out var keep)) _settings.BackupKeep = Math.Clamp(keep, 1, 365);
        BackupKeepBox.Text = _settings.BackupKeep.ToString();
        if (TryParseTime(BackupTimeBox.Text, out var time))
        {
            var text = $"{(int)time.TotalHours:00}:{time.Minutes:00}";
            // a new time starts counting from now, it must not trigger a backup on the spot
            if (text != _settings.BackupTime) _settings.BackupLastAuto = DateTime.Now;
            _settings.BackupTime = text;
        }
        else BackupStatus.Text = Text.F("schedBadTime", BackupTimeBox.Text);
        bool daily = BackupDailyBox.IsChecked == true;
        if (daily && !_settings.BackupDaily) _settings.BackupLastAuto = DateTime.Now;
        _settings.BackupDaily = daily;
        _settings.Save();
    }

    private async Task ChooseBackupFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Text.T("bakFolder") });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        _settings.BackupFolder = path;
        _settings.Save();
        BackupFolderBox.Text = path;
        await LoadBackups();
    }

    private void UpdateBackupButtons()
    {
        BackupNowButton.IsEnabled = BackupBrowseButton.IsEnabled = !BackupBusy;
        BackupCancelButton.IsVisible = _backupRun != null;
        BackupProgress.IsVisible = BackupBusy;
        BackupList.IsEnabled = !BackupBusy;
    }

    private async Task LoadBackups()
    {
        int epoch = ++_backupsEpoch;
        var folder = BackupFolder;
        List<BackupInfo> list;
        try { list = await Task.Run(() => Backup.List(folder)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            list = [];
            BackupStatus.Text = ex.Message;
        }
        if (epoch != _backupsEpoch) return;
        BackupList.Children.Clear();
        var root = Backup.RootOf(RuntimeFolder);
        foreach (var backup in list) BackupList.Children.Add(BackupRow(backup, root));
        if (list.Count == 0)
            BackupList.Children.Add(new TextBlock { Text = Text.T("bakNone"), Foreground = AppTheme.Brush("Muted"), Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap });
    }

    private Control BackupRow(BackupInfo backup, string root)
    {
        var m = backup.Manifest;
        string kind = Text.T(m.Kind switch { Backup.Auto => "bakKindAuto", Backup.BeforeRestore => "bakKindBefore", _ => "bakKindManual" });
        var detail = $"{kind}  ·  SPT {m.SptVersion}  ·  " + string.Join(", ", Enum.GetValues<BackupParts>().Where(p => p != 0 && m.Parts.HasFlag(p)).Select(PartName))
            + (m.Skipped.Count > 0 ? "  ·  " + Text.F("bakSkipped", m.Skipped.Count) : "")
            + (m.Root.Equals(root, StringComparison.OrdinalIgnoreCase) ? "" : "  ·  " + Text.F("bakFrom", m.Root));
        var restore = SmallButton(Text.T("bakRestore"));
        restore.VerticalAlignment = VerticalAlignment.Center;
        restore.Click += async (_, _) => await RestoreBackup(backup);
        var size = new TextBlock { Text = Backup.FormatSize(backup.Size), Foreground = AppTheme.Brush("Accent"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var texts = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = m.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy  HH:mm:ss"), FontSize = 15, Foreground = AppTheme.Brush("Heading") },
                new TextBlock { Text = detail, FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap },
            },
        };
        ToolTip.SetTip(texts, Path.GetFileName(backup.File));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,90,Auto"), ColumnSpacing = 14, Margin = new Thickness(18, 9) };
        Grid.SetColumn(size, 1);
        Grid.SetColumn(restore, 2);
        grid.Children.AddRange([texts, size, restore]);
        return new Border { Child = grid, BorderBrush = AppTheme.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private static string PartName(BackupParts part) => Text.T(part switch
    {
        BackupParts.Profiles => "bakPartProfiles",
        BackupParts.Mods => "bakPartMods",
        BackupParts.Settings => "bakPartSettings",
        _ => "bakPartClient",
    });

    private Progress<(long Done, long Total)> BackupMeter(string label)
    {
        var shown = DateTime.MinValue;
        return new Progress<(long Done, long Total)>(p =>
        {
            if (!BackupBusy || p.Done < p.Total && DateTime.Now - shown < TimeSpan.FromMilliseconds(100)) return;
            shown = DateTime.Now;
            BackupProgress.Value = p.Total == 0 ? 1 : (double)p.Done / p.Total;
            // everything is packed: what is left is reading the archive back
            BackupStatus.Text = p.Done >= p.Total ? Text.T("bakChecking") : $"{label}  {Backup.FormatSize(p.Done)} / {Backup.FormatSize(p.Total)}";
        });
    }

    /// <summary>One backup; the server may keep running (it saves first). Null when it failed or was cancelled.</summary>
    private async Task<BackupInfo?> RunBackup(string kind, BackupParts parts)
    {
        // an update replaces server mods right now, a copy would mix old and new files
        if (_backupRun != null || _updating || _restoring && kind != Backup.BeforeRestore) return null;
        using var run = _backupRun = new CancellationTokenSource();
        UpdateBackupButtons();
        BackupProgress.Value = 0;
        BackupStatus.Text = Text.T("bakRunning");
        var folder = BackupFolder;
        var runtime = RuntimeFolder;
        string result;
        try
        {
            if (_state == State.Running && _server.Running && !_modsOff && ServerProcess.HasConsoleMod(_settings.ServerExePath)
                && (await Ask("save", 60))?.Contains("saved", StringComparison.OrdinalIgnoreCase) != true)
                HostLine(Text.T("bakNotSaved"), LineKind.Warning);
            var progress = BackupMeter(Text.T("bakRunning"));
            var version = VersionText.Text ?? "";
            var info = await Task.Run(() => Backup.Create(runtime, folder, parts, kind, version, progress, run.Token));
            result = Text.F("bakDone", Path.GetFileName(info.File), Backup.FormatSize(info.Size), info.Manifest.Files.Count);
            HostLine(result, LineKind.Host);
            if (info.Manifest.Skipped.Count > 0)
            {
                HostLine(Text.F("bakSkipped", info.Manifest.Skipped.Count) + ":\n" + string.Join("\n", info.Manifest.Skipped.Take(10)), LineKind.Warning);
                result += "  ·  " + Text.F("bakSkipped", info.Manifest.Skipped.Count);
            }
            if (kind == Backup.Auto)
                try { await Task.Run(() => Backup.Prune(folder, runtime, _settings.BackupKeep)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { HostLine(ex.Message, LineKind.Warning); }
            BackupStatus.Text = result;
            return info;
        }
        catch (OperationCanceledException)
        {
            BackupStatus.Text = Text.T("bakCancelled");
            HostLine(Text.T("bakCancelled"), LineKind.Host);
        }
        catch (Exception ex)
        {
            BackupStatus.Text = Text.F("bakFailed", ex.Message);
            HostLine(BackupStatus.Text, LineKind.Error);
            if (kind == Backup.Auto) Notify(Text.T("bakTitle"), BackupStatus.Text, problem: true);
        }
        finally
        {
            _backupRun = null;
            UpdateBackupButtons();
            if (BackupPanel.IsVisible) _ = LoadBackups();
        }
        return null;
    }

    /// <summary>Called every second. A time missed while the PC was off is made up for when the host runs again.</summary>
    private void CheckBackupSchedule()
    {
        if (!_settings.BackupDaily || BackupBusy || _updating || _restarting || _state is State.Starting or State.Stopping || DateTime.Now < _backupRetryAt
            || DateTime.Now - _openedAt < TimeSpan.FromSeconds(30) || !TryParseTime(_settings.BackupTime, out var time)) return;
        var due = DateTime.Today + time;
        if (due > DateTime.Now) due = due.AddDays(-1);
        if (_settings.BackupLastAuto is { } last && last >= due) return;
        // a failed one (drive missing) is tried again after an hour, not every second
        _backupRetryAt = DateTime.Now.AddHours(1);
        _ = Run();

        async Task Run()
        {
            if (await RunBackup(Backup.Auto, SelectedParts) == null) return;
            _settings.BackupLastAuto = DateTime.Now;
            _backupRetryAt = default;
            _settings.Save();
        }
    }

    // ---------- restore ----------

    private async Task RestoreBackup(BackupInfo backup)
    {
        if (BackupBusy || _busy) return;
        var m = backup.Manifest;
        var runtime = RuntimeFolder;
        var version = Backup.SptVersion(runtime);
        bool otherVersion = m.SptVersion != version;
        var boxes = new Dictionary<BackupParts, CheckBox>();
        foreach (var part in Enum.GetValues<BackupParts>().Where(p => p != 0 && m.Parts.HasFlag(p)))
            // settings and mods of another SPT version would stop the server from working
            boxes[part] = new CheckBox { Content = PartName(part), IsChecked = part == BackupParts.Profiles || !otherVersion && part != BackupParts.ClientMods };
        var text = Text.F("bakAskText", m.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"))
            + (otherVersion ? "\n\n" + Text.F("bakOtherSpt", m.SptVersion, version) : "")
            + (_server.Running ? "\n\n" + Text.T("bakStopsServer") : "");
        var answer = Confirm(Text.T("bakAsk"), text, Text.T("bakRestoreYes"));
        ConfirmOptions.Children.AddRange(boxes.Values);
        ConfirmOptions.IsVisible = true;
        if (!await answer) return;
        var parts = boxes.Where(b => b.Value.IsChecked == true).Aggregate(BackupParts.None, (all, b) => all | b.Key);
        if (parts == 0) { BackupStatus.Text = Text.T("bakNothingChosen"); return; }

        // the question was open for a while: the daily backup may have started
        if (BackupBusy || _busy || _updating) { BackupStatus.Text = Text.T("updBusy"); return; }

        // from here on no other backup starts, also not while the server stops
        _restoring = true;
        UpdateBackupButtons();
        try
        {
            if (_server.Running && !await StopServer()) return;
            CheckSetup();
            if (_state == State.Foreign) { BackupStatus.Text = Text.T("foreignHint"); return; }
            if ((parts & (BackupParts.ClientMods | BackupParts.Settings)) != 0 && Headless.GameProcesses(Backup.RootOf(runtime)).Count > 0)
            {
                BackupStatus.Text = Text.T("bakGameRuns");
                return;
            }
            _busy = true;
            // first what an earlier restore left behind, so that the safety copy holds the real state
            if (await Task.Run(() => Backup.Recover(runtime))) Recovered();
            // the way back from the way back: exactly what is replaced now
            var safety = await RunBackup(Backup.BeforeRestore, parts);
            if (safety == null) return;
            if (safety.Manifest.Skipped.Count > 0) throw new IOException(Text.F("bakSafetyIncomplete", safety.Manifest.Skipped[0]));
            var progress = BackupMeter(Text.T("bakRestoring"));
            var program = typeof(MainWindow).Assembly.GetName().Version!;
            var kept = await Task.Run(() => Backup.Restore(backup, runtime, parts, program, progress));
            if (parts.HasFlag(BackupParts.Settings))
            {
                ReloadSettings();
            }
            // an older config.json may leave the registration open again: ask again
            _settings.InvitationHintShown = false;
            _settings.Save();
            var done = Text.F("bakRestored", m.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"), Path.GetFileName(safety.File));
            HostLine(done, LineKind.Host);
            BackupStatus.Text = done;
            if (kept.Count > 0)
            {
                HostLine(Text.F("bakKeptMods", string.Join(", ", kept)), LineKind.Host);
                BackupStatus.Text += " " + Text.F("bakKeptMods", string.Join(", ", kept));
            }
            if (parts.HasFlag(BackupParts.Mods) && OlderMods() is { } old)
            {
                BackupStatus.Text += "\n" + old;
                HostLine(old, LineKind.Warning);
            }
        }
        catch (Exception ex)
        {
            BackupStatus.Text = Text.F("bakRestoreFailed", ex.Message);
            HostLine(BackupStatus.Text, LineKind.Error);
        }
        finally
        {
            _restoring = _busy = false;
            UpdateBackupButtons();
            CheckSetup();
        }
    }

    /// <summary>The settings of the host can be part of it: those in memory may come from the restore that was taken back.</summary>
    private void Recovered()
    {
        ReloadSettings(all: true);
        CheckSetup();
        HostLine(Text.T("bakRecovered"), LineKind.Warning);
    }

    private void ReloadSettings(bool all = false)
    {
        _settings.Reload(all);
        MoveLink();
        ReportSettings();
        Text.Apply(_settings.EffectiveLanguage);
        AppTheme.Apply(_settings.EffectiveTheme);
        Localize();
    }

    /// <summary>A restore that was cut off is finished or undone before anything starts.</summary>
    private void RecoverRestore()
    {
        try
        {
            if (_state != State.Foreign && Backup.Recover(RuntimeFolder)) Recovered();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HostLine(Text.F("bakRestoreFailed", ex.Message), LineKind.Error);
        }
    }
}
