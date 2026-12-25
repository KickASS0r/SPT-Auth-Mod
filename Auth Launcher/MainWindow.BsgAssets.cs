using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Microsoft.Win32;
using SkiaSharp;

namespace SptAuth;

public partial class MainWindow
{
    private Bitmap? _sideIcon;
    private (string? Path,string Theme) _sideIconKey;
    private string? _detectedBsg;
    private int _bsgHintEpoch;

    private void ResetBsgHint()
    {
        ++_bsgHintEpoch;
        BsgHint.IsVisible=false;
        BsgHint.Opacity=0;
    }

    private async Task ShowBsgHint(string message)
    {
        if(!SettingsPanel.IsVisible || !LookPane.IsVisible)return;
        var epoch=++_bsgHintEpoch;
        bool Current()=>epoch==_bsgHintEpoch && SettingsPanel.IsVisible && LookPane.IsVisible;
        SettingsHint.IsVisible=false;
        BsgHint.Text=message;
        if(!BsgHint.IsVisible)BsgHint.Opacity=0;
        BsgHint.IsVisible=true;
        await Fade(BsgHint,1,Current,175);
        await Task.Delay(TimeSpan.FromSeconds(10));
        if(!Current())return;
        await Fade(BsgHint,0,Current,230);
        if(Current())BsgHint.IsVisible=false;
    }

    private static string? BsgContentAt(string? folder)
    {
        if(string.IsNullOrWhiteSpace(folder))return null;
        try
        {
            string direct=Path.GetFullPath(folder.Trim());
            foreach(var path in new[]{Path.Combine(direct,"Content"),direct})
                if(File.Exists(Path.Combine(path,"img","main_art.jpg")))return path;
        }
        catch(ArgumentException){}
        catch(IOException){}
        return null;
    }

    private string? FindBsg(bool ignoreConfigured=false)
    {
#if DEBUG
        // demo pictures get published: never show artwork or fonts of the installed BSG launcher
        if(Environment.GetEnvironmentVariable("SPTLL_DEMO")=="1")return null;
#endif
        if(!ignoreConfigured && BsgContentAt(_settings.BsgFolder) is {} configured)return configured;
        if(!ignoreConfigured && _detectedBsg is {} cached && Directory.Exists(cached))return cached;
        var candidates=new List<string?>();
        var game=new DirectoryInfo(_settings.ResolveGamePath());
        for(var folder=game;folder!=null;folder=folder.Parent)
            candidates.Add(Path.Combine(folder.FullName,"BsgLauncher"));
        foreach(var baseFolder in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                        Path.GetPathRoot(game.FullName)})
            if(!string.IsNullOrEmpty(baseFolder))
                candidates.Add(Path.Combine(baseFolder,"Battlestate Games","BsgLauncher"));
        if(OperatingSystem.IsWindows())candidates.AddRange(FindRegisteredBsg());
        _detectedBsg=candidates.Select(BsgContentAt).FirstOrDefault(path=>path!=null);
        return _detectedBsg;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static List<string?> FindRegisteredBsg()
    {
        var results=new List<string?>();
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            try
            {
                using var root=RegistryKey.OpenBaseKey(hive,view);
                using var uninstall=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach(string name in uninstall?.GetSubKeyNames()??[])
                {
                    using var entry=uninstall!.OpenSubKey(name);
                    string label=entry?.GetValue("DisplayName") as string??name;
                    if(!label.Contains("Battlestate",StringComparison.OrdinalIgnoreCase) &&
                       !label.Contains("BSG Launcher",StringComparison.OrdinalIgnoreCase))continue;
                    results.Add(entry?.GetValue("InstallLocation") as string);
                    string? icon=(entry?.GetValue("DisplayIcon") as string)?.Trim();
                    if(!string.IsNullOrWhiteSpace(icon))
                    {
                        int exe=icon.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
                        if(exe>=0)results.Add(Path.GetDirectoryName(icon[..(exe+4)].Trim('"')));
                    }
                }
            }
            catch(System.Security.SecurityException){}
            catch(UnauthorizedAccessException){}
            catch(IOException){}
            catch(ArgumentException){}
        }
        return results;
    }

    private static string BsgFolderFromContent(string content)=>
        Path.GetFileName(content).Equals("Content",StringComparison.OrdinalIgnoreCase)?Path.GetDirectoryName(content)!:content;

    private async Task SelectBsgFolder()
    {
        try
        {
            var folders=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {Title=Loc.T("browseFolder"),AllowMultiple=false});
            if(!SettingsPanel.IsVisible || folders.FirstOrDefault()?.TryGetLocalPath() is not {} path)return;
            var content=BsgContentAt(path);
            _=ShowBsgHint(Loc.T(content==null?"bsgMissing":"bsgFound"));
            if(content==null)return;
            BsgPathBox.Text=BsgFolderFromContent(content);
            StyleBox.IsChecked=true;
            ApplySideIcon();
        }
        catch(Exception ex){_=ShowBsgHint(ex.Message);}
    }

    private void ApplySideIcon()
    {
        var content=BsgContentAt(BsgPathBox.Text)??_content??FindBsg();
        string? path=content==null?null:Path.Combine(content,"img","sb_game_eft.png");
        var key=(path,AppTheme.Current);
        if(_sideIconKey==key)return;
        _sideIconKey=key;
        Bitmap? recolored=null;
        if(path!=null && File.Exists(path))
        {
            using var original=SKBitmap.Decode(path);
            if(original!=null)
            {
                using var tinted=new SKBitmap(original.Width,original.Height);
                var (r,g,b)=AppTheme.Current switch
                {
                    "classic"=>(1.03f,.99f,.84f),
                    "midnight"=>(.77f,.90f,1.12f),
                    _=>(.81f,1.02f,.95f)
                };
                for(int y=0;y<original.Height;y++)
                for(int x=0;x<original.Width;x++)
                {
                    var pixel=original.GetPixel(x,y);
                    var light=.2126f*pixel.Red+.7152f*pixel.Green+.0722f*pixel.Blue;
                    byte Channel(float factor)=>(byte)Math.Clamp(light*factor,0,255);
                    tinted.SetPixel(x,y,new SKColor(Channel(r),Channel(g),Channel(b),pixel.Alpha));
                }
                using var image=SKImage.FromBitmap(tinted);
                using var png=image.Encode(SKEncodedImageFormat.Png,100);
                using var stream=png.AsStream();
                recolored=new Bitmap(stream);
            }
        }
        SideGame.Source=recolored;
        SideFallback.IsVisible=recolored==null;
        _sideIcon?.Dispose();
        _sideIcon=recolored;
    }
}
