using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System.Runtime.InteropServices;

namespace SptAuth;

public partial class MainWindow
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int length);

    // Windows 11 rounds the normal window of SPT AUTH Host with this radius. This window draws itself, so it has to do
    // the same: rounded by the system it could not fade with its content.
    private const double SystemCorner=8;

    private void SetupCorners()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        void Round()
        {
            double scale=InterfaceLayout.LayoutTransform?.Value.M11 ?? 1;
            double radius=WindowState is WindowState.Maximized or WindowState.FullScreen ? 0 : SystemCorner/scale;
            FrameLine.CornerRadius=new CornerRadius(radius);
            Stage.Clip=radius==0 ? null : new RectangleGeometry(new Rect(Stage.Bounds.Size),radius,radius);
        }
        Stage.SizeChanged+=(_,_)=>Round();
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)Round();};
        Round();
    }

    // A system shadow, rounded corners and a native border cannot fade with the client.
    private void RemoveFrame()
    {
        if(!OperatingSystem.IsWindows()||TryGetPlatformHandle() is not {HandleDescriptor:"HWND"} handle)return;
        int disable=1,noColor=unchecked((int)0xfffffffe);
        DwmSetWindowAttribute(handle.Handle,2,ref disable,sizeof(int));
        DwmSetWindowAttribute(handle.Handle,33,ref disable,sizeof(int));
        DwmSetWindowAttribute(handle.Handle,34,ref noColor,sizeof(int));
    }

    private void SetupResize()
    {
        foreach(var edge in Enum.GetValues<WindowEdge>())
        {
            var name=edge.ToString();
            bool left=name.Contains("West"),right=name.Contains("East"),up=name.Contains("North"),down=name.Contains("South");
            bool corner=(left||right)&&(up||down);
            var handle=new Border{
                Background=Brushes.Transparent,
                Width=corner?5:left||right?2:double.NaN,Height=corner?5:up||down?2:double.NaN,
                HorizontalAlignment=left?HorizontalAlignment.Left:right?HorizontalAlignment.Right:HorizontalAlignment.Stretch,
                VerticalAlignment=up?VerticalAlignment.Top:down?VerticalAlignment.Bottom:VerticalAlignment.Stretch,
                ZIndex=corner?50:49,
                Cursor=new Cursor(corner?(left==up?StandardCursorType.TopLeftCorner:StandardCursorType.TopRightCorner):
                    left||right?StandardCursorType.SizeWestEast:StandardCursorType.SizeNorthSouth)
            };
            handle.PointerPressed+=(_,e)=>{
                if(WindowState==WindowState.Normal&&e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                { e.Handled=true;BeginResizeDrag(edge,e); }
            };
            Stage.Children.Add(handle);
        }
    }
}
