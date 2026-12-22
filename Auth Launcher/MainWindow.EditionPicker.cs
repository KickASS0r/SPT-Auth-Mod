using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SptAuth;

public partial class MainWindow
{
    private int _editionEpoch;
    private bool _editionClosing;
    private object? _editionBeforeOpen;

    private void SetupEditionPicker()
    {
        EditionBox.SelectionChanged+=(_,_)=>{
            var edition=EditionBox.SelectedItem as string;
            EditionValue.Text=edition??Loc.T("edition");
            EditionDescription.Text=edition!=null && _editions.TryGetValue(edition,out var description)?description:"";
            if(EditionPopup.IsOpen)Reveal(EditionDescription,0,.5);
        };
        EditionToggle.Click+=async (_,_)=>{
            if(EditionPopup.IsOpen){await CloseEditionsAsync();return;}
            if(EditionBox.ItemCount==0 || _isDismissing || Locked)return;
            _editionBeforeOpen=EditionBox.SelectedItem;
            EditionDrop.Width=EditionToggle.Bounds.Width;
            EditionDrop.Opacity=0;
            EditionPopup.IsOpen=true;
            var epoch=++_editionEpoch;
            EditionBox.Focus();
            await Fade(EditionDrop,1,()=>epoch==_editionEpoch && EditionPopup.IsOpen,150);
        };
        EditionBox.AddHandler(PointerReleasedEvent,async (_,e)=>{
            if(!EditionPopup.IsOpen || _editionClosing || e.InitialPressMouseButton!=MouseButton.Left)return;
            if(e.Source is not Control source ||
               Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ListBoxItem>(source,includeSelf:true)==null)return;
            await CloseEditionsAsync();
            if(CreatePanel.IsVisible)EditionToggle.Focus();
        },RoutingStrategies.Bubble,true);
        EditionBox.KeyDown+=async (_,e)=>{
            if(e.Key!=Key.Enter && e.Key!=Key.Escape)return;
            e.Handled=true;
            if(e.Key==Key.Escape)EditionBox.SelectedItem=_editionBeforeOpen;
            await CloseEditionsAsync();
            if(CreatePanel.IsVisible)EditionToggle.Focus();
        };
        AddHandler(PointerPressedEvent,(_,e)=>{
            if(!EditionPopup.IsOpen || _editionClosing)return;
            var point=e.GetPosition(EditionToggle);
            var insidePopup=new Rect(EditionDrop.Bounds.Size).Contains(e.GetPosition(EditionDrop));
            if(!insidePopup && !new Rect(EditionToggle.Bounds.Size).Contains(point))_=CloseEditionsAsync();
        },RoutingStrategies.Tunnel,true);
    }

    private async Task CloseEditionsAsync()
    {
        if(!EditionPopup.IsOpen || _editionClosing)return;
        _editionClosing=true;
        var epoch=++_editionEpoch;
        await Fade(EditionDrop,0,()=>epoch==_editionEpoch && EditionPopup.IsOpen,145);
        if(epoch==_editionEpoch)ResetEditionPopup();
    }

    private void ResetEditionPopup()
    {
        ++_editionEpoch;
        EditionPopup.IsOpen=false;
        _editionClosing=false;
    }
}
