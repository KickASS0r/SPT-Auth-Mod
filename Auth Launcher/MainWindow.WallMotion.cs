using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using System.Diagnostics;

namespace SptAuth;
public partial class MainWindow
{
    double _zoom=1,_cropX,_cropY;
    Point? _drag;
    double _aimX,_aimY;
    readonly DispatcherTimer _motionTimer=new(){Interval=TimeSpan.FromMilliseconds(15)};
    readonly Stopwatch _motionClock=new();

    void SetupWallpaperMotion()
    {
        WallCanvas.RenderTransform=_drift;
        HeaderImage.RenderTransform=_drift;
        WallCanvas.SizeChanged+=(_,_)=>ArrangeWallpaper();
        CropFrame.SizeChanged+=(_,_)=>ArrangeWallpaper();
        CropZone.SizeChanged+=(_,_)=>ArrangeWallpaper();
        ResetCrop.Click+=(_,_)=>ResetFraming();
        CropZone.PointerWheelChanged+=(_,e)=>{
            if(WallPreview.Source==null)return;
            var point=e.GetPosition(CropZone);
            var (preview,sidebar)=PreviewScene();
            var next=Math.Clamp(_zoom*Math.Pow(1.12,e.Delta.Y),1,4);
            var (dx,dy)=Overflow();
            var ratio=next/_zoom;
            _zoom=next;
            var (nx,ny)=Overflow();
            _cropX=Fraction(_cropX*dx*ratio+(point.X-sidebar-preview.Width/2)*(1-ratio),nx);
            _cropY=Fraction(_cropY*dy*ratio+(point.Y-CropZone.Bounds.Height/2)*(1-ratio),ny);
            ArrangeWallpaper();e.Handled=true;
        };
        CropZone.PointerPressed+=(_,e)=>{
            if(!e.GetCurrentPoint(CropZone).Properties.IsLeftButtonPressed)return;
            _drag=e.GetPosition(CropZone);e.Pointer.Capture(CropZone);e.Handled=true;
        };
        CropZone.PointerMoved+=(_,e)=>{
            if(_drag is not {} previous)return;
            var point=e.GetPosition(CropZone);_drag=point;
            var (dx,dy)=Overflow();
            _cropX=Fraction(_cropX*dx+point.X-previous.X,dx);
            _cropY=Fraction(_cropY*dy+point.Y-previous.Y,dy);
            ArrangeWallpaper();
        };
        CropZone.PointerReleased+=(_,e)=>{_drag=null;e.Pointer.Capture(null);};
        CropZone.PointerCaptureLost+=(_,_)=>_drag=null;
        PointerMoved+=(_,e)=>{
            if(!_settings.Animations||!_settings.Motion||!BackgroundImage.IsVisible||_gameRunning||ModalBackdrop.IsVisible||ProfileOverlay.IsVisible||AccountOverlay.IsVisible)return;
            var p=e.GetPosition(Stage);
            Aim(6-12*p.X/Math.Max(1,Stage.Bounds.Width),5-10*p.Y/Math.Max(1,Stage.Bounds.Height));
        };
        PointerExited+=(_,_)=>CenterWallpaper();
        Deactivated+=(_,_)=>CenterWallpaper();
        Closed+=(_,_)=>_motionTimer.Stop();
        _motionTimer.Tick+=(_,_)=>{
            var blend=1-Math.Exp(-Math.Min(40,_motionClock.Elapsed.TotalMilliseconds)/100);
            _motionClock.Restart();
            if(!IsVisible||WindowState==WindowState.Minimized){_aimX=_aimY=0;blend=1;}
            _drift.X+=(_aimX-_drift.X)*blend;
            _drift.Y+=(_aimY-_drift.Y)*blend;
            if(Math.Abs(_drift.X-_aimX)+Math.Abs(_drift.Y-_aimY)<.025)
            { _drift.X=_aimX;_drift.Y=_aimY;_motionTimer.Stop(); }
        };
    }
    static double Fraction(double offset,double range)=>range<=.01?0:Math.Clamp(offset/range,-1,1);
    void CenterWallpaper()=>Aim(0,0);
    void Aim(double x,double y)
    {
        _aimX=x;_aimY=y;
        if(!_motionTimer.IsEnabled && (_drift.X!=x||_drift.Y!=y))
        { _motionClock.Restart();_motionTimer.Start(); }
    }
    void ResetFraming(){_zoom=1;_cropX=_cropY=0;ArrangeWallpaper();}
    (double,double) Overflow()
    {
        if(WallPreview.Source==null)return (0,0);
        var (preview,_)=PreviewScene();
        var rect=ImageRect(WallPreview,preview,_zoom,0,0,3);
        return (Math.Max(0,-rect.X-3),Math.Max(0,-rect.Y-3));
    }
    static Rect ImageRect(Image image,Size box,double zoom,double x,double y,double bleed)
    {
        if(image.Source?.Size is not {} source || source.Width<=0 || source.Height<=0)return default;
        double scale=zoom*Math.Max((box.Width+2*bleed)/source.Width,(box.Height+2*bleed)/source.Height);
        var size=source*scale;
        return new Rect((box.Width-size.Width)*(1-x)/2-bleed*x,(box.Height-size.Height)*(1-y)/2-bleed*y,size.Width,size.Height);
    }
    private (Size Scene,double Sidebar) PreviewScene()
    {
        double rail=RailBack.Bounds.Width;
        double fullWidth=WallCanvas.Bounds.Width+rail;
        double inset=fullWidth>0?CropZone.Bounds.Width*rail/fullWidth:0;
        return (new Size(Math.Max(0,CropZone.Bounds.Width-inset),CropZone.Bounds.Height),inset);
    }

    void ArrangeWallpaper()
    {
        static void Place(Image image,Rect r)
        {
            image.Width=r.Width;image.Height=r.Height;
            Canvas.SetLeft(image,r.Left);Canvas.SetTop(image,r.Top);
        }
        var a=WallCanvas.Bounds.Size;
        var real=ImageRect(BackgroundImage,a,_settings.Zoom,_settings.CropX,_settings.CropY,8);
        Place(BackgroundImage,real);Place(HeaderImage,real);
        if(!LookPane.IsVisible || (!SettingsPanel.IsVisible && !CropEditor.IsVisible))return;
        if(CropZone.Parent is Border frame && a.Height>0 && frame.Bounds.Height>2 && frame.Bounds.Width>2)
        {
            var fullWidth=a.Width+RailBack.Bounds.Width;
            var k=Math.Min((frame.Bounds.Width-2)/fullWidth,(frame.Bounds.Height-2)/a.Height);
            CropZone.Width=fullWidth*k;CropZone.Height=a.Height*k;
            PreviewLayout.ColumnDefinitions[0].Width=new GridLength(840*RailBack.Bounds.Width/fullWidth);
        }
        var (preview,sidebar)=PreviewScene();
        var rect=ImageRect(WallPreview,preview,_zoom,_cropX,_cropY,3);
        Place(WallPreview,new Rect(rect.X+sidebar,rect.Y,rect.Width,rect.Height));
        LogoPreview.Margin=new Thickness(sidebar+12,12,12,12);
        PlayPreview.Width=Math.Clamp(preview.Width*.27,70,165);
        WallLabel.Text=Loc.Message("Preview");
    }
}
