using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace SptAuth;

public partial class MainWindow
{
    private static readonly string[] Glows=["off","auto","teal","classic","midnight"];
    private string ChosenGlow=>GlowBox.SelectedIndex is >=0 and <5 ? Glows[GlowBox.SelectedIndex] : "off";
    private bool _buildingLook;
    private string? _draftPath;
    private Bitmap? _draftWall;
    private Bitmap? _userWall;
    private string? _loadedPath;
    private Bitmap? _legacy;
    private Bitmap? DefaultWall(bool legacy)=> (legacy?(_legacy??=TryLoadImage("background.jpg","background.png","background.webp")):null)??Art("main_art.jpg");

    private void UpdateIndicator()
    {
        StatusImage.Source=_serverState switch{
            ServerState.Online=>Art("status_green.png"),
            ServerState.Offline=>Art("status_red.png"),
            _=>null};
        StatusDot.IsVisible=StatusImage.Source==null;
        ToolTip.SetTip(StatusLabel,_settings.CurrentAddress);
    }

    private static Bitmap DecodeWallpaper(string file)
    {
        using var stream=File.OpenRead(file);
        if(stream.Length>64*1024*1024)throw new InvalidDataException(Loc.Message("Maximum 64 MB"));
        using var decoder=SkiaSharp.SKCodec.Create(stream);
        if(decoder==null || decoder.Info.Width<1 || decoder.Info.Height<1 ||
            (long)decoder.Info.Width*decoder.Info.Height>64000000 || Math.Max(decoder.Info.Width,decoder.Info.Height)>16384)
            throw new InvalidDataException(Loc.Message("Invalid or oversized image"));
        int width=decoder.Info.Width;
        using var input=File.OpenRead(file);
        return width>3840 ? Bitmap.DecodeToWidth(input,3840) : new Bitmap(input);
    }

    private void SetWallpaper(string? path)
    {
        var old=_userWall;
        if(path!=_loadedPath||_userWall==null||(_draftWall!=null && _draftWall!=old && path==_draftPath))
        {
            _userWall=null;
            if(!string.IsNullOrWhiteSpace(path))
            {
                try { _userWall=path==_draftPath && _draftWall!=null ? _draftWall : DecodeWallpaper(path); }
                catch(Exception){ /* Missing custom wallpaper falls back to the built-in art. */ }
            }
            _loadedPath=path;
        }
        BackgroundImage.Source=_userWall??DefaultWall(path==null);
        BackgroundImage.IsVisible=BackgroundTint.IsVisible=BackgroundShade.IsVisible=BackgroundImage.Source!=null;
        WallPreview.Source=null;
        if(_draftWall!=_userWall && _draftWall!=old)_draftWall?.Dispose();
        _draftWall=null;
        if(old!=_userWall)old?.Dispose();
    }

    private void SetGlow(string choice)
    {
        string glow=choice=="auto"?AppTheme.Current:choice;
        var hue=glow switch { "teal"=>"65F4CA","classic"=>"FFC671","midnight"=>"82AFFF",_=>null };
        IBrush? brush=hue==null?null:new RadialGradientBrush
        {
            Center=new RelativePoint(.50,.50,RelativeUnit.Relative),
            GradientOrigin=new RelativePoint(.50,.50,RelativeUnit.Relative),
            RadiusX=new RelativeScalar(.50,RelativeUnit.Relative),RadiusY=new RelativeScalar(.50,RelativeUnit.Relative),
            GradientStops={
                new GradientStop(Color.Parse("#E6"+hue),0),
                new GradientStop(Color.Parse("#A8"+hue),.43),
                new GradientStop(Color.Parse("#33"+hue),.66),
                new GradientStop(Color.Parse("#00"+hue),1)}
        };
        TintGlow.Background=PreviewTint.Background=brush;
        TintGlow.IsVisible=PreviewTint.IsVisible=brush!=null;

    }

    private void SetupAppearance()
    {
        AppearanceTab.Click+=(_,_)=>SettingsPage(true);
        AnimationsTab.Click+=(_,_)=>SettingsPage(false,animations:true);
        DisableAnimationsBox.IsCheckedChanged+=(_,_)=>UpdateAnimationOptions();
        SetupImageEditor();
        OpenCropEditor.Click+=(_,_)=>ShowCropEditor();
        CancelCrop.Click+=async (_,_)=>await CloseCropEditor(false);
        ApplyCrop.Click+=async (_,_)=>await CloseCropEditor(true);
        foreach(var combo in new[]{LanguageBox,StartupBox,InterfaceScaleBox,ThemeBox,GlowBox,ButtonBox,LogoBox})
            combo.TemplateApplied+=(_,e)=>{
                if(e.NameScope.Find<Avalonia.Controls.Primitives.Popup>("PART_Popup") is {} popup)
                    popup.Opened+=(_,_)=>{if(popup.Child is {} child)Reveal(child,3);};
            };
        GeneralTab.Click+=(_,_)=>SettingsPage(false);
        ThemeBox.SelectionChanged+=(_,_)=>{
            if(_buildingLook||!SettingsPanel.IsVisible||ThemeBox.SelectedIndex<0)return;
            UpdateColors();
            SetGlow(ChosenGlow);
            Reveal(PlayPreview,0,.72);
        };
        GlowBox.SelectionChanged+=(_,_)=>{if(!_buildingLook&&SettingsPanel.IsVisible){SetGlow(ChosenGlow);Reveal(PlayPreview,0,.72);}};
        ChooseWall.Click+=async (_,_)=>await PickImage(0);
        ResetWall.Click+=(_,_)=>{
            StageWallpaper("",null);
            _=ShowAcknowledgement(Loc.T("success"),Loc.T("defaultWallpaperApplied"));
        };
        DetectBsg.Click+=(_,_)=>{
            var path=FindBsg(ignoreConfigured:true);
            if(path!=null){BsgPathBox.Text=BsgFolderFromContent(path);StyleBox.IsChecked=true;ApplySideIcon();}
            _=ShowBsgHint(Loc.T(path!=null?"bsgFound":"bsgMissing"));
        };
        PickBsg.Click+=async (_,_)=>await SelectBsgFolder();
    }
    private void StageWallpaper(string? path,Bitmap? wall)
    {
        var previous=_draftWall;
        if(!_buildingLook)ResetFraming();
        _draftPath=path;_draftWall=wall;
        WallPreview.Source=wall??DefaultWall(path==null);
        if(previous!=wall && previous!=_userWall)previous?.Dispose();
        SettingsHint.IsVisible=false;
        ArrangeWallpaper();
        Reveal(WallPreview,0);
    }

    private void SettingsPage(bool appearance,bool animations=false)
    {
        if(!appearance)ResetBsgHint();
        AnimationsPane.IsVisible=animations;
        AnimationsTab.Classes.Set("primary",animations);
        GeneralPane.IsVisible=!appearance&&!animations;LookPane.IsVisible=appearance;
        GeneralTab.Classes.Set("primary",GeneralPane.IsVisible);
        AppearanceTab.Classes.Set("primary",appearance);
        CropZone.IsHitTestVisible=false;
        ArrangeWallpaper();
        Reveal(animations?AnimationsPane:appearance?LookPane:GeneralPane,4);
    }

    private void BeginAppearance()
    {
        GeneralTab.Content=R("Основные","General");
        AppearanceTab.Content=R("Оформление","Appearance");
        GlowLabel.Text=R("Свечение","Button glow");
        PreviewNavGame.Text=R("ИГРА","GAME");
        PreviewNavFiles.Text=R("Файлы","Files");
        PreviewNavLog.Text=R("Журнал","Logs");
        WallLabel.Text=R("Фон лаунчера","Launcher background");
        GlowBox.ItemsSource=new[]{R("Выключено","Off"),R("В цвет темы","Match theme"),R("Бирюзовое","Teal"),R("Песочное","Sand"),R("Полночь","Midnight")};
        GlowBox.SelectedIndex=Math.Max(0,Array.IndexOf(Glows,_settings.PlayGlow));
        StartImageEditor();
        StageWallpaper(_settings.Wallpaper,_userWall);
        SetGlow(ChosenGlow);
        SettingsPage(false);
        _buildingLook=false;
    }
    private void CancelAppearance()
    {
        AppTheme.Apply(_settings.Theme,_settings.Brightness,_settings.TintStrength);
        ApplySideIcon();
        EndImageEditor();
        WallPreview.Source=null;
        if(_draftWall!=_userWall)_draftWall?.Dispose();
        _draftWall=null;
        _draftPath=null;
        SetGlow(_settings.PlayGlow);
    }
}
