namespace SptAuth;

public partial class MainWindow
{
    private (double Zoom,double X,double Y) _cropBeforeEdit;
    private bool _closingCrop;

    private void ShowCropEditor()
    {
        if(!SettingsPanel.IsVisible || !LookPane.IsVisible || _isDismissing || CropEditor.IsVisible)return;
        _cropBeforeEdit=(_zoom,_cropX,_cropY);
        CompactPreviewHost.Child=null;
        LargePreviewHost.Child=CropFrame;
        CropZone.IsHitTestVisible=true;
        SettingsPanel.IsHitTestVisible=false;
        SettingsPanel.IsVisible=false;
        CropEditor.Opacity=1;
        CropEditor.IsVisible=true;
        ArrangeWallpaper();
        Reveal(CropEditor,8);
        ApplyCrop.Focus();
    }

    private async Task CloseCropEditor(bool apply)
    {
        if(!CropEditor.IsVisible || _closingCrop)return;
        _closingCrop=true;
        CropEditor.IsHitTestVisible=false;
        var epoch=_modalEpoch;
        await Fade(CropEditor,0,()=>epoch==_modalEpoch && CropEditor.IsVisible,175);
        if(epoch!=_modalEpoch)return;
        if(!apply)(_zoom,_cropX,_cropY)=_cropBeforeEdit;
        ResetCropEditor();
        SettingsPanel.IsVisible=true;
        ArrangeWallpaper();
        Reveal(SettingsPanel,0);
        OpenCropEditor.Focus();
    }

    private void ResetCropEditor()
    {
        if(!CropEditor.IsVisible)return;
        CropEditor.IsVisible=false;
        CropEditor.Opacity=1;
        CropEditor.IsHitTestVisible=true;
        _closingCrop=false;
        _drag=null;
        CropZone.IsHitTestVisible=false;
        LargePreviewHost.Child=null;
        CompactPreviewHost.Child=CropFrame;
        SettingsPanel.IsHitTestVisible=true;
    }
}
