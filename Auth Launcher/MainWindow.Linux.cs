using SptAuth.Services;

namespace SptAuth;

/// <summary>Settings for Wine/Proton, visible on Linux only. Empty fields show what the launcher found by itself.</summary>
public partial class MainWindow
{
    static readonly bool LinuxVisible=OperatingSystem.IsLinux()
#if DEBUG
        ||Environment.GetEnvironmentVariable("SPTLL_DEMO_LINUX")=="1"
#endif
        ;

    void ShowLinuxOptions()
    {
        LinuxGroup.IsVisible=LinuxVisible;
        if(!LinuxVisible)return;
        var own=_settings.Linux;
        LinuxTitle.Text=R("Запуск игры (Proton)","Game start (Proton)");
        LinuxPrefixLabel.Text=R("Папка префикса Wine","Wine prefix folder");
        LinuxProtonLabel.Text=R("Папка или имя Proton","Proton folder or name");
        LinuxOptionsLabel.Text=R("Параметры запуска","Launch options");
        LinuxPrefixBox.Text=own.Prefix??"";
        LinuxProtonBox.Text=own.Proton??"";
        LinuxOptionsBox.Text=own.LaunchOptions??"";
        // what applies while a field is empty
        var found=LinuxGame.Resolve(new Settings{GamePath=_settings.GamePath,ServerExe=_settings.ServerExe});
        LinuxPrefixBox.Watermark=found.Prefix;
        LinuxProtonBox.Watermark=found.Proton;
        LinuxNote.Text=found.Umu is {} umu?"umu-run: "+umu:Loc.T("linuxNoUmu");
    }

    string? LinuxOptionsProblem()
    {
        if(!LinuxVisible)return null;
        string prefix=(LinuxPrefixBox.Text??"").Trim(),proton=(LinuxProtonBox.Text??"").Trim();
        if(prefix!="" && !Path.IsPathFullyQualified(prefix))
            return R("Укажи полный путь к префиксу Wine","Enter the full path of the Wine prefix");
        if(proton.Contains('/') && !Directory.Exists(proton))
            return R("Папка Proton не найдена","Proton folder not found");
        return null;
    }

    void SaveLinuxOptions()
    {
        if(!LinuxVisible)return;
        static string? Value(string? text)=>string.IsNullOrWhiteSpace(text)?null:text.Trim();
        _settings.Linux=new(){Prefix=Value(LinuxPrefixBox.Text),Proton=Value(LinuxProtonBox.Text),LaunchOptions=Value(LinuxOptionsBox.Text)};
    }
}
