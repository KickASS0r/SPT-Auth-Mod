using System.Text.Json;
using SptAuth.Services;

namespace SptAuth;

/// <summary>Настройки лаунчера, лежат рядом с exe в SptAuth.json.</summary>
public sealed class Settings
{
    /// <summary>Адрес сервера вместе с портом, как у официального лаунчера.</summary>
    public string ServerAddress { get; set; } = "127.0.0.1:6969";

    /// <summary>Путь к серверу (абсолютный или относительно папки лаунчера).</summary>
    public string ServerExe { get; set; } = WindowsServer;
    private const string WindowsServer = "SPT.Server.exe", LinuxServer = "SPT.Server.Linux";

    /// <summary>Папка игры. Пусто = родительская папка лаунчера (как у официального).</summary>
    public string? GamePath { get; set; }

    /// <summary>Гасить сервер при закрытии лаунчера, если его поднял именно лаунчер.</summary>

    public bool MinimizeOnLaunch { get; set; } = true;

    /// <summary>After the game ends: stop the server this launcher started and exit instead of showing the window again.</summary>
    public bool ExitAfterGame { get; set; }

    /// <summary>Starts the game once after the launcher was opened, after a short countdown that any click or key stops.</summary>
    public bool PlayOnOpen { get; set; }

    /// <summary>Looks for a newer SPT AUTH on GitHub once after the start. Only looks: nothing is downloaded without a click.</summary>
    public bool CheckUpdates { get; set; } = true;

    /// <summary>False in files written up to 1.12.0, where the search was off unless chosen: <see cref="Load"/> turns it on once.</summary>
    public bool UpdatesOnByDefault { get; set; }

    /// <summary>Compares the mods with the Forge after the start and then once a day. Null until the first check by hand: the Forge sees the list of mods.</summary>
    public bool? CheckModUpdates { get; set; }

    /// <summary>Крестик прячет лаунчер в трей вместо закрытия (сервер продолжает работать).</summary>
    /// Off on Linux: not every desktop has a tray, the window would be gone.
    public bool CloseToTray { get; set; } = OperatingSystem.IsWindows();

    /// <summary>Wine/Proton for the game, only used on Linux.</summary>
    public LinuxOptions Linux { get; set; } = new();

    /// <summary>Starts the game without the BepInEx console window. Off: BepInEx.cfg decides.</summary>
    public bool HideBepInExConsole { get; set; } = true;

    /// <summary>Показывать карточки SPT Forge и GitHub на главном экране.</summary>
    /// <summary>Чужие серверы (Fika и т.п.). Локальный сервер — это ServerAddress, в список не входит.</summary>
    public List<ServerEntry> Servers { get; set; } = [];

    /// <summary>Адрес выбранного чужого сервера; пусто — локальный.</summary>
    public string? SelectedServer { get; set; }

    /// <summary>Последний профиль на каждом сервере (ключ — адрес).</summary>
    public Dictionary<string,string> StartupProfiles {get;set;}=[];
    public Dictionary<string, string> LastProfiles { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public ServerEntry? SelectedRemote =>
        SelectedServer is { } a ? Servers.FirstOrDefault(s => s.Address == a) : null;

    /// <summary>Куда сейчас подключаемся: выбранный чужой сервер или локальный.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string CurrentAddress => SelectedRemote?.Address ?? ServerAddress;

    public bool ShowForgeCard { get; set; } = false;
    public bool ShowProfileCard { get; set; } = false;
    public bool ShowGithubCard { get; set; } = false;

    public string? LastProfile { get; set; }

    /// <summary>"ru" / "en" / "de" / "zh". Пусто = по языку винды.</summary>
    public string? Language { get; set; }
    public bool HideLoadingLogo { get; set; } = true;
    public bool CenterWarningsOnWallpaper { get; set; } = true;
    public int InterfaceScalePercent { get; set; } = 100;

    /// <summary>Цветовая тема: "teal" / "classic" / "midnight".</summary>
    public string Theme { get; set; } = "teal";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string BaseDir => AppContext.BaseDirectory;
    public static string FilePath => Path.Combine(BaseDir, "SptAuth.json");
    public static string ServerLogPath => Path.Combine(BaseDir, "SptAuth-server.log");
    public static string ErrorLogPath => Path.Combine(BaseDir, "SptAuth-error.log");

    public string ResolveGamePath() =>
        !string.IsNullOrWhiteSpace(GamePath)
            ? GamePath
            : Directory.GetParent(BaseDir.TrimEnd(Path.DirectorySeparatorChar))!.FullName;

    public string ResolveServerExe()
    {
        // the same settings file works on both systems, SPT ships a server for each
        var ServerExe = OperatingSystem.IsWindows() || !this.ServerExe.EndsWith(WindowsServer, StringComparison.OrdinalIgnoreCase)
            ? this.ServerExe : this.ServerExe[..^WindowsServer.Length] + LinuxServer;
        if (Path.IsPathRooted(ServerExe)) return ServerExe;
        var local = Path.Combine(BaseDir, ServerExe);
        if (File.Exists(local)) return local;
        // запасные варианты: <игра>/SPT_Runtime/ или <игра>/SPT/
        foreach (var folder in new[] { "SPT_Runtime", "SPT" })
        {
            var inGame = Path.Combine(ResolveGamePath(), folder, ServerExe);
            if (File.Exists(inGame)) return inGame;
        }
        return local;
    }

    public const string DefaultAddress = "127.0.0.1:6969";

    /// <summary>
    /// Приводит адрес к виду «хост:порт»: убирает https:// и слэши, без порта добавляет 6969.
    /// Иначе «127.0.0.1» превращается в https://127.0.0.1 (порт 443), и сервер не находится.
    /// </summary>
    public static string NormalizeAddress(string? address)
    {
        var a = (address ?? "").Trim();
        foreach (var scheme in new[] { "https://", "http://" })
            if (a.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) a = a[scheme.Length..];
        a = a.TrimEnd('/').ToLowerInvariant(); // pin, password and server list must mean the same entry
        if (a.Length == 0) return DefaultAddress;

        var hasPort = a.StartsWith('[')
            ? a.Contains("]:")                       // IPv6 в скобках: [::1]:6969
            : a.Count(c => c == ':') == 1;           // host:port
        return hasPort ? a : a + ":6969";
    }

    public string PlayGlow { get; set; } = "off";
    public string PlayStyle { get; set; } = "live";
    public string? PlayArt { get; set; }
    public string LogoStyle { get; set; } = "spt";
    public string? LogoPath { get; set; }
    public int Brightness { get; set; } = 100;
    public int TintStrength { get; set; }
    public double Zoom {get;set;}=1;
    public double CropX {get;set;}
    public double CropY {get;set;}
    public int WallBlur { get; set; }
    public int LogoSize { get; set; } = 100;
    public string? Wallpaper { get; set; }
    public bool UseBsg {get;set;}=true;
    public bool Animations {get;set;}=true;
    public bool WindowAnimations {get;set;}=true;
    public bool EntryAnimations {get;set;}=true;
    public bool InterfaceAnimations {get;set;}=true;
    public bool ProfileAnimations {get;set;}=true;
    public bool Motion {get;set;}=true;
    public bool AutoBackup {get;set;}=true;
    public string? BsgFolder {get;set;}
    public Dictionary<string,string> TrustedServers {get;set;}=new();
    public static string? Warning {get;private set;}
    static bool _cannotSave;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Runtime => Path.GetDirectoryName(ResolveServerExe())!;
    public static bool GoodAddress(string a) =>
        Uri.TryCreate("https://"+a,UriKind.Absolute,out var u) && u.UserInfo.Length==0 &&
        u.AbsolutePath=="/" && u.Fragment.Length==0 && u.Query.Length==0 && u.Port>0 &&
        !a.Any(c=>char.IsWhiteSpace(c) || "'\"\\/@?#".Contains(c)) && !a.EndsWith(':');

    public static Settings Load()
    {
        // SPT AUTH was SPT Echo before: take over its settings on the first start (the old file stays)
        var file=File.Exists(FilePath)?FilePath:
            Legacy.SettingsFiles.Select(name=>Path.Combine(BaseDir,name)).FirstOrDefault(File.Exists)??FilePath;
        if (File.Exists(file))
        {
            try
            {
                var model=JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(file)) ?? throw new JsonException();
                model.ServerAddress=NormalizeAddress(model.ServerAddress);
                if(!model.UpdatesOnByDefault)model.CheckUpdates=true;
                model.Servers ??= [];
                model.Servers.RemoveAll(item=>item is null || string.IsNullOrEmpty(item.Address)||!GoodAddress(item.Address));
                model.LastProfiles ??= [];
                model.Linux ??= new();
                model.StartupProfiles ??= [];
                if(model.LogoStyle=="bsg")model.LogoStyle="spt";
                if(model.PlayGlow=="original")model.PlayGlow="off";
                model.InterfaceScalePercent=Math.Clamp(model.InterfaceScalePercent,60,150);
                model.Brightness=Math.Clamp(model.Brightness,50,150);
                model.TintStrength=Math.Clamp(model.TintStrength,0,100);
                model.Zoom=Math.Clamp(model.Zoom,1,4);
                model.CropX=Math.Clamp(model.CropX,-1,1);
                model.CropY=Math.Clamp(model.CropY,-1,1);
                model.WallBlur=Math.Clamp(model.WallBlur,0,30);
                model.LogoSize=Math.Clamp(model.LogoSize,45,125);
                model.TrustedServers ??= [];
                if (!GoodAddress(model.ServerAddress) || string.IsNullOrWhiteSpace(model.ServerExe)) throw new JsonException();
                // first start after the rename: write SPT AUTH's own file right away
                if(file!=FilePath)model.Save();
                return model;
            }
            catch (Exception ex)
            {
                Warning=Loc.Message("Settings error. Original file preserved. ")+ex.Message;
                if(file==FilePath)
                {
                    try { File.Copy(file, file+"."+DateTime.UtcNow.Ticks+".broken"); }
                    catch { _cannotSave=true; }
                }
            }
        }
        return new Settings();
    }

    public bool Save()
    {
        try
        {
            if(_cannotSave) throw new IOException(Loc.Message("Saving is blocked until the settings file is recovered."));
            UpdatesOnByDefault=true; // from here on the file holds the user's own choice
            SafeFile.Write(FilePath,JsonSerializer.SerializeToUtf8Bytes(this,Json),FilePath+".bak");
            return true;
        }
        catch(Exception ex){Warning=Loc.Message("Could not save settings. ")+ex.Message;return false;}
    }
}
