using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace SptAuth;

public partial class MainWindow
{
    private static readonly string[] Plates=["live","plain","bsg","custom"];
    private static readonly string[] Logos=["spt","custom","hidden"];
    private Bitmap? _sptLogo,_customLogo,_customPlate,_pendingLogo,_pendingPlate;
    private Bitmap? _filtered;
    private string? _logoFile,_buttonFile;
    private int _editorId,_blurId;
    private static Bitmap? TryArtFile(string? path)
    {
        if(string.IsNullOrEmpty(path))return null;
        try{return DecodeWallpaper(path);}catch{return null;}
    }
    private Bitmap? GetLogo(string mode,Bitmap? custom)=>mode switch
    {
        "custom" when custom!=null=>custom,
        "hidden"=>null,
        "spt"=>_sptLogo,
        _=>_sptLogo
    };

    private Bitmap? GetPlate(string mode,Bitmap? custom)=>mode switch
    {
        "custom"=>custom,
        "bsg"=>Art("button_huge.png"),
        _=>null
    };

    private void ApplyImages()
    {
        _sptLogo??=TryLoadImage("logo.png","logo.webp");
        if(_sptLogo==null)
        {
            using var stream=Avalonia.Platform.AssetLoader.Open(new Uri("avares://SPT.Auth.Launcher/assets/logo.png"));
            _sptLogo=new Bitmap(stream);
        }
        var previousLogo=_customLogo;
        var previousPlate=_customPlate;
        _customLogo=_pendingLogo??_customLogo??TryArtFile(_settings.LogoPath);
        _customPlate=_pendingPlate??_customPlate??TryArtFile(_settings.PlayArt);
        LogoImage.Source=GetLogo(_settings.LogoStyle,_customLogo);
        LogoImage.IsVisible=LogoImage.Source!=null;
        LogoText.IsVisible=LogoImage.Source==null&&_settings.LogoStyle!="hidden";
        LogoImage.MaxHeight=210*_settings.LogoSize/100d;
        LogoImage.MaxWidth=510*_settings.LogoSize/100d;
        OtherPlate.Source=GetPlate(_settings.PlayStyle,_customPlate);
        OtherPlate.IsVisible=OtherPlate.Source!=null;
        PlateShade.IsVisible=_settings.PlayStyle=="custom" && OtherPlate.IsVisible;
        PlayText.Classes.Set("photo",PlateShade.IsVisible);
        MinimalPlate.IsVisible=_settings.PlayStyle=="plain";
        LivePlate.IsVisible=!OtherPlate.IsVisible&&!MinimalPlate.IsVisible;
        PlayText.Margin=new Thickness(LivePlate.IsVisible?40:0,0,0,2);
        if(previousLogo!=_customLogo)previousLogo?.Dispose();
        if(previousPlate!=_customPlate)previousPlate?.Dispose();
        EndImageEditor();
        ArrangeWallpaper();
        _=ApplyBlurAsync(BackgroundImage.Source as Bitmap,_settings.WallBlur);
    }

    private void PreviewImages()
    {
        var style=Plates[Math.Max(ButtonBox.SelectedIndex,0)];
        PreviewPlate.Source=GetPlate(style,_pendingPlate);
        PreviewPlateShade.IsVisible=style=="custom" && PreviewPlate.Source!=null;
        PreviewPlay.Classes.Set("photo",PreviewPlateShade.IsVisible);
        PreviewMinimal.IsVisible=style=="plain";
        PreviewLive.IsVisible=PreviewPlate.Source==null&&!PreviewMinimal.IsVisible;
        PreviewPlay.Margin=new Thickness(PreviewLive.IsVisible?40:0,0,0,2);
        LogoPreview.Source=GetLogo(Logos[Math.Max(LogoBox.SelectedIndex,0)],_pendingLogo);
        LogoPreview.Width=94*SizeBar.Value/100;
        LogoPreview.MaxHeight=62*SizeBar.Value/100;
        SizeValue.Text=$"{SizeBar.Value:0}%";
    }

    private void UpdateColors()
    {
        int brightness=(int)BrightnessBar.Value, tint=(int)TintBar.Value;
        BrightnessValue.Text=brightness+"%";
        TintValue.Text=tint+"%";
        AppTheme.Apply(AppTheme.Codes[Math.Max(0,ThemeBox.SelectedIndex)],brightness,tint);
        ApplySideIcon();
    }

    private void PreviewBlur()
    {
        BlurValue.Text=$"{BlurBar.Value:0}";
        ArrangeWallpaper();
        WallPreview.Effect=BlurBar.Value>0?new BlurEffect{Radius=BlurBar.Value*.42}:null;
    }

    private void SetupImageEditor()
    {
        foreach(var slider in new[]{BrightnessBar,TintBar})
            slider.ValueChanged+=(_,_)=>{if(!_buildingLook && SettingsPanel.IsVisible)UpdateColors();};
        BlurBar.ValueChanged+=(_,_)=>{if(!_buildingLook)PreviewBlur();};
        SizeBar.ValueChanged+=(_,_)=>{if(!_buildingLook)PreviewImages();};
        foreach(var box in new[]{LogoBox,ButtonBox})
            box.SelectionChanged+=(_,_)=>{if(!_buildingLook){PreviewImages();Reveal(box==LogoBox?LogoPreview:PlayPreview,0);}};
        ResetFilters.Click+=(_,_)=>{TintBar.Value=BlurBar.Value=0;};
        ChooseLogo.Click+=async (_,_)=>await PickImage(1);
        ChooseButton.Click+=async (_,_)=>await PickImage(2);
    }

    private void StartImageEditor()
    {
        _editorId++;
        _zoom=_settings.Zoom;_cropX=_settings.CropX;_cropY=_settings.CropY;
        ResetCrop.Content=Loc.T("resetFraming");
        _pendingLogo=_customLogo;_pendingPlate=_customPlate;
        _logoFile=_settings.LogoPath;_buttonFile=_settings.PlayArt;
        BrightnessLabel.Text=R("Яркость интерфейса","Interface brightness");
        ButtonLabel.Text=R("Кнопка «Играть»","Play button");
        ButtonBox.ItemsSource=new[]{"ZHSsh","ECHO","BETA",R("Своя картинка","Custom image")};
        ButtonBox.SelectedIndex=Math.Max(0,Array.IndexOf(Plates,_settings.PlayStyle));
        TintLabel.Text=R("Тонировка обоев","Wallpaper tint");
        BlurLabel.Text=R("Размытие фона","Background blur");
        SizeLabel.Text=R("Размер логотипа","Logo size");
        LogoLabel.Text=R("Логотип","Logo");
        LogoBox.ItemsSource=new[]{"SPT · Escape from Tarkov",R("Свой логотип","Custom logo"),R("Скрыть","Hidden")};
        LogoBox.SelectedIndex=Math.Max(0,Array.IndexOf(Logos,_settings.LogoStyle));
        ToolTip.SetTip(ChooseButton,R("Из файла…","Browse…"));
        ResetFilters.Content=R("Сбросить эффекты фона","Reset background effects");
        BrightnessBar.Value=_settings.Brightness;TintBar.Value=_settings.TintStrength;
        BlurBar.Value=_settings.WallBlur;SizeBar.Value=_settings.LogoSize;
        PreviewImages();PreviewBlur();UpdateColors();
    }

    private void EndImageEditor()
    {
        _editorId++;
        LogoPreview.Source=PreviewPlate.Source=null;
        if(_pendingLogo!=_customLogo)_pendingLogo?.Dispose();
        if(_pendingPlate!=_customPlate)_pendingPlate?.Dispose();
        _pendingLogo=_pendingPlate=null;
    }

    private bool SaveLookOptions()
    {
        string style=Plates[Math.Max(ButtonBox.SelectedIndex,0)], logo=Logos[Math.Max(LogoBox.SelectedIndex,0)];
        bool missingLogo=logo=="custom"&&_pendingLogo==null;
        if(missingLogo||style=="custom"&&_pendingPlate==null)
        {
            SettingsPage(true);
            SettingsHint.Text=R("Сначала выбери изображение из файла","Choose an image first");
            SettingsHint.IsVisible=true;
            return false;
        }
        _settings.Zoom=_zoom;_settings.CropX=_cropX;_settings.CropY=_cropY;
        _settings.PlayStyle=style;_settings.PlayArt=_buttonFile;
        _settings.LogoStyle=logo;_settings.LogoPath=_logoFile;
        _settings.Brightness=(int)BrightnessBar.Value;_settings.TintStrength=(int)TintBar.Value;
        _settings.WallBlur=(int)BlurBar.Value;_settings.LogoSize=(int)SizeBar.Value;
        return true;
    }

    private async Task PickImage(int kind)
    {
        var id=_editorId;
        try
        {
            SaveSettingsButton.IsEnabled=ChooseWall.IsEnabled=ChooseLogo.IsEnabled=ChooseButton.IsEnabled=ResetWall.IsEnabled=false;
            var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{
                Title=kind==0?R("Выбери фон","Choose wallpaper"):kind==1?LogoLabel.Text:ButtonLabel.Text,
                AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("PNG, JPEG, WebP, BMP"){Patterns=["*.png","*.jpg","*.jpeg","*.webp","*.bmp"]}]});
            if(files.FirstOrDefault()?.TryGetLocalPath() is not {} file)return;
            var next=await Task.Run(()=>DecodeWallpaper(file));
            if(id!=_editorId || !SettingsPanel.IsVisible || _isDismissing){next.Dispose();return;}
            StageArt(kind,file,next);
        }
        catch(Exception ex){if(id==_editorId){SettingsHint.Text=R("Ошибка изображения. ","Image error. ")+ex.Message;SettingsHint.IsVisible=true;}}
        finally{SaveSettingsButton.IsEnabled=ChooseWall.IsEnabled=ChooseLogo.IsEnabled=ChooseButton.IsEnabled=ResetWall.IsEnabled=true;}
    }

    private void StageArt(int kind,string file,Bitmap next)
    {
        SettingsHint.IsVisible=false;
        if(kind==0){StageWallpaper(file,next);return;}
        if(kind==1)
        {
            var prev=_pendingLogo;
            _pendingLogo=next;_logoFile=file;LogoBox.SelectedIndex=1;
            PreviewImages();
            Reveal(LogoPreview,0,.72);
            if(prev!=_customLogo)prev?.Dispose();
        }
        else
        {
            var prev=_pendingPlate;
            _pendingPlate=next;_buttonFile=file;ButtonBox.SelectedIndex=3;
            PreviewImages();
            Reveal(PlayPreview,0,.72);
            if(prev!=_customPlate)prev?.Dispose();
        }
    }

    // Blur only the wallpaper and retain one filtered bitmap between hides and restores.
    private async Task ApplyBlurAsync(Bitmap? source,int strength)
    {
        int id=++_blurId;
        var old=_filtered;
        _filtered=null;
        old?.Dispose();
        if(source==null||strength<=0)return;
        try
        {
            var size=source.PixelSize;
            int width=Math.Min(1440,size.Width);
            int height=Math.Max(1,(int)Math.Round((double)size.Height*width/size.Width));
            using var scaled=source.CreateScaledBitmap(new PixelSize(width,height),BitmapInterpolationMode.MediumQuality);
            using var input=new SKBitmap(width,height,scaled.Format==Avalonia.Platform.PixelFormat.Rgba8888
                ?SKColorType.Rgba8888:SKColorType.Bgra8888,SKAlphaType.Premul);
            scaled.CopyPixels(new PixelRect(0,0,width,height),input.GetPixels(),input.ByteCount,input.RowBytes);
            var filtered=await Task.Run(()=>
            {
                float sigma=strength*width/1500f;
                using var dest=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
                using var canvas=new SKCanvas(dest);
                using var filter=SKImageFilter.CreateBlur(sigma,sigma,SKShaderTileMode.Clamp);
                using var paint=new SKPaint{ImageFilter=filter};
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(input,0,0,paint);
                canvas.Flush();
                return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888,Avalonia.Platform.AlphaFormat.Premul,
                    dest.GetPixels(),new PixelSize(width,height),new Vector(96,96),dest.RowBytes);
            });
            if(id!=_blurId){filtered.Dispose();return;}
            BackgroundImage.Source=_filtered=filtered;
        }
        catch(Exception ex){if(id==_blurId)SetStatus(R("Не удалось размыть фон. ","Blur failed. ")+ex.Message);}
    }
}
