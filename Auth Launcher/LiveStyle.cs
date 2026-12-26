using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Diagnostics.CodeAnalysis;

namespace SptAuth;

sealed class LocalFonts(string directory) : FontCollectionBase
{
    readonly Dictionary<int,IGlyphTypeface> fonts = new();
    public override Uri Key => new("fonts:liveplus");
    public override int Count=>fonts.Count==0?0:1;
    public override FontFamily this[int index] => new("fonts:liveplus#Bender");
    public override IEnumerator<FontFamily> GetEnumerator(){ if (Count!=0) yield return this[0]; }
    public override void Initialize(IFontManagerImpl impl)
    {
        foreach(var (name,w) in new[]{("Bender",400),("Bender-Bold",700),("Bender-Light",300)})
        {
            var file=Path.Combine(directory,name+".ttf");
            if(!File.Exists(file))continue;
            using var stream=File.OpenRead(file);
            // Avalonia 11.3 exposes the stream overload only on the runtime interface.
            var factory=typeof(IFontManagerImpl).GetMethods().FirstOrDefault(m=>m.Name=="TryCreateGlyphTypeface" && m.GetParameters()[0].ParameterType==typeof(Stream));
            object?[] args=[stream,FontSimulations.None,null];
            if (factory?.Invoke(impl,args) is true && args[2] is IGlyphTypeface face)fonts[w]=face;
        }
    }
    public override bool TryGetGlyphTypeface(string familyName,FontStyle style,FontWeight weight,FontStretch stretch,
        [NotNullWhen(true)] out IGlyphTypeface? glyphTypeface)
    {
        glyphTypeface=fonts.GetValueOrDefault(weight>=FontWeight.SemiBold?700:weight<=FontWeight.Light?300:400)??fonts.GetValueOrDefault(400);
        return glyphTypeface!=null;
    }
}

public partial class MainWindow
{
    static string R(string ru,string en)=>Loc.Choice(ru,en);
    string? _content;
    readonly Dictionary<string,Bitmap> _art=new();
    private readonly TranslateTransform _drift=new();
    private bool _fontsLoaded;
    private Bitmap? Art(string name)
    {
        if(_content==null)return null;
        var file=Path.Combine(_content,"img",name);
        try{
            if(!_art.TryGetValue(file,out var map)&&File.Exists(file))_art[file]=map=new Bitmap(file);
            return map;
        }catch{return null;}
    }
    private void LoadLiveStyle()
    {
        _content=_settings.UseBsg?FindBsg():null;
        try{
            if(_content!=null&&!_fontsLoaded)
            {
                var fonts=new LocalFonts(Path.Combine(_content,"fonts"));
                FontManager.Current.AddFontCollection(fonts);
                _fontsLoaded=fonts.Count>0;
            }
            FontFamily=Loc.Language=="zh" ? new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI") : _content!=null && _fontsLoaded ? new FontFamily("fonts:liveplus#Bender"):FontFamily.Default;
        }catch{FontFamily=FontFamily.Default;}
        AppTheme.Apply(_settings.Theme,_settings.Brightness,_settings.TintStrength);
        ApplySideIcon();
        SetWallpaper(_settings.Wallpaper);
        ApplyImages();
        UserCaret.Source=Art("caret_user.png");
        CaretFallback.IsVisible=UserCaret.Source==null;
        UpdateAvatar();
        UpdateIndicator();

        SetGlow(_settings.PlayGlow);
        MarkTitle.Text=R("ИГРА","GAME");
        BackupNav.Content=R("Резервные копии","Backups");
        ToolTip.SetTip(SettingsNav,R("Настройки","Settings"));
        Avalonia.Automation.AutomationProperties.SetName(SettingsNav,R("Настройки","Settings"));
        ToolTip.SetTip(MaximizeButton,R("Развернуть или восстановить","Maximize or restore"));
        AddLabel.Text=R("Создать профиль","New profile");
        MotionBox.Content=R("Движение фона за курсором","Background parallax");
        StyleBox.Content=R("Оформление BSG Launcher","Use installed BSG Launcher visuals");
        BsgPathBox.Watermark=R("Папка BSG Launcher · автоопределение","BSG Launcher folder · auto-detect");
        ToolTip.SetTip(BsgPathBox,R("Необязательно. Укажи папку BsgLauncher, если SPT AUTH не нашёл шрифты, фон и значки автоматически.","Optional. Set the BsgLauncher folder if automatic detection misses fonts, wallpaper or icons."));
        BackupBox.Content=R("Автокопия перед игрой · последние 10","Back up before playing · keep the last 10");
        LaunchTitle.Text=R("Запуск и резервные копии","Launch and backups");
        HideConsoleBox.Content=R("Скрывать консоль BepInEx в игре","Hide the BepInEx console while playing");
        LocalizeUpdates();
        CloseToTrayBox.Content=R("Сворачивать в трей по крестику","Close to tray");
        Tool(AccountAccess,"icon_key",R("Доступ и запуск","Access and startup"),"◇");
        UpdateTransferMenu();
        Tool(AccountCreate,"icon_plus",Loc.T("menuCreate"),"+");
        Tool(AvatarMenuButton,"icon_profile",Loc.T("menuAvatar"),"◉");
        Tool(AvatarRemoveMenuButton,"icon_reset",Loc.T("menuAvatarRemove"),"×");
        Tool(AccountMods,"icon_filecheck",Loc.T("mods"),"≡");
        Tool(AccountSettings,"icon_gear",Loc.T("menuSettings"),"⚙");
        Tool(AccountClose,"icon_exit",Loc.T("menuClose"),"×",true);
        Tool(OpenModsButton,"icon_filecheck",Loc.T("mods"),"≡");
        Tool(OpenGameFolderButton,"icon_folder",R("Папка игры","Game folder"),"▱");
        Tool(OpenLogButton,"icon_logs",R("Журнал","Logs"),"≣");
        Tool(NavMods,"icon_filecheck",Loc.T("mods"),"≡");
        RenderForgeBadge();
        Tool(NavFiles,"icon_folder",R("Файлы","Files"),"▱");
        Tool(NavHistory,"icon_logs",R("Журнал","Logs"),"≣");
        Tool(HostEntry,"icon_server",R("Хостинг Fika","Fika hosting"),"◎");
        SideCaption.Text=Loc.T("menuProfiles");
        if(!_settings.Motion){_drift.X=_drift.Y=0;}
    }
    void Tool(Button btn,string file,string label,string fallback,bool danger=false)
    {
        var row=new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=9};
        if(Art(file+".png") is {} icon) row.Children.Add(new Image{Source=icon,Width=18,Height=18});
        else row.Children.Add(new TextBlock{Text=fallback,Width=18,FontFamily=FontFamily.Default});
        row.Children.Add(new TextBlock{Text=label,FontSize=16,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center,Foreground=danger?Ink("#ECA58D"):AppTheme.Brush("Text")});
        if(btn.Classes.Contains("nav"))
        {
            var line=new Border{Height=2,Background=AppTheme.Brush("Accent"),VerticalAlignment=Avalonia.Layout.VerticalAlignment.Bottom,Margin=new(0,0,0,-10)};
            line.Classes.Add("underline");
            btn.Content=new Grid{Children={row,line}};
        }
        else btn.Content=row;
    }
    void SetupLive()
    {
        SetupWallpaperMotion();
        // Removing a dialog under a stationary pointer raises PointerEntered.
        // Start the extra hover light only on actual motion over Play.
        PlayButton.PointerMoved+=(_,_)=>{
            if(PlayButton.IsEnabled && !ModalBackdrop.IsVisible){PlayWash.Opacity=1;TintGlow.Opacity=.75;}
        };
        PlayButton.PointerExited+=(_,_)=>ClearHover();
        AccountButton.Click+=(_,_)=>OpenAccount();
        AccountOverlay.PointerPressed+=(_,e)=>{
            if(!AccountPopup.Bounds.Contains(e.GetPosition(AccountOverlay))){CloseAccount();e.Handled=true;}
        };
        Deactivated+=(_,_)=>CloseAccount();
        ServerButton.Flyout!.Opened+=(_,_)=>Reveal((Control)((Flyout)ServerButton.Flyout).Content!,5);
        SetupAppearance();
        SetupBackups();
        SetupJournal();
        SetupAccess();
        SetupServerAuth();
        SetupInterfaceScale();
        SetupFades();
        SetupAcknowledgement();
        DismissShutdownNotice.Click+=async (_,_)=>{
            DismissShutdownNotice.IsEnabled=false;
            await Fade(ShutdownNotice,0,()=>ShutdownNotice.IsVisible,150);
            ShutdownNotice.IsVisible=false;
            ShutdownNotice.Opacity=1;
            DismissShutdownNotice.IsEnabled=true;
        };
        SetupProfileMenu();
        KeyDown+=(_,e)=>{
            if(e.Key!=Avalonia.Input.Key.Escape)return;
            if(AcknowledgeOverlay.IsVisible && AcknowledgeCancel.IsVisible)
            {e.Handled=true;_=FinishAcknowledgement(false);return;}
            if(Locked)return;
            if(CropEditor.IsVisible)_=CloseCropEditor(false);
            else if(EditionPopup.IsOpen)_=CloseEditionsAsync();
            else if(AccountOverlay.IsVisible)CloseAccount();
            else if(JournalPanel.IsVisible)Dismiss(ShowMain);
            else if(SettingsPanel.IsVisible)Dismiss(LeaveSettings);
            else if(CreatePanel.IsVisible)Dismiss(ShowMain);
            else if(AddServerPanel.IsVisible||HostPanel.IsVisible)Dismiss(LeaveModal);
            else return;
            e.Handled=true;
        };
        NavMods.Click+=(_,_)=>ShowModsPanel();
        NavFiles.Click+=(_,_)=>OpenPath(_settings.ResolveGamePath());
        NavHistory.Click+=(_,_)=>ShowJournal();
        SettingsNav.Click+=(_,_)=>{CloseAccount();ShowSettingsPanel();};
        SideAdd.Click+=(_,_)=>ShowCreatePanel();
        BackupNav.Click+=async (_,_)=>{CloseAccount();await ShowBackups();};
        LoadLiveStyle();
    }
}
