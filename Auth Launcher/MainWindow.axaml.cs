using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SptAuth.Services;

namespace SptAuth;

public partial class MainWindow : Window
{
    private enum ServerState { Connecting, Online, Offline }

    private readonly Settings _settings = Settings.Load();
    private readonly ServerManager _server = new();
    private readonly ObservableCollection<MiniProfile> _profiles = [];
    private Dictionary<string, string> _editions = [];
    private SptApi? _api;
    private MiniProfile? _current;
    private string? _serverVersion;
    private string? _lastError;
    private ServerState _serverState = ServerState.Connecting;
    private bool _ready;
    private bool _busy;
    private bool _gameRunning;
    private bool _suppressSelection;
    private bool _ownershipMissing;

    /// <summary>Предупреждение для строки статуса: несовпадение версий важнее, потом — не нашли EFT в реестре.</summary>
    private string? StartupWarning() =>
        GameService.CheckVersionMismatch(_settings.ResolveGamePath(), _serverVersion)
        ?? (_ownershipMissing ? Loc.T("errNoLegal") : null);

    public MainWindow():this(false){}
    internal MainWindow(bool preview)
    {
        InitializeComponent();
        ApplyAnimationOptions();
        SetupLive();

        LauncherVersionText.Text = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        TitleVersionText.Text = "v" + LauncherVersionText.Text;

        ProfileMenuList.ItemsSource = _profiles;
        ProfileMenuList.SelectionChanged += OnProfileMenuSelectionChanged;

        PlayButton.Click += async (_, _) => await PlayAsync();
        RetryButton.Click += async (_, _) => await InitAsync();
        UsernameBox.KeyDown+=async (_,e)=>{
            if(e.Key==Avalonia.Input.Key.Enter && CreatePanel.IsVisible && !Locked)
            { e.Handled=true; await CreateProfileAsync(); }
        };
        OpenGameFolderButton.Click += (_, _) => OpenPath(_settings.ResolveGamePath());
        OpenLogButton.Click += (_, _) => ShowJournal();

        CancelCreateButton.Click += (_, _) => Dismiss(ShowMain);
        ConfirmCreateButton.Click += async (_, _) => await CreateProfileAsync();
        SetupEditionPicker();

        // своя шапка окна
        TitleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        TitleBar.DoubleTapped += (_, e) =>
        {
            for (var v = e.Source as Avalonia.Visual; v != null; v = Avalonia.VisualTree.VisualExtensions.GetVisualParent(v)) if (v is Button) return;
            ToggleMaximized();
        };
        MaximizeButton.Click += (_, _) => ToggleMaximized();
        MinimizeButton.Click += async (_, _) => await FadeAwayAsync(false);
        CloseButton.Click += (_, _) => Close();

        // карточки в центре
        ForgeCard.Click += (_, _) => OpenUrl(Links.Forge);
        ForgeFeatured.Click += (_, _) => OpenUrl(Links.Forge+"mods?featured=only");
        ForgePopular.Click += (_, _) => OpenUrl(Links.Forge+"mods?order=endorsed");
        ForgeUpdated.Click += (_, _) => OpenUrl(Links.Forge+"mods?order=updated");
        GithubCard.Click += (_, _) => OpenUrl(Links.Repository);
        GithubSource.Click += (_, _) => OpenUrl(Links.Repository);
        GithubReleases.Click += (_, _) => OpenUrl(Links.Repository+"/releases");
        GithubIssues.Click += (_, _) => OpenUrl(Links.Repository+"/issues");

        OpenConfigButton.Click += (_, _) => OpenTextFile(Settings.FilePath);
        CancelSettingsButton.Click += (_, _) => Dismiss(LeaveSettings);
        SaveSettingsButton.Click += async (_, _) => await SaveSettingsAsync();

        UpdateAccount();
        SetServerState(ServerState.Connecting);

        if(!preview)SetupTray();
        SetupServers();
        SetupMods();
        SetupModSync();
        SetupUpdates();
        SetupForge(preview);
        RailBack.SizeChanged+=(_,_)=>PositionWarnings();
        PositionWarnings();
        if(!preview)SingleInstance.Listen(() => Avalonia.Threading.Dispatcher.UIThread.Post(ShowFromTray));
        ApplyCardVisibility();
        if(preview)return;
        SetupPresence();
        _=ReloadModsAsync();
        var health = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        bool checking=false;
        health.Tick+=async (_,_)=>{
            if(!IsVisible||WindowState==WindowState.Minimized||checking||Locked||!_ready||ModalBackdrop.IsVisible||_api is not {} api)return;
            checking=true;
            try{if(await api.PingAsync()) await FollowUploadAsync(api); else if(api==_api && !Locked && !ModalBackdrop.IsVisible) OfflineState();}
            finally{checking=false;}
        };
        void UpdateHealthTimer()
        {
            if(IsVisible && WindowState!=WindowState.Minimized)health.Start();
            else health.Stop();
        }
        PropertyChanged+=(_,e)=>{if(e.Property==IsVisibleProperty || e.Property==WindowStateProperty)UpdateHealthTimer();};
        Opened+=(_,_)=>UpdateHealthTimer();
        UpdateHealthTimer();
        Closed+=(_,_)=>{health.Stop();_api?.Dispose();};
        // Do not label a later click handler exception as a graphics startup failure.
        Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Program.MarkStartedOk, Avalonia.Threading.DispatcherPriority.Background);
        bool initialized=false;
        Opened += async (_, _) => { if(!initialized){initialized=true;var notice=UpdateNotice();await InitAsync();if(notice!=null)SetStatus(notice);if(await CheckBeforeAutoPlayAsync()){await PlayOnOpenAsync();return;}await PlayOnOpenAsync();if(_settings.CheckUpdates)await CheckUpdatesAsync(manual:false);} };
        Closing += OnWindowClosing;
    }

    // ---------------------------------------------------------------- старт

    void OfflineState()
    {
        _ready=false; SetServerState(ServerState.Offline); UpdatePlayButton();DrawProfiles();
    }
    private async Task InitAsync()
    {
        if(_starting||_busy||_ending)return;
        _starting=true;
        try{await ConnectCore();}
        catch(Exception ex){OfflineState();ShowError(ex.Message);}
        finally
        {
            _starting=false;
            UpdatePlayButton();
            DrawProfiles();
            RevealConnectionContent();
            PromptPending();
        }
    }
    private sealed class StartupProgress(Action<string> report) : IProgress<string>
    {
        private Action<string>? _report=report;
        public void End()=>Interlocked.Exchange(ref _report,null);
        public void Report(string message)
        {
            if(Volatile.Read(ref _report)!=null)
                Avalonia.Threading.Dispatcher.UIThread.Post(()=>_report?.Invoke(message));
        }
    }

    private async Task ConnectCore()
    {
#if DEBUG
        // демо-режим для проверки интерфейса без сервера: SPTLL_DEMO=1 (только Debug-сборка)
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO") == "1") { LoadDemo(); return; }
#endif
        _ready = false;
        _signInOffered = false;
        UpdatePlayButton();

        var gamePath = _settings.ResolveGamePath();
        GameVersionText.Text = GameService.GetGameVersion(gamePath) ?? Loc.T("gameNotFound");
        UpdateServerLabel();

        // не блокируем: официальный лаунчер SPT реестр не проверяет, покупку проверяет установщик SPT
        _ownershipMissing = !GameService.HasLegalCopy();

        SetServerState(ServerState.Connecting);
        ShowLoading(Loc.T("connectingTitle"));
        try
        {
            if(_api is {} left && left.Address!=_settings.CurrentAddress)await LeaveServerAsync(left);
            _api?.Dispose();
            _api=null;
            _api = new SptApi(_settings.CurrentAddress,_settings);

            var progress = new StartupProgress(line => { if(LoadingPanel.IsVisible)LoadingDetail.Text = line; });
            try
            {
            if (Net.IsThisPc(_settings.CurrentAddress))
                await _server.EnsureRunningAsync(_api, _settings.ResolveServerExe(), progress);
            else
                await ConnectRemoteAsync();

            }
            finally {progress.End();}
            LoadingTitle.Text = Loc.T("loadingProfiles");
            await RefreshAsync();

            if(AnimateEntry && LoadingPanel.IsVisible && IsVisible && WindowState!=WindowState.Minimized && Stage.Opacity>.05)
                await Fade(LoadingPanel,0,()=>LoadingPanel.IsVisible && IsVisible,155,()=>AnimateEntry);
            _ready = true;
            InvitedServerReached(_api.Address);
            SetServerState(ServerState.Online);
            if (_profiles.Count == 0) ShowEntryPanel();
            else ShowMain();
        }
        catch (Exception ex)
        {
            SetServerState(ServerState.Offline);
            if(_api?.PendingFingerprint is {} digest)
            {
                var addr=_api.Address;
                if(RefuseInvitedServer(addr) is {} refused){ShowError(refused);return;}
                bool changed=_settings.TrustedServers.ContainsKey(addr);
                if(await Confirm(changed?R("Сертификат изменился","Certificate changed"):R("Проверка сервера","Verify server"),
                    addr+"\nSHA-256\n"+Spaced(digest)+"\n\n"+
                    R("Сверь отпечаток с владельцем сервера перед подключением.","Check this fingerprint with the host before connecting."),
                    R("Доверять","Trust"),changed?addr:null,true))
                {
                    // a new certificate may be another server: it must not get the saved password on its own
                    // (also when the old pin is missing, e.g. the server was removed or the settings were reset)
                    await _passwords.ForgetAsync(addr);
                    _authTokens.Remove(addr);
                    _settings.TrustedServers[addr]=digest;
                    _settings.Save();
                    await ConnectCore();
                    return;
                }
            }
            ShowError(ex.Message);
        }
    }

#if DEBUG
    private void LoadDemo()
    {
        _editions = new() { ["Standard"] = "Standard edition: basic stash and starting gear.", ["Edge Of Darkness"] = "Biggest stash and best starting gear." };
        _profiles.Clear();
        _profiles.Add(new MiniProfile { Username = "operator", Nickname = "Shadow", Side = "Bear", CurrentLevel = 69,
            PrevLevelExp = 1000, CurrentExp = 1640, NextLevelExp = 2000, Edition = "Edge Of Darkness", ProfileId = "demo1" });
        _profiles.Add(new MiniProfile { Username = "recruit", Side = "unknown", Edition = "Standard", ProfileId = "demo2" });
        SptVersionText.Text = "5.0.0";
        GameVersionText.Text = Environment.GetEnvironmentVariable("SPTLL_DEMO_GAME") ?? "demo";
        UpdateServerLabel();
        _ready = true;
        SetServerState(ServerState.Online);
        SelectProfile(_profiles[0], save: false);
        ShowMain();

        // для проверки вёрстки: минимальный размер окна и открытые настройки
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_SMALL") == "1") { Width = MinWidth; Height = MinHeight; }
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_SETTINGS") is { Length: > 0 } page)
        {
            ShowSettingsPanel();
            var tab = page == "appearance" ? AppearanceTab : page == "animations" ? AnimationsTab : null;
            tab?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_HOST") == "1") OnHosting(null, new RoutedEventArgs());
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_ADDSERVER") == "1") OnAddServer(null, new RoutedEventArgs());
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_AVATAR") is { Length: > 0 } avatarFile)
        {
            Avatars.Set(_profiles[0], avatarFile);
            AvatarsChanged();
            if (Environment.GetEnvironmentVariable("SPTLL_DEMO_MENU") == "1")
                Avalonia.Threading.DispatcherTimer.RunOnce(() => OpenAccount(), TimeSpan.FromSeconds(1));
        }
        if (Environment.GetEnvironmentVariable("SPTLL_DEMO_MODS") is { Length: > 0 } side)
        {
            _modsSide = side == "server" ? Services.ModSide.Server : Services.ModSide.Client;
            Avalonia.Threading.DispatcherTimer.RunOnce(ShowModsPanel, TimeSpan.FromSeconds(2));
        }
        switch (Environment.GetEnvironmentVariable("SPTLL_DEMO_PANEL"))
        {
            case "login": _authServer = true; _ = RequestServerAuth(change: false); break;
            case "sync": DemoSync(progress: false); break;
            case "syncprogress": DemoSync(progress: true); break;
            case "backups":
                After(2, () => _ = ShowBackups());
                After(4, DemoBackups);
                break;
            case "create": _authServer = true; ShowCreatePanel(); break;
            case "account": After(1, OpenAccount); break;
            case "journal": After(2, ShowJournal); break;
            case "hosting":
                OnHosting(null, new RoutedEventArgs());
                // never the real addresses of this PC in a picture
                HostConfigText.Text = R("В конфиге выбраны все IPv4-интерфейсы. Нужен перезапуск.","Configured for all IPv4 interfaces. Restart required.");
                HostConfigText.Foreground = FikaStatusText.Foreground;
                OpenHostButton.IsVisible = true;
                OpenHostButton.Content = R("Вернуть локальный режим","Local only");
                _hostAddresses.Clear();
                _hostAddresses.Add(new HostAddress { Label = "Ethernet", Value = "192.168.1.10:6969" });
                _hostAddresses.Add(new HostAddress { Label = "Wi-Fi", Value = "192.168.1.20:6969" });
                break;
        }
    }

    private static void After(double seconds, Action action) =>
        Avalonia.Threading.DispatcherTimer.RunOnce(action, TimeSpan.FromSeconds(seconds));

    private void DemoBackups()
    {
        var day = new DateTime(2026, 12, 22, 19, 42, 10);
        BackupsEmpty.IsVisible = false;
        BackupsList.ItemsSource = new List<Services.Snapshot>
        {
            new("", "demo1", "operator", day, "auto"),
            new("", "demo1", "operator", day.AddHours(-3.4), "manual"),
            new("", "demo1", "operator", day.AddDays(-1).AddMinutes(17), "auto"),
            new("", "demo2", "recruit", day.AddDays(-2).AddHours(-1.2), "wipe"),
            new("", "demo1", "operator", day.AddDays(-3).AddHours(1.1), "restore"),
        };
    }

    private void DemoSync(bool progress)
    {
        SyncTitle.Text = R("Синхронизация модов", "Mod sync");
        SyncSummary.Text = "Server " + _settings.CurrentAddress + " sets the client mods. To download: 6 files, 48.3 MB. Not on the server: 1 files.";
        SyncList.ItemsSource = new[] {
            "⚠  ↓  BepInEx/plugins/QuickLoot/QuickLoot.dll   35.5 KB",
            "↓  BepInEx/plugins/SAIN/SAIN.dll   1.2 MB",
            "↓  BepInEx/plugins/SAIN/Presets/Default.json   84.0 KB",
            "↓  BepInEx/plugins/Questing/Questing.dll   640.0 KB",
            "↓  BepInEx/plugins/WeaponPack/weapons.bundle   45.9 MB",
            "↓  BepInEx/config/com.example.weaponpack.cfg   2.1 KB",
            "✕  BepInEx/plugins/OldMod/OldMod.dll" };
        SyncListBox.IsVisible = !progress;
        SyncRemove.Content = R("Удалить файлы, которых нет на сервере (копия в SptAuth-sync\\backup)",
            "Remove files the server does not have (backup in SptAuth-sync\\backup)");
        SyncRemove.IsVisible = true; SyncRemove.IsChecked = true; SyncRemove.IsEnabled = !progress;
        SyncProgressBox.IsVisible = progress;
        SyncFile.Text = "BepInEx/plugins/WeaponPack/weapons.bundle";
        SyncFileSize.Text = "28.4 MB / 45.9 MB";
        SyncFileBar.Value = 0.62; SyncTotalBar.Value = 0.66;
        SyncStats.Text = "31.9 MB / 48.3 MB  ·  4 of 6 files  ·  66 %";
        SyncSpeed.Text = "11.8 MB/s  ·  left 0:01";
        SyncCancel.Content = R("Отмена", "Cancel");
        SyncSkip.Content = R("Играть без синхронизации", "Play without sync");
        SyncStart.Content = R("Синхронизировать и играть", "Sync and play");
        SyncSkip.IsVisible = SyncStart.IsVisible = !progress;
        ShowModal(SyncPanel);
    }
#endif

    private async Task RefreshAsync()
    {
        if (_api is null) return;

        _serverVersion = await _api.GetVersionAsync();
        SptVersionText.Text = _serverVersion ?? "—";
        _editions = await _api.GetEditionsAsync();
        await PrepareServerAuthAsync();

        ApplyProfiles(await _api.GetProfilesAsync());
        UpdateServerAuthMenu();
        SetStatus(StartupWarning() is {Length:>0} warning?warning:UploadHint());
        UpdatePlayButton();
    }

    private void ApplyProfiles(List<MiniProfile> list,string? preferred=null)
    {
        if(list.Any(p=>p is null || string.IsNullOrEmpty(p.Username)))
            throw new InvalidDataException(R("Повреждён список профилей","Invalid profile list"));
        var startup=_settings.StartupProfiles.GetValueOrDefault(_settings.CurrentAddress);
        var pinned=preferred==null && _current==null ? list.FirstOrDefault(p=>p.ProfileId==startup) : null;
        var wanted=preferred ?? _current?.Username ?? pinned?.Username ??
            (_settings.LastProfiles.TryGetValue(_settings.CurrentAddress,out var last)?last:
                _settings.SelectedRemote is null?_settings.LastProfile:null);
        _suppressSelection=true;
        try
        {
            _profiles.Clear();
            foreach(var p in list)_profiles.Add(p);
        }
        finally { _suppressSelection=false; }
        var chosen=_profiles.FirstOrDefault(p=>p.Username==wanted) ?? _profiles.FirstOrDefault();
        _pendingEntry=chosen!=null && !CanEnter(chosen.ProfileId)?chosen:null;
        SelectProfile(_pendingEntry==null?chosen:null, preferred!=null && chosen?.Username==preferred);
    }

    private async Task RefreshSafeAsync()
    {
        if(_refreshing)return;
        if (!_ready) { await InitAsync(); return; }
        _refreshing=true; UpdatePlayButton();
        try
        {
            await RefreshAsync();
            SetServerState(ServerState.Online);
        }
        catch (Exception ex)
        {
            OfflineState();
            SetStatus(Loc.F("errRefresh", ex.Message));
        }
        finally{_refreshing=false;UpdatePlayButton();DrawProfiles();}
    }

    // ---------------------------------------------------------------- аккаунт / меню

    private void OnProfileMenuSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || Locked || ModalBackdrop.IsVisible) return;
        if (ProfileMenuList.SelectedItem is MiniProfile p && p != _current)
        {
            CloseAccount();
            _suppressSelection=true;ProfileMenuList.SelectedItem=_current;_suppressSelection=false;
            ChooseProfile(p);
        }
    }

    private void SelectProfile(MiniProfile? profile, bool save, bool moveMarker=false)
    {
        if(profile!=null && !CanEnter(profile.ProfileId))return;
        _activeId=profile?.ProfileId;
        _current = profile;

        _suppressSelection = true;
        ProfileMenuList.SelectedItem = profile;
        _suppressSelection = false;

        if (save && profile is not null)
        {
            _settings.LastProfile = profile.Username;
            _settings.LastProfiles[_settings.CurrentAddress] = profile.Username;
            _settings.Save();
        }

        UpdateAccount(!moveMarker);
        if(moveMarker)UpdateProfileMarker(true);
        UpdatePlayButton();
    }

    private void UpdateAccount(bool redraw=true)
    {
        AccountAccess.IsVisible=_current!=null;
        UpdateTransferMenu();
        AccountName.Text = _current?.DisplayName ?? Loc.T("noProfile");
        AvatarText.Text = _current?.Initial ?? "?";

        // карточка профиля в центре
        ProfileCardInitial.Text = _current?.Initial ?? "?";
        ProfileCardSide.Text = _current?.SideLabel ?? "";
        ProfileCardName.Text = _current?.DisplayName ?? Loc.T("cardProfileEmpty");
        ProfileCardSub.Text = _current is null ? Loc.T("cardProfileTitle") : $"{_current.Subtitle}  ·  {_current.Edition}";
        var progress = _current?.HasCharacter == true ? _current.LevelProgress : 0;
        ProfileCardXpBar.Value = progress;
        ProfileCardXp.Text = _current?.HasCharacter == true ? Loc.F("cardProfileXp", (int)progress) : "";

        UpdateAvatar();
        if(redraw)DrawProfiles();
    }

    private void SetServerState(ServerState state)
    {
        _serverState = state;
        UpdateIndicator();
        (StatusDot.Fill, StatusLabel.Text) = state switch
        {
            ServerState.Online => (new SolidColorBrush(Color.Parse("#5FCB4A")), Loc.T("online")),
            ServerState.Connecting => (new SolidColorBrush(Color.Parse("#E0B23A")), Loc.T("connecting")),
            _ => (new SolidColorBrush(Color.Parse("#D2462F")), Loc.T("offline")),
        };
    }

    private void OnMenuCreate(object? sender, RoutedEventArgs e)
    {
        CloseAccount();
        ShowCreatePanel();
    }

    private void OnMenuSettings(object? sender, RoutedEventArgs e)
    {
        CloseAccount();
        ShowSettingsPanel();
    }

    private void OnMenuClose(object? sender, RoutedEventArgs e)
    {
        CloseAccount();
        ExitForReal();
    }

    // ---------------------------------------------------------------- игра

    private async Task PlayAsync()
    {
        if(Locked||ModalBackdrop.IsVisible)return;
        if(_serverState==ServerState.Offline){await InitAsync();return;}
        if (!_ready || _api is null || IsGameRunning()) return;
        if(_authServer && !SignedIn){await SignInAsync();return;}
        if (_current is not { } profile)
        {
            SetStatus(Loc.T("errNoProfileSelected"));
            return;
        }

        if(!CanEnter(profile.ProfileId))return;
        _busy = true;
        bool exit = false;
        UpdatePlayButton();
        try
        {
            if (profile.Invalid)
                throw new InvalidOperationException(Loc.T("errProfileBroken"));

            var gamePath = _settings.ResolveGamePath();
            var mismatch = GameService.CheckVersionMismatch(gamePath, _serverVersion);
            if (mismatch is not null) throw new InvalidOperationException(mismatch);

            if (!await _api.PingAsync()){ OfflineState();return; }
            if(_authServer)
            {
                // the session decides who plays; the launcher login route is closed on these servers
                var session=await _api.AuthSessionAsync();
                if(!session.Ok && await SignInSavedAsync(_api))session=await _api.AuthSessionAsync();
                if(!session.Ok)
                {
                    _authTokens.Remove(_api.Address);
                    SetStatus(AuthMessage(session));
                    _busy=false;
                    await RefreshSafeAsync();
                    if(!SignedIn)await SignInAsync();
                    return;
                }
                if(session.ProfileId!=profile.ProfileId)throw new IOException(Loc.T("errProfileBroken"));
            }
            else if (!await _api.LoginAsync(profile.Username))
                throw new InvalidOperationException(Loc.T("errLoginFailed"));

            var fresh = await _api.GetProfileAsync(profile.Username);
            if(fresh==null || fresh.Invalid || fresh.ProfileId!=profile.ProfileId || fresh.Username!=profile.Username)
                throw new IOException(Loc.T("errProfileBroken"));
            var manifest=await _api.GetBundlesAsync();
            var runtime=_settings.Runtime;
            bool local=Local;
            if(IsGameRunning())return;
            // mod sync: same client files as the server hands out (replaces NarcoNet); only BepInEx, before the client is prepared
            if(!await SyncModsAsync(gamePath))return;
            if(IsGameRunning())return;
            if(!await FetchBundlesAsync(gamePath,runtime,local,manifest))return;
            if(IsGameRunning())return;
            PlayText.Text=R("Подготовка клиента…","Preparing client…");
            await Task.Run(()=>GameReadiness.PrepareInstalledFiles(gamePath,runtime));
            if(local && _settings.AutoBackup && !await BackupBeforePlay(fresh))return;
            PlayText.Text=R("Запуск…","Starting…");
            if(IsGameRunning())return;

            _settings.LastProfile = profile.Username;
            _settings.LastProfiles[_settings.CurrentAddress] = profile.Username;
            _settings.Save();

            // Authenticator: the game gets the session token, never the profile ID
            var launchToken=_authServer ? _api.SessionToken ?? throw new InvalidOperationException(AuthMessage(new AuthReply{Error="not_logged_in"})) : fresh.ProfileId;
            using var launched=GameService.Launch(gamePath, launchToken, _settings.CurrentAddress, _settings.HideBepInExConsole, _settings);
            SetStatus(null);
            _gameRunning = true;
            UpdatePlayButton();
            await FollowGameAsync(launched);
            _gameRunning = false;
            exit = _settings.ExitAfterGame;
            if(!exit)await RefreshSafeAsync();
        }
        catch (Exception ex)
        {
            if (ex is HttpRequestException or TaskCanceledException or TimeoutException) OfflineState();
            SetStatus(ex.Message);
            if(ex is IOException or InvalidDataException)
                await ShowAcknowledgement(Loc.T("errTitle"),ex.Message);
        }
        finally
        {
            _gameRunning = false;
            _busy = false;
            if(!exit)ReturnFromGame();
            UpdatePlayButton();DrawProfiles();
            if(exit)ExitAfterGame();
        }
    }

    private async Task<bool> BackupBeforePlay(MiniProfile profile)
    {
        var vault=Vault;
        while(true)
        {
            try
            {
                await Task.Run(()=>vault.Save(profile.ProfileId,profile.Username,"auto"));
                return true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or KeyNotFoundException or System.Text.Json.JsonException)
            {
                bool skip=false;
                bool retry=await ShowAcknowledgement(Loc.T("autoBackupFailed"),ex.Message,ask:true,
                    acceptText:Loc.T("retry"),alternateText:Loc.T("playWithoutBackup"),alternate:()=>skip=true);
                if(!retry)return skip;
            }
        }
    }

    // ---------------------------------------------------------------- создание профиля

    private void ShowCreatePanel()
    {
        // the server sign-in is the active dialog; its "New profile" button leads here on purpose
        if (!_ready || ServerLoginPanel.IsVisible) return;
        UsernameBox.Text = CreatePassword.Text = "";
        LoginHint.Text=R("Логин · 2–24 символа, латиница, цифры, дефис или подчёркивание","Login · 2–24 English letters, digits, hyphens or underscores");
        CreatePassword.Watermark=_authServer?R("Пароль для сервера","Server password"):Loc.T("optionalPassword");
        CreateRemember.IsVisible=!_authServer||PasswordStore.Supported;
        CreateRemember.Content=_authServer?RememberLabel():R("Запомнить вход","Remember me");
        CreateDefault.Content=R("Открывать при запуске","Select on startup");
        CreateRemember.IsChecked=CreateDefault.IsChecked=false;
        CreateRemember.IsEnabled=false;
        CreateError.IsVisible = false;
        CreateInvite.Watermark=R("Код приглашения","Invitation code");
        CreateInvite.Text=_authServer && InvitationFor(_settings.CurrentAddress) is {Username:null} invite?invite.Code:"";
        CreateInvite.IsVisible=CreateInvite.Text!="";
        EditionBox.ItemsSource = _editions.Keys.ToList();
        EditionBox.SelectedItem = _editions.Keys.FirstOrDefault(k => k.Contains("Standard")) ?? _editions.Keys.FirstOrDefault();

        ShowModal(CreatePanel);
        UsernameBox.Focus();
    }

    private async Task CreateProfileAsync()
    {
        if (_api is null || !_ready || !CreatePanel.IsVisible || Locked || _isDismissing) return;
        if (IsGameRunning()){ShowCreateError(Loc.T("exitGameRunning"));return;}

        var username = UsernameBox.Text ?? "";
        var password=CreatePassword.Text??"";
        var remember=CreateRemember.IsChecked==true;
        var pin=CreateDefault.IsChecked==true;
        if(!ProfileAccess.ValidName(username)){ShowCreateError(LoginHint.Text!);return;}
        if(_authServer)
        {
            if(password==""){ShowCreateError(R("Введи пароль","Enter your password"));return;}
            if (EditionBox.SelectedItem is not string authEdition) { ShowCreateError(Loc.T("errPickEdition")); return; }
            await CreateServerProfileAsync(username,password,authEdition,pin,remember);
            return;
        }
        if(password!=""&&!ProfileAccess.ValidPassword(password)){ShowCreateError(PasswordHelp);return;}
        if(_access.Damaged){ShowCreateError(AccessDamaged);return;}

        if (EditionBox.SelectedItem is not string edition) { ShowCreateError(Loc.T("errPickEdition")); return; }
        _editing=true;
        CreatePanel.IsEnabled=false;
        UpdatePlayButton();
        try
        {
            ProfileLock? protection=null;
            if(password!=""){
                _access.Preflight();
                protection=await Task.Run(()=>ProfileLock.Create(password,remember));
            }
            var result=await _api.RegisterAsync(username,edition);
            var profiles=result.Profiles ?? await _api.GetProfilesAsync();
            if(result.Response && profiles.FirstOrDefault(p=>p.Username==username) is {} created)
            {
                if(protection!=null)
                {
                    try{_access.Set(created.ProfileId,protection);}
                    catch(Exception ex)
                    {
                        ShowCreateError(R("Профиль создан, но пароль не сохранён. Задай его через «Доступ и запуск». ","Created without password. Use Access and startup. ")+ex.Message);
                        ApplyProfiles(profiles,username);
                        return;
                    }
                    _activeId=created.ProfileId;
                }
                if(pin)_settings.StartupProfiles[_settings.CurrentAddress]=created.ProfileId;
            }
            if(!result.Response || !profiles.Any(p=>p.Username==username))
            {
                ApplyProfiles(profiles);
                ShowCreateError(!result.Response && profiles.Any(p=>p.Username==username)
                    ? Loc.T("errProfileExists") : Loc.T("errRegisterFailed"));
                return;
            }
            await CloseEditionsAsync();
            await DismissAsync(()=>{
                ApplyProfiles(profiles,username);
                ShowMain();
                SetStatus(StartupWarning());
            });
        }
        catch(Exception ex)
        {
            // If the connection dropped after PUT, first reconcile without repeating the mutation.
            await RefreshSafeAsync();
            var message=password==""?ex.Message:R("Проверь, создался ли профиль. Установка пароля не подтверждена. ","Check if the profile was created. Password setup was not confirmed. ")+ex.Message;
            if(!_ready)ShowError(message);
            else ShowCreateError(message);
        }
        finally
        {
            _editing=false;
            CreatePanel.IsEnabled=true;
            UpdatePlayButton();DrawProfiles();
        }
    }

    private void ShowCreateError(string text)
    {
        CreateError.Text = text;
        CreateError.IsVisible = true;
    }

    // ---------------------------------------------------------------- настройки

    private void ShowSettingsPanel()
    {
        LanguageBox.ItemsSource = Loc.Languages.Select(l => l.Name).ToList();
        LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Loc.Languages, l => l.Code == Loc.Language));
        StartupLabel.Text=R("Профиль при запуске","Startup profile");
        StartupBox.ItemsSource=new[]{R("Последний выбранный","Last selected")}.Concat(_profiles.Select(p=>p.Username+(_access.Get(p.ProfileId) is {} key&&!key.Remembered()?R("  ·  нужен пароль","  ·  password required"):""))).ToList();
        StartupBox.SelectedIndex=1+_profiles.ToList().FindIndex(p=>p.ProfileId==_settings.StartupProfiles.GetValueOrDefault(_settings.CurrentAddress));
        StartupBox.IsEnabled=_ready&&_profiles.Count>0;
        _buildingLook=true;
        FillThemeBox();
        ResetBsgHint();
        SettingsHint.IsVisible=false;
        HideLoadingLogoBox.IsChecked=_settings.HideLoadingLogo;
        CenterWarningsBox.IsChecked=_settings.CenterWarningsOnWallpaper;
        ReadInterfaceScale();
        ReadAnimationOptions(); BackupBox.IsChecked=_settings.AutoBackup;
        StyleBox.IsChecked=_settings.UseBsg;BsgPathBox.Text=_settings.BsgFolder??"";
        ServerAddressBox.Text = _settings.ServerAddress;
        GamePathBox.Text = _settings.GamePath ?? "";
        MinimizeBox.IsChecked = _settings.MinimizeOnLaunch;
        PlayOnOpenBox.IsChecked = _settings.PlayOnOpen;
        ExitAfterGameBox.IsChecked = _settings.ExitAfterGame;
        CloseToTrayBox.IsChecked = _settings.CloseToTray;
        CheckUpdatesBox.IsChecked = _settings.CheckUpdates;
        UpdateState.IsVisible = false;
        HideConsoleBox.IsChecked = _settings.HideBepInExConsole;
        ShowLinuxOptions();
        ShowForgeCardBox.IsChecked = _settings.ShowForgeCard;
        ShowProfileCardBox.IsChecked = _settings.ShowProfileCard;
        ShowGithubCardBox.IsChecked = _settings.ShowGithubCard;

        BeginAppearance();
        ShowModal(SettingsPanel);
    }

    private static bool ValidFolder(string? value)=>string.IsNullOrWhiteSpace(value) ||
        (Path.IsPathFullyQualified(value.Trim()) && Directory.Exists(value.Trim()));

    private async Task SaveSettingsAsync()
    {
        if(_isDismissing||!SaveSettingsButton.IsEnabled)return;
        ResetBsgHint();
        var language = Loc.Languages[Math.Max(0, LanguageBox.SelectedIndex)].Code;
        var address = Settings.NormalizeAddress(ServerAddressBox.Text);
        if (!Settings.GoodAddress(address)){SettingsHint.Text=R("Проверь адрес и порт","Check address and port");SettingsHint.IsVisible=true;return;}
        if(!ValidFolder(GamePathBox.Text) || !ValidFolder(BsgPathBox.Text))
        {SettingsHint.Text=R("Укажи существующую папку или оставь поле пустым","Select an existing folder or leave the field empty");SettingsHint.IsVisible=true;return;}
        if(LinuxOptionsProblem() is {} problem){SettingsHint.Text=problem;SettingsHint.IsVisible=true;return;}
        if(!SaveLookOptions())return;
        _settings.PlayGlow=ChosenGlow;
        _settings.Wallpaper=_draftPath;
        SaveAnimationOptions(); _settings.AutoBackup=BackupBox.IsChecked==true; _settings.UseBsg=StyleBox.IsChecked==true; _settings.BsgFolder=BsgPathBox.Text?.Trim();
        var gamePath = string.IsNullOrWhiteSpace(GamePathBox.Text) ? null : GamePathBox.Text.Trim();

        var languageChanged = language != Loc.Language;
        var addressChanged = address != _settings.ServerAddress;
        var theme = AppTheme.Codes[Math.Max(0, ThemeBox.SelectedIndex)];

        _settings.Theme = theme;
        AppTheme.Apply(theme,_settings.Brightness,_settings.TintStrength);

        if(StartupBox.IsEnabled && StartupBox.SelectedIndex>=0)
        {
            if(StartupBox.SelectedIndex==0)_settings.StartupProfiles.Remove(_settings.CurrentAddress);
            else if(StartupBox.SelectedIndex<=_profiles.Count)_settings.StartupProfiles[_settings.CurrentAddress]=_profiles[StartupBox.SelectedIndex-1].ProfileId;
        }
        _settings.Language = language;
        _settings.HideLoadingLogo=HideLoadingLogoBox.IsChecked==true;
        _settings.CenterWarningsOnWallpaper=CenterWarningsBox.IsChecked==true;
        _settings.InterfaceScalePercent=SelectedInterfaceScale;
        var (oldAddress,oldGamePath)=(_settings.ServerAddress,_settings.GamePath);
        _settings.ServerAddress = address;
        bool moved=_settings.GamePath!=gamePath;
        _settings.GamePath = gamePath;
        _settings.MinimizeOnLaunch = MinimizeBox.IsChecked == true;
        _settings.PlayOnOpen = PlayOnOpenBox.IsChecked == true;
        _settings.ExitAfterGame = ExitAfterGameBox.IsChecked == true;
        _settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        _settings.CheckUpdates = CheckUpdatesBox.IsChecked == true;
        _settings.HideBepInExConsole = HideConsoleBox.IsChecked == true;
        SaveLinuxOptions();
        _settings.ShowForgeCard = ShowForgeCardBox.IsChecked == true;
        _settings.ShowProfileCard = ShowProfileCardBox.IsChecked == true;
        _settings.ShowGithubCard = ShowGithubCardBox.IsChecked == true;
        ApplyCardVisibility();
        if(!_settings.Save())
        {
            // not saved, so not used either: the connection and the mod list still belong to the old ones, and the next
            // "Save" has to see the change again
            _settings.ServerAddress=oldAddress;
            _settings.GamePath=oldGamePath;
            SettingsHint.Text=Settings.Warning;SettingsHint.IsVisible=true;return;
        }

        await DismissAsync(HideOverlays);
        PositionWarnings();
        if(moved){_=ReloadModsAsync();RenderForgeBadge();}
        if (languageChanged)
        {
            Loc.Apply(language);
            RefreshLocalizedTexts();
        }

        ApplyInterfaceScale();
        LoadLiveStyle();DrawProfiles();
        RebuildServerChoices();
        UpdateServerLabel();

        // адрес локального сервера важен, только если сейчас выбран локальный
        if ((addressChanged && _settings.SelectedRemote is null) || !_ready)
        {
            await InitAsync();
            return;
        }

        GameVersionText.Text = GameService.GetGameVersion(_settings.ResolveGamePath()) ?? Loc.T("gameNotFound");
        SetStatus(StartupWarning());
        ShowMain();
    }

    /// <summary>Карточки Forge и GitHub можно скрыть в настройках; оставшиеся растягиваются ровно.</summary>
    private void ApplyCardVisibility()
    {
        ForgeTile.IsVisible = _settings.ShowForgeCard;
        ProfileCard.IsVisible = _settings.ShowProfileCard;
        GithubTile.IsVisible = _settings.ShowGithubCard;

        var visible = new Control[] { ForgeTile, ProfileCard, GithubTile }.Where(c => c.IsVisible).ToList();
        for(var i=0;i<visible.Count;i++)
            visible[i].Margin=i<visible.Count-1?new Avalonia.Thickness(0,0,18,0):new Avalonia.Thickness(0);

        // все карточки скрыты — главный экран просто чистый фон
        HomePanel.Columns = Math.Max(1, visible.Count);
        HomePanel.MaxWidth = 384 * Math.Max(1, visible.Count);
    }

    private void FillThemeBox()
    {
        ThemeBox.ItemsSource = AppTheme.Codes
            .Select(c => Loc.T("theme" + char.ToUpperInvariant(c[0]) + c[1..]))
            .ToList();
        ThemeBox.SelectedIndex = Math.Max(0, Array.IndexOf(AppTheme.Codes, AppTheme.Current));
    }

    private void PositionWarnings()
    {
        double inset=_settings.CenterWarningsOnWallpaper?RailBack.Bounds.Width:0;
        ShutdownNotice.Margin=new Avalonia.Thickness(inset+28,28,28,28);
        ErrorPanel.Margin=new Avalonia.Thickness(inset+24,24,24,24);
        ConfirmPanel.Margin=new Avalonia.Thickness(inset+30,38,30,38);
        AcknowledgementBox.Margin=new Avalonia.Thickness(inset+25,25,25,25);
    }

    private void LeaveSettings()
    {
        CancelAppearance();
        if (_ready || string.IsNullOrEmpty(_lastError)) ShowMain();
        else ShowError(_lastError);
    }

    /// <summary>Тексты, которые ставятся из кода, после смены языка надо обновить руками.</summary>
    private void RefreshLocalizedTexts()
    {
        SetServerState(_serverState);
        UpdateAccount();
        UpdatePlayButton();
        UpdateTrayTexts();
        RebuildServerChoices();
        UpdateServerLabel();

        // перерисовать подписи профилей (Subtitle считается через Loc)
        _suppressSelection = true;
        ProfileMenuList.ItemsSource = null;
        ProfileMenuList.ItemsSource = _profiles;
        ProfileMenuList.SelectedItem = _current;
        _suppressSelection = false;
    }

    // ---------------------------------------------------------------- состояние экрана

    private void HideOverlays()
    {
        ResetAcknowledgement();
        ResetBsgHint();
        ResetEditionPopup();
        ResetCropEditor();
        CreatePassword.Text="";
        // another dialog replaces the server sign-in: the pending request ends as cancelled
        if(ServerLoginPanel.IsVisible && _authReply is {} pendingAuth){_authReply=null;ClearAuthFields();pendingAuth.TrySetResult(false);}
        ResetTransfer();
        _modalEpoch++;ModalLayer.Opacity=1;ModalLayer.IsHitTestVisible=true;
        LoadingPanel.IsVisible = ErrorPanel.IsVisible =
            CreatePanel.IsVisible = SettingsPanel.IsVisible = AddServerPanel.IsVisible =
            HostPanel.IsVisible = ModsPanel.IsVisible = BackupsPanel.IsVisible = JournalPanel.IsVisible = AccessPanel.IsVisible = ServerLoginPanel.IsVisible = ConfirmPanel.IsVisible = SyncPanel.IsVisible = ModalBackdrop.IsVisible = false;
    }

    /// <summary>Модальное окно поверх всего лаунчера, под ним затемнённый главный экран.</summary>
    private void ShowModal(Control panel)
    {
        CloseProfileMenu();CloseAccount();
        CenterWallpaper();
        HideOverlays();
        HomePanel.IsVisible = _ready;
        ModalBackdrop.IsVisible = true;
        panel.IsVisible = true;
        Reveal(ModalBackdrop,0);
        Reveal(panel,10);
        UpdatePlayButton();
    }

    private void ShowLoading(string title)
    {
        HideOverlays();
        PrepareConnectionContent();
        LoadingTitle.Text = title;
        LoadingDetail.Text = "";
        HomePanel.IsVisible=false;
        LoadingPanel.IsVisible = true;
    }

    private void ShowError(string text)
    {
        _lastError = text;
        ErrorText.Text = text;
        ShowModal(ErrorPanel);

        // копия ошибки в файл — чтобы человек мог просто скопировать её в комментарий
        try
        {
            File.WriteAllText(Settings.ErrorLogPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  SPT AUTH {LauncherVersionText.Text}\n\n{text}\n");
        }
        catch { /* нет прав на запись — не страшно */ }
        UpdatePlayButton();
    }

    private void ShowMain()
    {
        HideOverlays();
        HomePanel.IsVisible = true;
        UpdatePlayButton();
    }

    private void SetStatus(string? text)
    {
        text ??= Settings.Warning;
        StatusText.Text = text;
        StatusText.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void UpdatePlayButton()
    {
        bool offline=_serverState==ServerState.Offline;
        bool signIn=!offline && _ready && _authServer && !SignedIn;
        var label=_gameRunning ? Loc.T("inGame") : _busy ? R("Вход…","Signing in…") :
                offline ? R("Подключиться","Reconnect") : signIn ? R("Войти","Sign in") : _autoPlayIn>0 ? Loc.F("playOnOpenIn",_autoPlayIn) : Loc.T("play");
        PlayText.Text=label;
        PlayText.FontSize=label.Length>10?24:34;
        PlayButton.IsEnabled=!Locked && (offline || signIn || (_ready && _current is {Invalid:false}));
        if(_trayPlay!=null){_trayPlay.Header=label;_trayPlay.IsEnabled=PlayButton.IsEnabled&&!ModalBackdrop.IsVisible;}
        bool interactive=!Locked && !ModalBackdrop.IsVisible;
        Rail.IsEnabled=TopNav.IsEnabled=interactive;
        Shell.IsHitTestVisible=!ModalBackdrop.IsVisible;
        Shell.IsEnabled=!ModalBackdrop.IsVisible;
        SideAdd.IsEnabled=AccountCreate.IsEnabled=_ready;
        BackupNav.IsEnabled=interactive && Local;
        SettingsNav.IsEnabled=interactive;
        AccountButton.IsEnabled=ServerButton.IsEnabled=interactive;
        OpenModsButton.IsEnabled=interactive;
        PlayHalo.IsVisible=!offline && _ready && _current is {Invalid:false};
        // Dialogs already dim the entire scene. Editing blocks clicks, not the plate's brightness.
        bool available=offline || signIn || (_ready && _current is {Invalid:false});
        PlaySurface.Opacity=available && !_busy && !_starting && !_ending ? 1 : .45;
        if(!interactive) ClearHover();
    }

    private static Bitmap? TryLoadImage(params string[] names)
    {
        foreach (var name in names)
        {
            var path = Path.Combine(Settings.BaseDir, name);
            if (!File.Exists(path)) continue;
            try { return new Bitmap(path); }
            catch { /* битая картинка — пробуем следующую */ }
        }
        return null;
    }

    /// <summary>
    /// Текстовые файлы (.json, .log) открываем Блокнотом явно: у многих на .json
    /// висит какая-нибудь хуйня вроде Windows Media Player.
    /// </summary>
    private void OpenTextFile(string path)
    {
        if (!File.Exists(path))
        {
            SetStatus(Loc.F("fileMissing", Path.GetFileName(path)));
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path }, UseShellExecute = false })?.Dispose();
            else
                OpenPath(path);
        }
        catch
        {
            OpenPath(path);
        }
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch { /* нет браузера по умолчанию — ну и ладно */ }
    }

    private static void OpenPath(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            // нечем открыть — ну и хуй с ним
        }
    }
}
