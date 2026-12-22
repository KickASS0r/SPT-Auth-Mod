using System.Diagnostics;

namespace SptAuth.Services;

// Paths and process checks of the launcher; the scan itself lives in ModScanner (shared with SPT AUTH Host).
public sealed class ModManager(Settings settings)
{
    public string ServerMods => Path.Combine(settings.Runtime, "user", "mods");
    public string ClientPlugins => Path.Combine(settings.ResolveGamePath(), "BepInEx", "plugins");

    public List<ModEntry> Scan(ModSide side)=>ModScanner.Scan(side,side==ModSide.Client?ClientPlugins:ServerMods,null);

    internal static List<ModEntry> Scan(ModSide side,string dir,Action<List<ModEntry>>? firstPage)=>ModScanner.Scan(side,dir,firstPage);

    private static bool Running(string name)
    {
        var processes=Process.GetProcessesByName(name);
        foreach(var process in processes) process.Dispose();
        return processes.Length!=0;
    }
    /// <summary>
    /// Is an EFT process of this game folder running? Other installs (e.g. a Fika headless client from another folder on
    /// the same PC) do not count. A process whose path cannot be read counts, to stay on the safe side.
    /// </summary>
    public static bool GameRunning(string gamePath)
    {
        string root=Path.GetFullPath(gamePath).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        bool running=false;
        foreach(var process in Process.GetProcessesByName("EscapeFromTarkov"))
        {
            using(process)
            {
                if(running)continue;
                string? file;
                try{ file=process.MainModule?.FileName; }
                catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException){ file=null; }
                running=file is null || file.StartsWith(root,StringComparison.OrdinalIgnoreCase);
            }
        }
        return running;
    }
    public bool LocalServerRunning()=>Running(Path.GetFileNameWithoutExtension(settings.ResolveServerExe()));
}
