using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Services;

/// <summary>How the game is started on Linux. Empty values are looked up, see <see cref="LinuxGame.Resolve"/>.</summary>
public sealed class LinuxOptions
{
    /// <summary>Wine prefix of the game.</summary>
    public string? Prefix { get; set; }
    /// <summary>Folder of a Proton build, or a name umu-run knows, such as "GE-Proton".</summary>
    public string? Proton { get; set; }
    /// <summary>Like the launch options of Steam: NAME=value for the environment, everything else goes to the game.</summary>
    public string? LaunchOptions { get; set; }
}

/// <summary>
/// The game on Linux: started through umu-run (Proton), the same way SPT's own Linux launcher does it, and found again
/// in /proc, because Wine processes do not carry the path of the Windows program as their executable.
/// </summary>
public static class LinuxGame
{
    public const string DefaultProton="GE-Proton"; // umu-run downloads the newest GE-Proton for this name
    const string GameExe="EscapeFromTarkov.exe";

    public sealed record Setup(string? Umu,string Prefix,string Proton,string Options);

    public static string LogPath=>Path.Combine(Settings.BaseDir,"SptAuth-game.log");

    /// <summary>Own setting, then what SPT's own launcher has stored in user/Launcher, then a default.</summary>
    public static Setup Resolve(Settings settings)
    {
        var own=settings.Linux;
        var stock=ReadStock(Path.Combine(settings.Runtime,"user","Launcher","LauncherSettings.json"));
        string game=settings.ResolveGamePath();
        int drive=game.IndexOf("/drive_c/",StringComparison.Ordinal);
        string data=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolderOption.DoNotVerify);
        return new(
            stock.Umu is {} umu && File.Exists(umu)?umu:FindCommand("umu-run"),
            First(own.Prefix,stock.Prefix,drive>0?game[..drive]:null)??Path.Combine(data,"spt-auth","prefix"),
            First(own.Proton,stock.Proton)??DefaultProton,
            First(own.LaunchOptions,stock.Options)??"");
    }

    static string? First(params string?[] values)=>values.FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v))?.Trim();

    static (string? Umu,string? Prefix,string? Proton,string? Options) ReadStock(string file)
    {
        try
        {
            if(!File.Exists(file))return default;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));
            if(!doc.RootElement.TryGetProperty("LinuxSettings",out var linux)||linux.ValueKind!=JsonValueKind.Object)return default;
            string? Read(string name)=>linux.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?First(value.GetString()):null;
            return (Read("UmuPath"),Read("PrefixPath"),Read("ProtonVersion"),Read("LaunchSettings"));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){return default;}
    }

    /// <summary>Full path of a command. A launcher started from the desktop often lacks ~/.local/bin in PATH.</summary>
    public static string? FindCommand(string name)
    {
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(home,".local","bin")).Append("/usr/local/bin").Append("/usr/bin")
            .Where(Path.IsPathRooted).Select(folder=>Path.Combine(folder,name)).FirstOrDefault(File.Exists);
    }

    public static ProcessStartInfo StartInfo(Setup setup,string gamePath,IEnumerable<string> arguments)
    {
        var start=new ProcessStartInfo(setup.Umu??throw new FileNotFoundException(Loc.T("linuxNoUmu")))
        {
            UseShellExecute=false,WorkingDirectory=gamePath,RedirectStandardOutput=true,RedirectStandardError=true,
        };
        start.ArgumentList.Add(Path.Combine(gamePath,GameExe));
        foreach(var argument in arguments)start.ArgumentList.Add(argument);
        foreach(var token in Split(setup.Options))
        {
            int equals=token.IndexOf('=');
            if(equals<=0||!Regex.IsMatch(token[..equals],@"\A[A-Za-z_][A-Za-z0-9_]*\z"))start.ArgumentList.Add(token);
            else start.Environment[token[..equals]]=token[(equals+1)..];
        }
        start.Environment["WINEPREFIX"]=setup.Prefix;
        start.Environment["PROTONPATH"]=setup.Proton;
        // BepInEx and SPT come in through these two DLLs of the game folder; Wine would take its own instead
        var overrides=start.Environment.TryGetValue("WINEDLLOVERRIDES",out var existing)?existing??"":"";
        foreach(var dll in new[]{"winhttp","version"})
            if(!overrides.Contains(dll+"=",StringComparison.OrdinalIgnoreCase))
                overrides+=(overrides==""?"":";")+dll+"=n,b";
        start.Environment["WINEDLLOVERRIDES"]=overrides;
        return start;
    }

    public static Process Launch(Setup setup,string gamePath,string token,IEnumerable<string> arguments)
    {
        var start=StartInfo(setup,gamePath,arguments);
        Directory.CreateDirectory(setup.Prefix);
        var log=new StreamWriter(LogPath,false,new UTF8Encoding(false)){AutoFlush=true};
        void Line(object _,DataReceivedEventArgs e)
        {
            if(e.Data==null)return;
            // the token is the player's session: never into a log that gets passed around
            try{lock(log)log.WriteLine(e.Data.Replace(token,"***",StringComparison.OrdinalIgnoreCase));}
            catch(Exception ex) when(ex is IOException or ObjectDisposedException){}
        }
        Process? process=null;
        try
        {
            log.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {setup.Umu}  WINEPREFIX={setup.Prefix}  PROTONPATH={setup.Proton}");
            process=new Process{StartInfo=start,EnableRaisingEvents=true};
            process.OutputDataReceived+=Line;process.ErrorDataReceived+=Line;
            process.Exited+=(_,_)=>{lock(log)log.Dispose();};
            if(!process.Start())throw new InvalidOperationException(Loc.Message("Cannot start the game."));
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            return process;
        }
        catch{process?.Dispose();log.Dispose();throw;}
    }

    /// <summary>Splits on white space; quotes keep a value together and are removed.</summary>
    public static List<string> Split(string text)
    {
        var tokens=new List<string>();
        var current=new StringBuilder();
        char quote='\0';
        bool started=false;
        foreach(char c in text)
        {
            if(quote!='\0'){if(c==quote)quote='\0';else current.Append(c);}
            else if(c is '"' or '\''){quote=c;started=true;}
            else if(char.IsWhiteSpace(c)){if(started){tokens.Add(current.ToString());current.Clear();started=false;}}
            else{current.Append(c);started=true;}
        }
        if(started)tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>
    /// Is the game of this folder running? With <paramref name="window"/> only the game itself counts, otherwise also
    /// umu-run and Proton, which carry its path as an argument. A game whose folder cannot be found out counts.
    /// </summary>
    public static bool Running(string gamePath,bool window=false,string proc="/proc")
    {
        string wanted=Path.Combine(Path.GetFullPath(gamePath),GameExe);
        foreach(var folder in Directory.EnumerateDirectories(proc))
        {
            if(!int.TryParse(Path.GetFileName(folder),NumberStyles.None,CultureInfo.InvariantCulture,out int id)||id==Environment.ProcessId)continue;
            string[] arguments;
            try{arguments=File.ReadAllText(Path.Combine(folder,"cmdline")).Split('\0',StringSplitOptions.RemoveEmptyEntries);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;} // ended meanwhile
            for(int i=0;i<(window?Math.Min(1,arguments.Length):arguments.Length);i++)
            {
                string path=arguments[i].Replace('\\','/');
                if(!path.EndsWith("/"+GameExe,StringComparison.OrdinalIgnoreCase)&&!path.Equals(GameExe,StringComparison.OrdinalIgnoreCase))continue;
                if(path.StartsWith('/')){if(path.Equals(wanted,StringComparison.Ordinal))return true;continue;}
                // Wine shows the whole Linux file system as drive Z:
                if(path.StartsWith("Z:/",StringComparison.OrdinalIgnoreCase)){if(path[2..].Equals(wanted,StringComparison.OrdinalIgnoreCase))return true;continue;}
                string? cwd=null;
                try{cwd=new DirectoryInfo(Path.Combine(folder,"cwd")).LinkTarget;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
                if(cwd==null||cwd==Path.GetDirectoryName(wanted))return true;
            }
        }
        return false;
    }

    /// <summary>Archives made on Windows carry no execute permission.</summary>
    public static void MakeExecutable(string file)
    {
        if(OperatingSystem.IsWindows())return;
        try
        {
            var mode=File.GetUnixFileMode(file);
            if((mode&UnixFileMode.UserExecute)==0)File.SetUnixFileMode(file,mode|UnixFileMode.UserExecute);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){} // the start reports it
    }

    /// <summary>Asks a process to end (SIGTERM).</summary>
    public static bool Terminate(Process process)=>kill(process.Id,15)==0;

    [DllImport("libc",SetLastError=true)]
    static extern int kill(int pid,int signal);

    /// <summary>File version of a Windows program. .NET reads it on Linux only from .NET libraries.</summary>
    public static string? ProgramVersion(string file)
    {
        // VS_FIXEDFILEINFO: signature, structure version 1.0, then the file version in two halves
        byte[] mark=[0xBD,0x04,0xEF,0xFE,0,0,1,0];
        var data=File.ReadAllBytes(file).AsSpan();
        int at=data.IndexOf(mark);
        if(at<0||at+16>data.Length)return null;
        uint high=BitConverter.ToUInt32(data[(at+8)..]),low=BitConverter.ToUInt32(data[(at+12)..]);
        return $"{high>>16}.{high&0xFFFF}.{low>>16}.{low&0xFFFF}";
    }
}
