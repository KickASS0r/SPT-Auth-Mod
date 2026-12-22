using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SptAuth;

public partial class MainWindow
{
    private const double BaseMinWidth=1080;
    private const double BaseMinHeight=610;
    private static readonly int[] ScalePresets=[60,70,80,90,100,110,125,140,150];
    private double _appliedInterfaceScale=1;
    private bool _applyingInterfaceScale;
    private bool _scaleCheckQueued;

    private sealed record ScaleChoice(int Percent)
    {
        public override string ToString()=>Percent+"%";
    }

    private int SelectedInterfaceScale => (InterfaceScaleBox.SelectedItem as ScaleChoice)?.Percent ?? _settings.InterfaceScalePercent;

    private void SetupInterfaceScale()
    {
        Opened+=(_,_)=>ApplyInterfaceScale();
        PositionChanged+=(_,_)=>QueueScaleCheck();
        ScalingChanged+=(_,_)=>QueueScaleCheck();
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)QueueScaleCheck();};
        Screens.Changed+=OnScreenConfigurationChanged;
        Closed+=(_,_)=>Screens.Changed-=OnScreenConfigurationChanged;
        InterfaceScaleBox.SelectionChanged+=(_,_)=>UpdateInterfaceScaleNote();
    }

    private void OnScreenConfigurationChanged(object? sender,EventArgs e)=>QueueScaleCheck();

    private void QueueScaleCheck()
    {
        if(_applyingInterfaceScale || _scaleCheckQueued)return;
        _scaleCheckQueued=true;
        Dispatcher.UIThread.Post(()=>{
            _scaleCheckQueued=false;
            if(IsVisible && WindowState!=WindowState.Minimized)ApplyInterfaceScale();
        },DispatcherPriority.Background);
    }

    private void ReadInterfaceScale()
    {
        var choices=ScalePresets.Append(_settings.InterfaceScalePercent).Distinct().Order()
            .Select(value=>new ScaleChoice(value)).ToArray();
        InterfaceScaleBox.ItemsSource=choices;
        InterfaceScaleBox.SelectedItem=choices.First(choice=>choice.Percent==_settings.InterfaceScalePercent);
        UpdateInterfaceScaleNote();
    }

    private Screen? CurrentScreen()=>Screens.ScreenFromWindow(this)??Screens.Primary;

    private static Size WorkSize(Screen? screen)
    {
        if(screen==null || screen.Scaling<=0)return new Size(double.PositiveInfinity,double.PositiveInfinity);
        return new Size(Math.Max(20,screen.WorkingArea.Width/screen.Scaling-12),
                        Math.Max(20,screen.WorkingArea.Height/screen.Scaling-12));
    }

    private static double EffectiveScale(int percent,Size work)
    {
        double available=Math.Min(work.Width/BaseMinWidth,work.Height/BaseMinHeight);
        // Floor to a whole percent so native size rounding does not move a footer off-screen.
        return Math.Min(percent/100d,Math.Max(.01,Math.Floor(available*100)/100));
    }

    private void UpdateInterfaceScaleNote()
    {
        var percent=SelectedInterfaceScale;
        var applied=(int)Math.Round(EffectiveScale(percent,WorkSize(CurrentScreen()))*100);
        InterfaceScaleNote.Text=applied<percent
            ?Loc.F("interfaceScaleLimited",applied):Loc.T("interfaceScaleHelp");
    }

    private void ApplyInterfaceScale()
    {
        if(_applyingInterfaceScale)return;
        _applyingInterfaceScale=true;
        try
        {
            var screen=CurrentScreen();
            var work=WorkSize(screen);
            var scale=EffectiveScale(_settings.InterfaceScalePercent,work);
            var beforeWidth=double.IsFinite(Width)?Width:Bounds.Width;
            var beforeHeight=double.IsFinite(Height)?Height:Bounds.Height;
            double minWidth=BaseMinWidth*scale;
            double minHeight=BaseMinHeight*scale;
            bool changed=Math.Abs(scale-_appliedInterfaceScale)>.0001;
            var width=Math.Clamp(beforeWidth/_appliedInterfaceScale*scale,minWidth,work.Width);
            var height=Math.Clamp(beforeHeight/_appliedInterfaceScale*scale,minHeight,work.Height);

            if(changed)
            {
                InterfaceLayout.LayoutTransform=scale==1?null:new ScaleTransform(scale,scale);
                _appliedInterfaceScale=scale;
                MinWidth=minWidth;
                MinHeight=minHeight;
            }

            if(WindowState==WindowState.Normal && (Math.Abs(beforeWidth-width)>.5 || Math.Abs(beforeHeight-height)>.5))
            {
                Width=width;
                Height=height;
                if(screen!=null)
                {
                    var area=screen.WorkingArea;
                    var dpi=screen.Scaling;
                    var oldPosition=Position;
                    int x=oldPosition.X+(int)Math.Round((beforeWidth-width)*dpi/2);
                    int y=oldPosition.Y+(int)Math.Round((beforeHeight-height)*dpi/2);
                    Position=new PixelPoint(
                        Math.Clamp(x,area.X,Math.Max(area.X,area.Right-(int)Math.Ceiling(width*dpi))),
                        Math.Clamp(y,area.Y,Math.Max(area.Y,area.Bottom-(int)Math.Ceiling(height*dpi))));
                }
            }
            if(SettingsPanel.IsVisible)UpdateInterfaceScaleNote();
        }
        finally{_applyingInterfaceScale=false;}
    }
}
