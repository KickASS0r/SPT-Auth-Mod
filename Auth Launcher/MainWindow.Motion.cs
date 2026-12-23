using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace SptAuth;

public partial class MainWindow
{
    private void ClearHover()
    {
        PlayWash.Opacity=0;
        TintGlow.Opacity=.45;
    }

    private void Reveal(Control target,double offset,double from=0)
    {
        if(!AnimateInterface || !CanDraw || !target.IsEffectivelyVisible)return;
        // The end state is the normal one, including when the control is detached mid-transition.
        var first=new KeyFrame { Cue=new Cue(0),Setters={new Setter(Visual.OpacityProperty,from)} };
        var last=new KeyFrame { Cue=new Cue(1),Setters={new Setter(Visual.OpacityProperty,1d)} };
        if(offset!=0)
        {
            target.RenderTransform=new TranslateTransform();
            first.Setters.Add(new Setter(TranslateTransform.YProperty,offset));
            last.Setters.Add(new Setter(TranslateTransform.YProperty,0d));
        }
        var animation=new Animation { Duration=TimeSpan.FromMilliseconds(185), Easing=new CubicEaseOut(), Children={first,last} };
        _=animation.RunAsync(target);
    }

    private bool _isDismissing,_autoHidden,_shownBefore;
    private int _modalEpoch,_fadeEpoch;
    private PixelPoint? _returnAt;

    private async Task Fade(Control layer,double target,Func<bool> current,int milliseconds,Func<bool>? enabled=null,Action<double>? sync=null)
    {
        var from=layer.Opacity;
        if(Math.Abs(target-from)<.001)return;
        var t=Stopwatch.StartNew();
        double elapsed=0;
        while(current())
        {
            if(!CanDraw || !(enabled?.Invoke() ?? AnimateInterface))
            {
                layer.Opacity=target;
                sync?.Invoke(target);
                return;
            }
            // A cold shader or a delayed server response must not skip the entire fade.
            elapsed+=Math.Min(36,t.Elapsed.TotalMilliseconds);
            t.Restart();
            double x=Math.Min(elapsed/milliseconds,1);
            layer.Opacity=from+(target-from)*x*x*(3-2*x);
            sync?.Invoke(layer.Opacity);
            if(x>=1)break;
            await Task.Delay(12);
        }
    }

    private async void Dismiss(Action finish)=>await DismissAsync(finish);

    private async Task DismissAsync(Action finish)
    {
        if(_isDismissing)return;
        _isDismissing=true;
        var epoch=_modalEpoch;
        ModalLayer.IsHitTestVisible=false;
        try
        {
            await Fade(ModalLayer,0,()=>epoch==_modalEpoch,185);
            if(epoch==_modalEpoch)finish();
        }
        finally
        {
            _isDismissing=false;
            ModalLayer.Opacity=1;
            ModalLayer.IsHitTestVisible=true;
        }
    }

    int _sheetEpoch;
    void OpenAccount()
    {
        if(Locked||ModalBackdrop.IsVisible)return;
        CenterWallpaper();
        var id=++_sheetEpoch;
        if(!AccountOverlay.IsVisible)AccountPopup.Opacity=0;
        AccountOverlay.IsVisible=AccountOverlay.IsHitTestVisible=true;
        _=Fade(AccountPopup,1,()=>id==_sheetEpoch,170);
    }
    async void CloseAccount()
    {
        if(!AccountOverlay.IsVisible||!AccountOverlay.IsHitTestVisible)return;
        var id=++_sheetEpoch;
        AccountOverlay.IsHitTestVisible=false;
        await Fade(AccountPopup,0,()=>id==_sheetEpoch,150);
        if(id==_sheetEpoch)AccountOverlay.IsVisible=false;
    }

    private nint WindowMessage(nint hwnd,uint message,nint command,nint data,ref bool handled)
    {
        if(message==0x112 && (command&0xfff0)==0xf020 && !_ending && !_minimizing && WindowState!=WindowState.Minimized)
        {
            handled=true;
            _=FadeAwayAsync(false);
        }
        return 0;
    }
    bool _minimizing;
    private void SetupFades()
    {
        SetupResize();
        SetupCorners();
        LoadingPanel.PropertyChanged+=(_,e)=>{if(e.Property==IsVisibleProperty)UpdateSpinner();};
        PropertyChanged+=(_,e)=>{
            if(e.Property!=WindowStateProperty && e.Property!=IsVisibleProperty)return;
            Stage.IsVisible=CanDraw;
            UpdateSpinner();
            if(!CanDraw)
            {
                _motionTimer.Stop();
                _aimX=_aimY=_drift.X=_drift.Y=0;
            }
        };
        Stage.Opacity=0;
        Opened+=(_,_)=>{
            if(_shownBefore)return;
            _shownBefore=true;
            RemoveFrame();
            WindowStartupLocation=WindowStartupLocation.Manual;
            if(TryGetPlatformHandle()?.HandleDescriptor=="HWND")
                Win32Properties.AddWndProcHookCallback(this,WindowMessage);
            BeginStartupReveal();
        };
        PropertyChanged+=(_,e)=>{
            if(e.Property==WindowStateProperty && WindowState==WindowState.Minimized)
            {
                _fadeEpoch++;Stage.Opacity=0;CenterWallpaper();
            }
            if(e.Property==WindowStateProperty && e.OldValue is WindowState.Minimized &&
                WindowState!=WindowState.Minimized && IsVisible && !_ending)
            {
                Stage.Opacity=0;
                _=FadeStageAsync(1);
            }
        };
    }

    int _connectionEpoch;
    Transitions? _playTransitions;
    bool _waitingForConnection;

    private void SetConnectionOpacity(double value)
    {
        // Animate persistent containers so rebuilding profile rows cannot restart the fade.
        LogoImage.Opacity=LogoText.Opacity=_settings.HideLoadingLogo?value:1;
        ProfilesHeading.Opacity=ProfilesPane.Opacity=AccountButton.Opacity=
            HomePanel.Opacity=LaunchBar.Opacity=value;
        ProfilesPane.IsHitTestVisible=AccountButton.IsHitTestVisible=
            HomePanel.IsHitTestVisible=LaunchBar.IsHitTestVisible=value>.1;
    }

    private void PrepareConnectionContent()
    {
        ++_connectionEpoch;
        if(!_waitingForConnection)_playTransitions=PlaySurface.Transitions;
        _waitingForConnection=true;
        PlaySurface.Transitions=null;
        LoadingPanel.Opacity=1;
        SetConnectionOpacity(0);
    }

    private void RevealConnectionContent()
    {
        if(!_waitingForConnection)return;
        _waitingForConnection=false;
        PlaySurface.Transitions=_playTransitions;
        _playTransitions=null;
        var epoch=_connectionEpoch;
        if(!AnimateEntry || !IsVisible || WindowState==WindowState.Minimized || _ending)
        {
            SetConnectionOpacity(1);
            return;
        }
        var clock=new Stopwatch();
        double elapsed=0;
        void Frame(TimeSpan timestamp)
        {
            if(epoch!=_connectionEpoch)return;
            if(!AnimateEntry || !IsVisible || WindowState==WindowState.Minimized || _ending)
            {
                SetConnectionOpacity(1);
                return;
            }
            elapsed+=Math.Min(clock.Elapsed.TotalMilliseconds,28);
            clock.Restart();
            var t=Math.Min(elapsed/440,1);
            SetConnectionOpacity(t*t*(3-2*t));
            if(t<1)RequestAnimationFrame(Frame);
        }
        RequestAnimationFrame(Frame);
    }

    private void BeginStartupReveal()
    {
        var epoch=++_fadeEpoch;
        if(!AnimateWindow){Stage.Opacity=1;return;}
        // A zero-opacity subtree can be skipped by the renderer. Submit the entire
        // scene below one alpha step before advancing the first visible frame.
        const double initial=.001;
        Stage.Opacity=initial;
        var clock=new Stopwatch();
        double elapsed=0;
        void Frame(TimeSpan timestamp)
        {
            if(epoch!=_fadeEpoch || !IsVisible || WindowState==WindowState.Minimized)return;
            if(!AnimateWindow){Stage.Opacity=1;return;}
            if(clock.IsRunning)
            {
                // Never catch up by jumping over frames after cold font/image uploads.
                elapsed+=Math.Min(clock.Elapsed.TotalMilliseconds,24);
                var t=Math.Min(elapsed/520,1);
                Stage.Opacity=initial+(1-initial)*t*t*(3-2*t);
                if(t>=1)return;
            }
            clock.Restart();
            RequestAnimationFrame(Frame);
        }
        RequestAnimationFrame(Frame);
    }

    private async Task<bool> FadeStageAsync(double target)
    {
        var id=++_fadeEpoch;
        await Fade(Stage,target,()=>id==_fadeEpoch,235,()=>AnimateWindow);
        return id==_fadeEpoch;
    }

    private async Task FadeAwayAsync(bool tray,bool forGame=false)
    {
        if(!IsVisible || _ending)return;
        CloseProfileMenu();CloseAccount();CenterWallpaper();
        if(WindowState==WindowState.Minimized)
        {
            if(tray){++_fadeEpoch;Stage.Opacity=0;Hide();}
            return;
        }
        _autoHidden=forGame;
        _returnAt=WindowState==WindowState.Normal ? Position : null;
        if(!await FadeStageAsync(0))return;
        if(tray)Hide();
        else
        {
            _minimizing=true;
            try{WindowState=WindowState.Minimized;}
            finally{_minimizing=false;}
        }
    }

    private void ShowFromTray()
    {
        _autoHidden=false;
        if(!IsVisible)
        {
            Stage.Opacity=0;
            if(_returnAt is {} at)Position=at;
            Show();
        }
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        _=FadeStageAsync(1);
        Activate();
    }

    private void ReturnFromGame()
    {
        if(_autoHidden)ShowFromTray();
    }

    private async Task FollowGameAsync(Process launched)
    {
        bool minimize=_settings.MinimizeOnLaunch && IsVisible && WindowState!=WindowState.Minimized;
        var timer=Stopwatch.StartNew();
        while(!launched.HasExited)
        {
            if(minimize && timer.Elapsed.TotalSeconds<90)
            {
                launched.Refresh();
                if(OperatingSystem.IsWindows()?launched.MainWindowHandle!=IntPtr.Zero:Services.LinuxGame.Running(_settings.ResolveGamePath(),window:true))
                {
                    if(IsVisible && WindowState!=WindowState.Minimized)
                        await FadeAwayAsync(true,true);
                    minimize=false;
                }
                await Task.Delay(300);
            }
            else if(OperatingSystem.IsWindows())await launched.WaitForExitAsync();
            else await Task.Delay(800); // WaitForExitAsync would also wait for Wine's helpers, which keep the output open
        }
        if(!OperatingSystem.IsWindows() && launched.ExitCode!=0 && timer.Elapsed.TotalSeconds<60 && !Services.ModManager.GameRunning(_settings.ResolveGamePath()))
            throw new IOException(Loc.F("linuxStartFailed",launched.ExitCode,Services.LinuxGame.LogPath));
        // Some bootstrappers hand off to another EFT process.
        do
        {
            while(Services.ModManager.GameRunning(_settings.ResolveGamePath()))await Task.Delay(800);
            if(!_settings.ExitAfterGame)return;
            // The server is about to be stopped: leave a gap between two EFT processes enough time.
            await Task.Delay(3000);
        }
        while(Services.ModManager.GameRunning(_settings.ResolveGamePath()));
    }
}
