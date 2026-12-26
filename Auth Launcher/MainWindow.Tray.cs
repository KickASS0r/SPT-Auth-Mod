using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Иконка в трее. Крестик (если включено в настройках) прячет окно в трей, а не закрывает лаунчер:
/// сервер продолжает работать. По-настоящему лаунчер закрывается через «Выйти» в трее
/// или «Закрыть лаунчер» в меню аккаунта.
/// </summary>
public partial class MainWindow
{
    private TrayIcon? _tray;
    private NativeMenuItem? _trayOpen;
    private NativeMenuItem? _trayPlay;
    private NativeMenuItem? _trayExit;
    private bool _reallyClosing;

    private void SetupTray()
    {
        _trayOpen = new NativeMenuItem();
        _trayOpen.Click += (_, _) => ShowFromTray();

        _trayPlay = new NativeMenuItem();
        _trayPlay.Click += async (_, _) =>
        {
            ShowFromTray(); // чтобы было видно ошибки, если что-то пойдёт не так
            await PlayAsync();
        };

        _trayExit = new NativeMenuItem();
        _trayExit.Click += (_, _) => ExitForReal();

        var menu = new NativeMenu();
        menu.Add(_trayOpen);
        menu.Add(_trayPlay);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_trayExit);

        using var iconStream = AssetLoader.Open(new Uri("avares://SPT.Auth.Launcher/assets/icon.ico"));
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(iconStream),
            ToolTipText = "SPT AUTH",
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowFromTray();

        if (Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons { _tray });

        UpdateTrayTexts();
    }

    private void UpdateTrayTexts()
    {
        if (_trayOpen is null || _trayPlay is null || _trayExit is null) return;
        _trayOpen.Header = Loc.T("trayOpen");
        _trayPlay.Header = Loc.T("trayPlay");
        _trayExit.Header = Loc.T("trayExit");
    }

    /// <summary>Закрыть лаунчер по-настоящему, мимо трея.</summary>
    private void ExitForReal()
    {
        _reallyClosing = true;
        Close();
    }

    private bool _exitAfterGame;

    /// <summary>
    /// Setting "ExitAfterGame": same shutdown as ExitForReal, but the window stays hidden and nothing is asked.
    /// It only comes back when the server did not confirm its shutdown.
    /// </summary>
    private void ExitAfterGame()
    {
        _exitAfterGame = true;
        ExitForReal();
    }

    private bool IsGameRunning() => _gameRunning || ModManager.GameRunning(_settings.ResolveGamePath());
    private bool _approvedClose;
    private bool _confirmingExit;

    private int _shutdownNoticeEpoch;

    private void NotifyShutdown(string message,bool dismissible) => _=RevealShutdownNotice(message,dismissible);

    private async Task RevealShutdownNotice(string message,bool dismissible)
    {
        var epoch=++_shutdownNoticeEpoch;
        bool alreadyShown=ShutdownNotice.IsVisible && CanDraw;
        ShutdownText.Text=message;
        ShutdownNotice.Opacity=alreadyShown?ShutdownNotice.Opacity:0;
        ShutdownNotice.IsVisible=true;
        if(!CanDraw)ShowFromTray();
        ShutdownBlocker.IsVisible=!dismissible;
        DismissShutdownNotice.IsVisible=dismissible;
        await Fade(ShutdownNotice,1,()=>epoch==_shutdownNoticeEpoch && ShutdownNotice.IsVisible,185);
        if(dismissible && epoch==_shutdownNoticeEpoch)DismissShutdownNotice.Focus();
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        var userClose=e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined;
        if(userClose && !_approvedClose)
        {
            e.Cancel=true;
            bool afterGame=_exitAfterGame;
            _exitAfterGame=false;
            bool really=_reallyClosing;
            _reallyClosing=false; // also when this attempt ends here: the next click on X asks the setting again
            if(_ending || _confirmingExit)return;
            if(!really && _settings.CloseToTray)
            {
                ShutdownNotice.IsVisible=false;
                await FadeAwayAsync(true);
                return;
            }
            if(IsGameRunning())
            {
                NotifyShutdown(Loc.T("exitGameRunning"),true);
                return;
            }
            if(_authReply!=null && !_authBusy && !_isDismissing)
            {
                // the sign-in window only waits for the player: closing answers it with "cancel"
                _confirmingExit=true;
                try
                {
                    ShowMain();
                    for(int i=0;i<20 && Locked;i++)await Task.Delay(50);
                }
                finally{_confirmingExit=false;}
            }
            if(Locked || _isDismissing || _savingBackup)
            {
                NotifyShutdown(Loc.T("exitOperationInProgress"),true);
                return;
            }

            // after a game a server started elsewhere (e.g. SPT AUTH Host) simply keeps running, without a question
            if(!afterGame && Local && !_server.StartedByUs && _serverState==ServerState.Online)
            {
                _confirmingExit=true;
                try
                {
                    if(!IsVisible || WindowState==WindowState.Minimized)ShowFromTray();
                    ShutdownNotice.IsVisible=false;
                    if(!await Confirm(Loc.T("externalExitTitle"),Loc.T("externalExitBody"),Loc.T("trayExit")))return;
                    if(Locked || IsGameRunning())
                    {
                        NotifyShutdown(Loc.T(IsGameRunning()?"exitGameRunning":"exitOperationInProgress"),true);
                        return;
                    }
                }
                finally{_confirmingExit=false;}
            }

            _ending=true;
            UpdatePlayButton();
            try
            {
                if(_server.StartedByUs)
                {
                    if(!afterGame || CanDraw)await RevealShutdownNotice(Loc.T("waitingForServerStop"),false);
                    await StopOwned();
                }
                if(IsVisible)await FadeStageAsync(0);
                if(!Local || _serverState==ServerState.Online)await LeaveServerAsync(_api);
                _approvedClose=true;
                Avalonia.Threading.Dispatcher.UIThread.Post(Close);
            }
            catch(Exception ex)
            {
                ShutdownNotice.IsVisible=false;
                ShutdownBlocker.IsVisible=false;
                NotifyShutdown(Loc.F("exitServerStopFailed",ex.Message),true);
            }
            finally
            {
                if(!_approvedClose){_ending=false;UpdatePlayButton();}
            }
            return;
        }
        _server.CleanUp();
        if (_tray is not null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
            _tray = null;
        }
    }
}
