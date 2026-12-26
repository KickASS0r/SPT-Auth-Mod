using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SptAuth.Shared;

namespace SptAuth.Host;

public partial class MainWindow : Window
{
    private enum State { Stopped, Starting, Running, Stopping, Crashed, Foreign }

    /// <summary>Command names for Tab completion, same as the SptAuth.Server mod.</summary>
    private static readonly string[] CommandNames = ["help", "status", "players", "save", "stop", "msg ", "msg all ", "spt help", "spt ", "history ", "snapshot ", "snapshot all", "rollback ", "accounts", "setupcode ", "logout ", "forceoffline ", "block ", "unblock ", "servicetoken ", "servicetokens", "revoketokens ", "uploads", "uploads on", "uploads off", "uploads approval on", "uploads approval off", "approveupload ", "rejectupload ", "importprofile "];
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(60);

    private readonly HostSettings _settings;
    private readonly ServerProcess _server = new();
    // raw lines from the reader threads; brushes are Avalonia objects and are only made on the UI thread in Flush
    private readonly ConcurrentQueue<(string Text, LineKind Kind, Color? Colour, DateTime Time)> _incoming = new();
    private readonly List<ConsoleLine> _all = [];
    private readonly ObservableCollection<ConsoleLine> _view = [];
    private readonly List<DateTime> _crashes = [];
    private State _state = State.Stopped;
    private int _exitCode;
    private int? _foreignPid;
    private bool _userStop, _closeAllowed, _busy;
    /// <summary>Until then (Environment.TickCount64) an end of the server is the one the user forced, not a crash.</summary>
    private long _forcedEndUntil;
    private int _historyIndex = -1;
    private TaskCompletionSource<bool>? _confirm;

    public MainWindow() : this(HostSettings.Load()) { }

    public MainWindow(HostSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        ConsoleList.ItemsSource = _view;
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?");

        _server.Line += (raw, stderr) =>
        {
            try
            {
                var clean = Ansi.Strip(raw);
                if (TakeReply(clean)) return;
                // the host's own polls of Fika's API: in the log file, not in the console view
                if (clean.EndsWith(" /fika/api/headless", StringComparison.Ordinal)) return;
                // every open launcher reports twice a minute
                if (clean.EndsWith(" /authenticator/v1/presence", StringComparison.Ordinal)) return;
                // one request line per synced file would flood the view; the live sync card shows the progress
                if (!clean.Contains("][", StringComparison.Ordinal) &&
                    (clean.EndsWith(" /sptauth/sync/file", StringComparison.Ordinal) ||
                     clean.EndsWith(" /sptauth/sync/manifest", StringComparison.Ordinal) ||
                     clean.EndsWith(" /sptauth/sync/report", StringComparison.Ordinal))) return;
                var colour = Ansi.Foreground(raw);
                _incoming.Enqueue((clean, Ansi.Classify(clean, colour, stderr), colour, DateTime.Now));
            }
            catch (Exception ex)
            {
                // never let a reader thread take the window (and control of the server) down
                _incoming.Enqueue((raw + "  [" + ex.Message + "]", LineKind.Normal, null, DateTime.Now));
            }
        };
        _server.Exited += (process, code) => Dispatcher.UIThread.Post(() => OnExited(process, code));

        // one faulty line or click must not end the window: the server is a child of it
        Dispatcher.UIThread.UnhandledException += OnUiException;

        WireWindow();
        WireControls();
        WireMods();
        WireDiagnosis();
        WireBackup();
        WireSic();
        WirePlayers();
        WireHeadless();
        WireSync();
        WireCert();
        WireUpdates();
        WireTray();
        WireMonitor();
        HeaderGrid.SizeChanged += (_, _) => FitHeader();
        Localize();
        SetState(State.Stopped);

        var flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        flush.Tick += (_, _) => Flush();
        flush.Start();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => Tick();
        tick.Start();

        // Avalonia raises Opened on every Show(), also when the window comes back from the notification area
        bool opened = false;
        Opened += (_, _) =>
        {
            if (opened)
            {
                CheckSetup();
                return;
            }
            opened = true;
            ReportSettings();
            WatchShowRequests();
            _ = Task.Run(AnswerLauncher);
            ReportUpdate();
            CheckSetup();
            RecoverRestore();
            _ = AfterOpen();
            // started with Windows: straight into the notification area
            if (AutoStarted && _tray != null) Hide();
            _nextUpdateCheck = DateTime.UtcNow;
            _modsMayBeRead = true;
        };
        Closed += (_, _) => RemoveTray();
    }

    // ---------- window ----------

    private void WireWindow()
    {
        TitleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) ToggleMaximize();
            else BeginMoveDrag(e);
        };
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximize();
        CloseButton.Click += (_, _) => Close();
        SettingsButton.Click += (_, _) => ShowSettings();
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && ModalBackdrop.IsVisible)
            {
                if (ConfirmPanel.IsVisible) Answer(false);
                else if (SecretPanel.IsVisible) CloseSecret();
                else if (InvitePanel.IsVisible) CloseDialog();
                else HideModal();
                e.Handled = true;
            }
        };
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>A second start of the host brings this window to the front.</summary>
    private void WatchShowRequests()
    {
        if (Program.ShowRequest is not { } request) return;
        var thread = new Thread(() =>
        {
            while (request.WaitOne())
                Dispatcher.UIThread.Post(() =>
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Show();
                    Activate();
                });
        }) { IsBackground = true, Name = "show request" };
        thread.Start();
    }

    private bool _sessionEnds;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // a restore in the middle of its swap must end first, a backup is only a file that is deleted again
        if (_restoring || _updating) { e.Cancel = true; return; }
        if (_closeAllowed || !_server.Running)
        {
            if (_backupRun is not { } run) return;
            e.Cancel = true;
            run.Cancel();
            while (_backupRun != null) await Task.Delay(100);
            Close();
            return;
        }
        // Windows shuts down or the user signs out: nobody is asked, the server is saved and ended while Windows waits
        // (Avalonia 11 names it ApplicationShutdown, which nothing else here causes; later versions OSShutdown)
        bool sessionEnds = e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (sessionEnds && ForcedStop) return; // without the console mod nothing can be saved
        e.Cancel = true;
        if (sessionEnds)
        {
            if (_sessionEnds) return;
            _sessionEnds = true;
            HoldShutdown(Text.T("stStopping"));
            try
            {
                while (_busy && _server.Running) await Task.Delay(100); // a stop or restart is under way already
                if (!await StopServer()) return;
                _closeAllowed = true;
                Close();
            }
            finally // the user may have called the shutdown off
            {
                _sessionEnds = false;
                HoldShutdown(null);
            }
            return;
        }
        if (HideToTray()) return;
        if (_busy) return;
        if (!ForcedStop && !await Confirm(Text.T("confirmExit"), Text.T("confirmExitText"), Text.T("yesExit"))) return;
        if (await StopServer())
        {
            _closeAllowed = true;
            Close();
        }
    }

    // ---------- controls ----------

    private void WireControls()
    {
        StartButton.Click += async (_, _) => await StartByUser();
        StopButton.Click += async (_, _) =>
        {
            if (ForcedStop || await Confirm(Text.T("confirmStop"), Text.T("confirmStopText"), Text.T("yesStop"))) await StopServer();
        };
        RestartButton.Click += async (_, _) =>
        {
            if (!ForcedStop && !await Confirm(Text.T("confirmRestart"), Text.T("confirmStopText"), Text.T("yesRestart"))) return;
            if (await StopServer()) StartServer();
        };
        SaveButton.Click += (_, _) => SendCommand("save");
        SendButton.Click += (_, _) => SendFromBox();
        CommandBox.KeyDown += OnCommandKey;
        CommandBox.AddHandler(KeyDownEvent, OnCommandTab, RoutingStrategies.Tunnel);

        foreach (var chip in new[] { FilterAll, FilterWarnings, FilterErrors })
            chip.Click += (s, _) =>
            {
                foreach (var other in new[] { FilterAll, FilterWarnings, FilterErrors }) other.IsChecked = other == s;
                Rebuild();
            };
        SearchBox.TextChanged += (_, _) => Rebuild();
        FollowToggle.Click += (_, _) => { if (FollowToggle.IsChecked == true) ScrollToEnd(); };
        ConsoleList.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y > 0) FollowToggle.IsChecked = false;
        }, RoutingStrategies.Tunnel);
        ConsoleList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { await CopyLines(); e.Handled = true; }
        };
        CopyButton.Click += async (_, _) => await CopyLines();
        ClearButton.Click += (_, _) =>
        {
            _all.Clear();
            _view.Clear();
            UpdateCount();
        };

        ConfirmYes.Click += (_, _) => Answer(true);
        ConfirmInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Answer(true); e.Handled = true; }
        };
        ConfirmNo.Click += (_, _) =>
        {
            _answeredNo = true;
            Answer(false);
        };
        SettingsDone.Click += (_, _) => ApplySettings();
        foreach (var (tab, _) in SettingsPages) tab.Click += (_, _) => ShowSettingsPage(tab);
        BrowseButton.Click += async (_, _) => await BrowseServer();
        OpenLogButton.Click += (_, _) => Open(HostSettings.ServerLogPath);
        OpenFolderButton.Click += (_, _) => Open(Path.GetDirectoryName(_settings.ServerExePath)!);
    }

    private void Localize()
    {
        StartButton.Content = Text.T("start");
        StopButton.Content = Text.T("stop");
        RestartButton.Content = Text.T("restart");
        SaveButton.Content = Text.T("save");
        SendButton.Content = Text.T("send");
        FilterAll.Content = Text.T("all");
        FilterWarnings.Content = Text.T("warnings");
        FilterErrors.Content = Text.T("errors");
        SearchBox.Watermark = Text.T("search");
        FollowToggle.Content = Text.T("follow");
        LocalizeMonitor();
        CopyButton.Content = Text.T("copy");
        ClearButton.Content = Text.T("clear");
        CommandBox.Watermark = Text.T("commandHint");
        ConfirmNo.Content = Text.T("cancel");
        SettingsTitle.Text = Text.T("settings");
        GeneralTab.Content = Text.T("tabGeneral");
        ServerTab.Content = Text.T("tabServer");
        SecurityTab.Content = Text.T("tabSecurity");
        UpdatesTab.Content = Text.T("updLabel");
        ServerExeLabel.Text = Text.T("setServerExe");
        BrowseButton.Content = Text.T("browse");
        LanguageLabel.Text = Text.T("setLanguage");
        ThemeLabel.Text = Text.T("setTheme");
        StartOnOpenBox.Content = Text.T("setStartOnOpen");
        RestartBox.Content = Text.T("setRestart");
        OpenLogButton.Content = Text.T("openLog");
        OpenFolderButton.Content = Text.T("openFolder");
        SettingsDone.Content = Text.T("done");
        ToolTip.SetTip(SettingsButton, Text.T("settings"));
        ToolTip.SetTip(MinimizeButton, Text.T("minimize"));
        ToolTip.SetTip(MaximizeButton, Text.T("maximize"));
        ToolTip.SetTip(CloseButton, Text.T("close"));
        NotifyBox.Content = Text.T("setNotify");
        CloseToTrayBox.Content = Text.T("setCloseToTray");
        AutostartBox.Content = Text.T("setAutostart");
        DailyRestartBox.Content = Text.T("setDaily");
        WarnLabel.Text = Text.T("setWarn");
        WarnUnit.Text = Text.T("minutes");
        ProtectionLabel.Text = Text.T("protLabel");
        ProtectionBox.Content = Text.T("setProtection");
        CertLabel.Text = Text.T("certLabel");
        CheckUpdatesBox.Content = Text.T("setCheckUpdates");
        UpdateButton.Content = Text.T("updCheck");
        LocalizeMods();
        LocalizeDiagnosis();
        LocalizeBackup();
        LocalizeSync();
        LocalizePlayers();
        LocalizeHeadless();
        LocalizeTray();
        SetState(_state);
        UpdateCount();
    }

    // ---------- server ----------

    /// <summary>Shows what is missing before anything is started: the server exe or the console mod.</summary>
    private void CheckSetup()
    {
        var exe = _settings.ServerExePath;
        UpdateHeadlessButton();
        if (_server.Running && _runNotice != null) Notice(_runNotice);
        else if (!File.Exists(exe)) Notice(Text.F("errNoServer", exe));
        else if (!ServerProcess.HasConsoleMod(exe)) Notice(Text.T("noMod"));
        else Notice(_server.Running ? null : OldServerWarning());
        if (_state is State.Stopped or State.Foreign or State.Crashed)
        {
            _foreignPid = File.Exists(exe) ? ServerProcess.FindForeign(exe, _server.ProcessId) : null;
            if (_foreignPid != null) SetState(State.Foreign);
            else if (_state == State.Foreign) SetState(State.Stopped);
        }
    }

    private void Notice(string? text)
    {
        NoticeBox.IsVisible = text != null;
        NoticeText.Text = text;
    }

    private void StartServer()
    {
        if (_server.Running || _busy) return;
        if (Services.SelfUpdate.Unfinished(RuntimeFolder))
        {
            HostLine(Text.F("updUnfinished", Path.Combine(GameRoot, Services.SelfUpdate.Folder, "backup")), LineKind.Error);
            return;
        }
        CheckSetup();
        if (_state == State.Foreign)
        {
            HostLine(Text.T("foreignHint"), LineKind.Warning);
            return;
        }
        // a restore that could not be taken back when the host opened (a file was in use): never start on half of it
        if (Backup.Unfinished(RuntimeFolder))
        {
            RecoverRestore();
            if (_state == State.Foreign) return; // the settings from before the restore can name another server
            if (Backup.Unfinished(RuntimeFolder))
            {
                HostLine(Text.T("bakUnfinished"), LineKind.Error);
                return;
            }
        }
        if (!PrepareInstall()) return;
        try
        {
            _userStop = _modsOff = _startFailed = false;
            _forcedEndUntil = 0;
            _server.Start(_settings.ServerExePath);
            HostLine("SPT AUTH Host: " + _settings.ServerExePath, LineKind.Host);
            BeginRun();
            if (OlderMods() is { } older) HostLine(older, LineKind.Warning);
            // a restart that fell due while no server ran is made up for by this start
            ResetSchedule();
            // without the console mod nothing reports "ready": count the server as running at once
            SetState(ServerProcess.HasConsoleMod(_settings.ServerExePath) ? State.Starting : State.Running);
        }
        catch (Exception ex)
        {
            HostLine(ex.Message, LineKind.Error);
            SetState(State.Stopped);
        }
    }

    /// <summary>Long languages, the headless button or a small window: the buttons wrap instead of covering the state.</summary>
    private void FitHeader()
    {
        if (HeaderGrid.Bounds.Width <= 0) return;
        StatusText.Measure(Size.Infinity);
        // the arrow of the monitor stands next to the state
        double state = Math.Max(110, StatusText.DesiredSize.Width + 24);
        StatusText.InvalidateMeasure();
        HeaderButtons.MaxWidth = Math.Max(200, HeaderGrid.Bounds.Width - StatusDot.Width - 12 - state - 12);
    }

    /// <summary>Without the console mod the server can only be killed; <see cref="StopServer"/> then asks and says so itself.</summary>
    private bool ForcedStop => _server.Running && (_modsOff || !ServerProcess.HasConsoleMod(_settings.ServerExePath));

    /// <summary>Saves and stops the server through the mod. True when it is no longer running.</summary>
    private async Task<bool> StopServer()
    {
        if (!_server.Running) return true;
        if (_busy) return false;
        _busy = true;
        try
        {
            if (ForcedStop)
            {
                // the 5.0 server ignores Ctrl+C: without the mod only a forced end is left
                if (!await Confirm(Text.T("confirmStop"), Text.T(_modsOff ? "stopNoMods" : "noMod"), Text.T("forceKill"))) return false;
                if (!_server.Running) // it ended on its own while the question was open: that is what the user wants, no restart
                {
                    _userStop = true;
                    if (_state == State.Crashed) SetState(State.Stopped);
                    return true;
                }
                _userStop = true;
                StopAllHeadless();
                SetState(State.Stopping);
                await ForceEnd();
                return Ended();
            }
            _userStop = true;
            // headless clients first: without a server they only retry the connection
            StopAllHeadless();
            SetState(State.Stopping);
            while (!await _server.StopAsync(StopTimeout))
            {
                var question = Text.F("notRespondingText", (int)StopTimeout.TotalSeconds);
                if (_server.ShutdownWaits is { } waits) question += "\n\n" + Text.F("shutdownWaits", waits);
                if (await Confirm(Text.T("notResponding"), question, Text.T("forceKill"), Text.T("keepWaiting")))
                {
                    await ForceEnd();
                    break;
                }
            }
            // a failed save keeps the server running (the mod says so in the console)
            return Ended();
        }
        finally
        {
            _busy = false;
        }

        async Task ForceEnd()
        {
            // when Windows needs longer to end it, that later end is no crash
            _forcedEndUntil = Environment.TickCount64 + 5 * 60_000;
            if (await _server.KillAsync()) return;
            HostLine(Text.T("killFailed"), LineKind.Error);
            Notify(Text.T("notResponding"), Text.T("killFailed"), problem: true);
        }

        bool Ended()
        {
            if (!_server.Running) return true;
            _userStop = false;
            SetState(State.Running);
            return false;
        }
    }

    private void OnExited(System.Diagnostics.Process process, int code)
    {
        // a restart was faster than this message: it is about the server before
        if (!_server.IsCurrent(process)) return;
        Flush();
        _exitCode = code;
        _server.Release();
        _startFailed = false;
        StopAllHeadless();
        ClearSyncViews();
        if (EndTrial()) return;
        if (_userStop || Environment.TickCount64 < _forcedEndUntil || _closeAllowed)
        {
            SetState(State.Stopped);
            return;
        }
        SetState(State.Crashed);
        if (!_settings.RestartAfterCrash)
        {
            Notify(Text.T("crashTitle"), Text.F("crashText", code), problem: true);
            return;
        }
        _crashes.RemoveAll(t => DateTime.Now - t > TimeSpan.FromMinutes(10));
        _crashes.Add(DateTime.Now);
        if (_crashes.Count > 3)
        {
            HostLine(Text.T("crashGiveUp"), LineKind.Error);
            Notify(Text.T("crashTitle"), Text.T("crashGiveUp"), problem: true);
            return;
        }
        HostLine(Text.F("crashRestart", _crashes.Count), LineKind.Warning);
        Notify(Text.T("crashTitle"), Text.F("crashText", code) + "\n" + Text.F("crashRestart", _crashes.Count), problem: true);
        DispatcherTimer.RunOnce(Again, TimeSpan.FromSeconds(5));

        void Again()
        {
            if (_state != State.Crashed) return;
            // for example a question that is still open: the announced restart follows after it
            if (_busy) DispatcherTimer.RunOnce(Again, TimeSpan.FromSeconds(1));
            else StartServer();
        }
    }

    private void SetState(State state)
    {
        _state = state;
        if (state != State.Running) ForgetAccess();
        var (text, colour) = state switch
        {
            State.Starting => (Text.T("stStarting"), "#C69026"),
            State.Running => (Text.T("stRunning"), "#57AB5A"),
            State.Stopping => (Text.T("stStopping"), "#C69026"),
            State.Crashed => (Text.F("stCrashed", _exitCode), "#E5534B"),
            State.Foreign => (Text.F("stForeign", _foreignPid), "#539BF5"),
            _ => (Text.T("stStopped"), "#6E7681"),
        };
        StatusText.Text = text;
        FitHeader();
        StatusDot.Background = new SolidColorBrush(Color.Parse(colour));
        bool running = _server.Running;
        StartButton.IsEnabled = !running && state is State.Stopped or State.Crashed;
        StopButton.IsEnabled = running && state is State.Starting or State.Running;
        RestartButton.IsEnabled = running && state == State.Running;
        SaveButton.IsEnabled = running && state == State.Running && !_modsOff;
        // the web console answers only while a server runs, ours or one started elsewhere
        SicButton.IsEnabled = state is State.Running or State.Foreign;
        SendButton.IsEnabled = CommandBox.IsEnabled = running && !_modsOff && (state is State.Starting or State.Running);
        PlayersButton.IsEnabled = running && state == State.Running && !_modsOff;
        // a question or a secret in front of the view stays, only the view under it goes
        if (!PlayersButton.IsEnabled)
        {
            if (_underDialog == PlayersPanel) _underDialog = null;
            if (PlayersPanel.IsVisible || InvitePanel.IsVisible) HideModal();
        }
        UpdateTray(text);
        Tick();
    }

    private void Tick()
    {
        SampleUsage();
        PollPlayers();
        _headlessDetail = _server.Running ? HeadlessTick() : "";
        UpdateDetail();
        _ = CheckNotReady();
        _ = CheckProtection();
        CheckInstall();
        if (_server.Running) CheckSchedule();
        else
        {
            // a foreign server that ends frees the start button
            if (_state == State.Foreign && DateTime.Now.Second % 3 == 0) CheckSetup();
        }
        CheckBackupSchedule();
        CheckUpdateSchedule();
        CheckForgeSchedule();
    }

    private string _headlessDetail = "";

    private void UpdateDetail()
    {
        var exe = _settings.ServerExePath;
        if (!_server.Running) DetailText.Text = _state == State.Foreign ? exe + "  ·  " + Text.T("foreignHint") : exe;
        // the open monitor shows all of it, so the path gets the room
        else if (_settings.ShowMonitor) DetailText.Text = exe;
        else
        {
            var up = DateTime.Now - _server.StartedAt;
            string usage = _usage is { } u ? $"  ·  RAM {u.Bytes / GigaByte:0.00} GB  ·  CPU {u.Cpu:0} %" : "";
            // path last: it is the part that may be cut off in a narrow window
            DetailText.Text = $"PID {_server.ProcessId}  ·  " + Text.F("uptime", $"{(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}") + usage + _headlessDetail + ScheduleDetail() + "  ·  " + exe;
        }
    }

    // ---------- commands ----------

    private void SendFromBox()
    {
        var command = CommandBox.Text?.Trim() ?? "";
        if (command.Length == 0) return;
        CommandBox.Text = "";
        _historyIndex = -1;
        _settings.History.Remove(command);
        _settings.History.Add(command);
        _settings.Save();
        if (command.Equals("stop", StringComparison.OrdinalIgnoreCase) || command.Equals("exit", StringComparison.OrdinalIgnoreCase)
            || command.Equals("quit", StringComparison.OrdinalIgnoreCase))
        {
            // the stop from the command line takes the same path as the button
            HostLine("> " + command, LineKind.Command);
            _ = StopServer();
            return;
        }
        if (command.Equals("clear", StringComparison.OrdinalIgnoreCase) || command.Equals("cls", StringComparison.OrdinalIgnoreCase))
        {
            _all.Clear();
            _view.Clear();
            UpdateCount();
            return;
        }
        SendCommand(command);
    }

    private void SendCommand(string command)
    {
        HostLine("> " + command, LineKind.Command);
        if (!_server.Send(command)) HostLine(Text.T("notRunning"), LineKind.Error);
        FollowToggle.IsChecked = true;
    }

    private void OnCommandKey(object? sender, KeyEventArgs e)
    {
        var history = _settings.History;
        switch (e.Key)
        {
            case Key.Enter:
                SendFromBox();
                e.Handled = true;
                break;
            case Key.Up when history.Count > 0:
                _historyIndex = _historyIndex < 0 ? history.Count - 1 : Math.Max(0, _historyIndex - 1);
                SetCommand(history[_historyIndex]);
                e.Handled = true;
                break;
            case Key.Down when _historyIndex >= 0:
                _historyIndex++;
                if (_historyIndex >= history.Count) { _historyIndex = -1; SetCommand(""); }
                else SetCommand(history[_historyIndex]);
                e.Handled = true;
                break;
        }
    }

    private void OnCommandTab(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;
        e.Handled = true;
        var typed = CommandBox.Text ?? "";
        var matches = CommandNames.Where(c => c.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && c.Length > typed.Length).ToList();
        if (matches.Count == 0) return;
        // complete to the longest common start, like a shell
        var common = matches.Aggregate((a, b) => new string(a.Zip(b).TakeWhile(p => char.ToLowerInvariant(p.First) == char.ToLowerInvariant(p.Second)).Select(p => p.First).ToArray()));
        if (common.Length > typed.Length) SetCommand(common);
        else HostLine(string.Join("   ", matches.Select(m => m.Trim())), LineKind.Host);
    }

    private void SetCommand(string text)
    {
        CommandBox.Text = text;
        CommandBox.CaretIndex = text.Length;
    }

    private readonly Queue<DateTime> _uiErrors = new();

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var now = DateTime.Now;
        while (_uiErrors.Count > 0 && now - _uiErrors.Peek() > TimeSpan.FromSeconds(10)) _uiErrors.Dequeue();
        _uiErrors.Enqueue(now);
        if (_uiErrors.Count > 20) return; // broken for good: let it end
        e.Handled = true;
        _incoming.Enqueue(("SPT AUTH Host: " + ConsoleChannel.Clean(e.Exception.ToString()), LineKind.Error, null, now));
    }

    // ---------- console view ----------

    private static readonly Dictionary<Color, IBrush> Brushes = [];

    /// <summary>One shared brush per colour (UI thread only).</summary>
    private static IBrush Solid(Color colour)
    {
        if (!Brushes.TryGetValue(colour, out var brush)) Brushes[colour] = brush = new SolidColorBrush(colour);
        return brush;
    }

    private static IBrush BrushFor(LineKind kind, Color? colour) => kind switch
    {
        LineKind.Error => Solid(Color.Parse("#FF7B72")),
        LineKind.Warning => Solid(Color.Parse("#F2CC60")),
        LineKind.Reply => AppTheme.Brush("Highlight"),
        LineKind.Command => AppTheme.Brush("Heading"),
        LineKind.Host => AppTheme.Brush("Muted"),
        _ when colour is { } c => Solid(c),
        LineKind.Success => Solid(Color.Parse("#7EE787")),
        _ => AppTheme.Brush("Text"),
    };

    /// <summary>After the settings were read: what is not as the file says.</summary>
    private void ReportSettings()
    {
        if (_settings.Locked) HostLine(Text.T("setLocked"), LineKind.Warning);
        else if (_settings.Unreadable is { } copy) HostLine(Text.F("setUnreadable", copy), LineKind.Warning);
    }

    private void HostLine(string text, LineKind kind)
    {
        foreach (var part in text.Split('\n'))
            _incoming.Enqueue((part, kind, null, DateTime.Now));
        Flush();
    }

    private void Flush()
    {
        if (_incoming.IsEmpty) return;
        bool ready = false, off = false, failed = false;
        while (_incoming.TryDequeue(out var raw))
        {
            var line = new ConsoleLine(raw.Text, raw.Kind, BrushFor(raw.Kind, raw.Colour), raw.Time);
            _all.Add(line);
            if (Matches(line)) _view.Add(line);
            if (line.Kind == LineKind.Reply && line.Text.StartsWith("[Console] Server ready", StringComparison.Ordinal)) ready = true;
            if (_state == State.Starting && line.Kind != LineKind.Host)
            {
                off |= Diagnosis.IsAllModsOff(RuntimeFolder, line.Text);
                failed |= Diagnosis.IsStartFailure(line.Text);
            }
        }
        int most = Math.Max(1000, _settings.MaxLines);
        if (_all.Count > most)
        {
            _all.RemoveRange(0, _all.Count - most + Math.Min(2000, most / 2));
            Rebuild();
        }
        if (ready && _state == State.Starting)
        {
            SetState(State.Running);
            ClearNotReady();
            if (_server.OutdatedMod) Dispatcher.UIThread.Post(() => HostLine(Text.T("oldServerMod"), LineKind.Warning));
            _ = CheckServerMods();
            _ = StartHeadlessWithServer();
            _ = CatchUpNotices();
        }
        // after this method: both write to the console themselves
        if (off) Dispatcher.UIThread.Post(() => _ = CheckAllModsOff());
        if (failed) Dispatcher.UIThread.Post(OnStartFailed);
        UpdateCount();
        if (FollowToggle.IsChecked == true) ScrollToEnd();
    }

    private bool Matches(ConsoleLine line)
    {
        if (FilterWarnings.IsChecked == true && !line.IsProblem) return false;
        if (FilterErrors.IsChecked == true && line.Kind != LineKind.Error) return false;
        var search = SearchBox.Text;
        return string.IsNullOrWhiteSpace(search) || line.Text.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void Rebuild()
    {
        _view.Clear();
        foreach (var line in _all)
            if (Matches(line)) _view.Add(line);
        UpdateCount();
        if (FollowToggle.IsChecked == true) ScrollToEnd();
    }

    private void UpdateCount() =>
        LineCount.Text = _view.Count == _all.Count ? Text.F("lines", _all.Count) : $"{_view.Count} / {Text.F("lines", _all.Count)}";

    private void ScrollToEnd()
    {
        if (_view.Count > 0) ConsoleList.ScrollIntoView(_view.Count - 1);
    }

    private async Task CopyLines()
    {
        var lines = ConsoleList.SelectedItems?.Count > 0
            ? ConsoleList.SelectedItems.Cast<ConsoleLine>().OrderBy(l => _view.IndexOf(l)).ToList()
            : _view.ToList();
        if (Clipboard is not { } clipboard || lines.Count == 0) return;
        await clipboard.SetTextAsync(string.Join(Environment.NewLine, lines.Select(l => l.Time + "  " + l.Text)));
        LineCount.Text = Text.F("copied", lines.Count);
    }

    // ---------- modal ----------

    private Control[] Panels => [ConfirmPanel, SecretPanel, InvitePanel, ModsPanel, SettingsPanel, PlayersPanel, HeadlessPanel, SyncPanel, BackupPanel];

    /// <summary>The panel under a dialog (confirmation, secret); it comes back when the dialog closes.</summary>
    private Control? _underDialog;

    private bool DialogOpen => ConfirmPanel.IsVisible || SecretPanel.IsVisible || InvitePanel.IsVisible;

    private void ShowPanel(Control panel)
    {
        foreach (var p in Panels) p.IsVisible = p == panel;
        ModalBackdrop.IsVisible = true;
    }

    /// <summary>Questions and secrets that another dialog took the place of, the latest last. They come back when it closes.</summary>
    private readonly List<Control> _covered = [];

    private void OpenDialog(Control dialog)
    {
        if (!DialogOpen) _underDialog = ModalBackdrop.IsVisible ? Panels.FirstOrDefault(p => p.IsVisible) : null;
        else if (new Control[] { ConfirmPanel, SecretPanel }.FirstOrDefault(p => p.IsVisible && p != dialog) is { } open)
        {
            _covered.Remove(open);
            _covered.Add(open);
        }
        _covered.Remove(dialog);
        ShowPanel(dialog);
    }

    private void CloseDialog()
    {
        if (_covered.Count > 0)
        {
            var next = _covered[^1];
            _covered.RemoveAt(_covered.Count - 1);
            ShowPanel(next);
            return;
        }
        var under = _underDialog;
        _underDialog = null;
        if (under != null) ShowPanel(under);
        else HideModal();
    }

    /// <summary>The last dialog was closed with its "no" button, not with Esc.</summary>
    private bool _answeredNo;

    private Task<bool> Confirm(string title, string text, string yes, string? no = null)
    {
        _answeredNo = false;
        _confirm?.TrySetResult(false);
        _confirm = new TaskCompletionSource<bool>();
        ConfirmTitle.Text = title;
        ConfirmText.Text = text;
        ConfirmYes.Content = yes;
        ConfirmNo.Content = no ?? Text.T("cancel");
        ConfirmInput.IsVisible = false;
        ConfirmOptions.Children.Clear();
        ConfirmOptions.IsVisible = false;
        OpenDialog(ConfirmPanel);
        ConfirmYes.Focus();
        return _confirm.Task;
    }

    /// <summary>The confirm dialog with a text field; null when cancelled, else the trimmed text (may be empty).</summary>
    private async Task<string?> Prompt(string title, string text, string value, string yes)
    {
        var answer = Confirm(title, text, yes);
        ConfirmInput.Text = value;
        ConfirmInput.IsVisible = true;
        ConfirmInput.Focus();
        ConfirmInput.SelectAll();
        bool ok = await answer;
        ConfirmInput.IsVisible = false;
        return ok ? (ConfirmInput.Text ?? "").Trim() : null;
    }

    private void Answer(bool yes)
    {
        var pending = _confirm;
        _confirm = null;
        CloseDialog();
        pending?.TrySetResult(yes);
    }

    private void HideModal()
    {
        _underDialog = null;
        foreach (var p in Panels) p.IsVisible = false;
        ModalBackdrop.IsVisible = false;
        CommandBox.Focus();
    }

    /// <summary>Desktop message (crash, restart, update), when switched on.</summary>
    private void Notify(string title, string text, bool problem, Action? open = null)
    {
        if (_settings.Notifications) Toast.Show(title, text, problem, open ?? ShowFromTray);
    }

    private (Button Tab, Control Page)[] SettingsPages => [(GeneralTab, GeneralPane), (ServerTab, ServerPane), (SecurityTab, SecurityPane), (UpdatesTab, UpdatesPane)];

    private void ShowSettingsPage(Button selected)
    {
        foreach (var (tab, page) in SettingsPages)
        {
            tab.Classes.Set("primary", tab == selected);
            page.IsVisible = tab == selected;
        }
        SettingsScroll.Offset = default;
    }

    private void ShowSettings()
    {
        if (DialogOpen) return;
        ServerExeBox.Text = _settings.ServerExe;
        LanguageBox.ItemsSource = new[] { Text.T("auto"), "English", "Deutsch", "Русский", "中文" };
        LanguageBox.SelectedIndex = _settings.Language is { } lang ? Array.IndexOf(Text.Codes, lang) + 1 : 0;
        ThemeBox.ItemsSource = new[] { Text.T("auto"), Text.T("themeTeal"), Text.T("themeClassic"), Text.T("themeMidnight") };
        ThemeBox.SelectedIndex = _settings.Theme is { } theme ? Array.IndexOf(AppTheme.Codes, theme) + 1 : 0;
        StartOnOpenBox.IsChecked = _settings.StartOnOpen;
        RestartBox.IsChecked = _settings.RestartAfterCrash;
        NotifyBox.IsChecked = _settings.Notifications;
        CloseToTrayBox.IsChecked = _settings.CloseToTray;
        AutostartBox.IsChecked = StartsWithWindows();
        DailyRestartBox.IsChecked = _settings.DailyRestart;
        DailyTimeBox.Text = _settings.DailyRestartTime;
        DailyTimeError.IsVisible = false;
        WarnBox.Text = _settings.RestartWarnMinutes.ToString();
        CheckUpdatesBox.IsChecked = _settings.CheckUpdates;
        ShowProtection();
        ShowCertState();
        // the server path can only change while no server runs from it
        ServerExeBox.IsEnabled = BrowseButton.IsEnabled = !_server.Running;
        ShowSettingsPage(GeneralTab);
        ShowPanel(SettingsPanel);
    }

    private void ApplySettings()
    {
        bool daily = DailyRestartBox.IsChecked == true;
        string time = DailyTimeBox.Text?.Trim() ?? "";
        string minutes = WarnBox.Text?.Trim() ?? "";
        bool badTime = !TryParseTime(time, out _), badMinutes = !int.TryParse(minutes, out var warn) || warn is < 1 or > 60;
        // before anything is taken over: the user may still leave with Esc
        if (daily && (badTime || badMinutes))
        {
            // keep the panel open: a wrong time would silently switch the restart off
            DailyTimeError.Text = badTime ? Text.F("schedBadTime", time) : Text.F("schedBadWarn", minutes);
            DailyTimeError.IsVisible = true;
            ShowSettingsPage(ServerTab);
            (badTime ? DailyTimeBox : WarnBox).Focus();
            Dispatcher.UIThread.Post(() => DailyTimeError.BringIntoView(), DispatcherPriority.Background); // after the layout, for a small window
            return;
        }
        ApplyProtection();
        var (runtime, serverExe) = (RuntimeFolder, _settings.ServerExePath);
        if (!_server.Running && ServerExeBox.Text is { Length: > 0 } exe) _settings.ServerExe = exe.Trim().Trim('"');
        _settings.Language = LanguageBox.SelectedIndex > 0 ? Text.Codes[LanguageBox.SelectedIndex - 1] : null;
        _settings.Theme = ThemeBox.SelectedIndex > 0 ? AppTheme.Codes[ThemeBox.SelectedIndex - 1] : null;
        _settings.StartOnOpen = StartOnOpenBox.IsChecked == true;
        _settings.RestartAfterCrash = RestartBox.IsChecked == true;
        _settings.Notifications = NotifyBox.IsChecked == true;
        _settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        _settings.CheckUpdates = CheckUpdatesBox.IsChecked == true;
        if (TryParseTime(time, out var parsed)) _settings.DailyRestartTime = $"{(int)parsed.TotalHours:00}:{parsed.Minutes:00}";
        if (!badMinutes) _settings.RestartWarnMinutes = warn;
        _settings.DailyRestart = daily;
        ResetSchedule();
        bool autostart = AutostartBox.IsChecked == true;
        if (autostart != StartsWithWindows() && SetStartWithWindows(autostart) is { } failed)
            HostLine(Text.F("autostartFailed", failed), LineKind.Error);
        _settings.Save();
        Text.Apply(_settings.EffectiveLanguage);
        AppTheme.Apply(_settings.EffectiveTheme);
        Localize();
        HideModal();
        CheckSetup();
        if (serverExe != _settings.ServerExePath) MoveLink();
        if (runtime != RuntimeFolder) _ = ReloadMovedMods();
    }

    private async Task BrowseServer()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = Text.T("setServerExe"),
            FileTypeFilter = [new FilePickerFileType("SPT.Server.exe") { Patterns = ["SPT.Server.exe", "*.exe"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) ServerExeBox.Text = path;
    }

    private void Open(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            HostLine(ex.Message, LineKind.Error);
        }
    }
}
