using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SptAuth;
public partial class MainWindow
{
    int _profileEpoch;
    void SetupProfileMenu()
    {
        ProfileOverlay.AddHandler(PointerPressedEvent,(_,e)=>{
            if(ProfilePopup.Bounds.Contains(e.GetPosition(ProfileOverlay)))return;
            e.Handled=true;
            CloseProfileMenu();
        },RoutingStrategies.Tunnel);
        KeyDown+=(_,e)=>{
            if(e.Key==Key.Escape && ProfileOverlay.IsVisible){e.Handled=true;CloseProfileMenu();}
        };
        Deactivated+=(_,_)=>CloseProfileMenu();
        SizeChanged+=(_,_)=>CloseProfileMenu();
    }
    void OpenProfileMenu(StackPanel commands,Point point)
    {
        CenterWallpaper();
        int id=++_profileEpoch;
        ProfilePopup.Child=commands;
        ProfileOverlay.IsVisible=ProfileOverlay.IsHitTestVisible=true;
        var overlay=Stage.Bounds.Size;
        ProfilePopup.Measure(overlay);
        Canvas.SetLeft(ProfilePopup,Math.Clamp(point.X,8,Math.Max(8,overlay.Width-ProfilePopup.DesiredSize.Width-8)));
        Canvas.SetTop(ProfilePopup,Math.Clamp(point.Y,34,Math.Max(34,overlay.Height-ProfilePopup.DesiredSize.Height-8)));
        ProfilePopup.Opacity=0;
        _=Fade(ProfilePopup,1,()=>id==_profileEpoch,155);
    }
    async void CloseProfileMenu()
    {
        if(!ProfileOverlay.IsVisible||!ProfileOverlay.IsHitTestVisible)return;
        int id=++_profileEpoch;
        ProfileOverlay.IsHitTestVisible=false;
        await Fade(ProfilePopup,0,()=>id==_profileEpoch,150);
        if(id!=_profileEpoch)return;
        ProfileOverlay.IsVisible=false;
        ProfilePopup.Child=null;
    }
}
