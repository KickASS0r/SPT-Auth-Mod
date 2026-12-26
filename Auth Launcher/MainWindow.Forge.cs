using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Newer versions of the installed mods on the Forge, same code as in the host. Asks only after a click; that click also starts
/// the daily check, which can be switched off next to it. The number on "Mods" is shown for the own server only: for the
/// server of somebody else its owner decides about the versions.
/// </summary>
public partial class MainWindow
{
    private readonly ForgeView _forge=new();
    private bool _forgeDaily;

    private void SetupForge(bool preview)
    {
        ForgeText.Language=()=>Loc.Language;
        ForgeButton.Click+=async (_,_)=>{
            if(_settings.CheckModUpdates==null)
            {
                _settings.CheckModUpdates=true;
                _settings.Save();
            }
            await ReloadModsAsync(); // a mod updated since the list was read counts with its new version
            await CheckForgeAsync();
        };
        ForgeDailyBox.Click+=(_,_)=>{
            _settings.CheckModUpdates=ForgeDailyBox.IsChecked==true;
            _settings.Save();
        };
        if(preview)return;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        timer.Tick+=(_,_)=>_=CheckForgeDailyAsync();
        timer.Start();
        Closed+=(_,_)=>timer.Stop();
    }

    /// <summary>Not while files are replaced or the game starts: reading a dll would be in the way.</summary>
    private async Task CheckForgeDailyAsync()
    {
        if(_forgeDaily || _settings.CheckModUpdates!=true || !Local || !_ready || Locked
            || _clientCatalog.Reading || _serverCatalog.Reading || !_forge.Due(ForgePlace()))return;
        _forgeDaily=true;
        try
        {
            await ReloadModsAsync();
            if(_settings.CheckModUpdates==true && Local)await CheckForgeAsync();
        }
        finally{_forgeDaily=false;}
    }

    /// <summary>Server mods and plugins: the game folder can change alone.</summary>
    private string ForgePlace()=>_settings.Runtime+"\n"+_settings.ResolveGamePath();

    private async Task CheckForgeAsync()
    {
        // another folder was chosen while the mods were read: the next tick tries again with its mods
        if(_forge.Checking || _clientCatalog.Reading || _serverCatalog.Reading
            || _clientCatalog.Directory!=_modManager.ClientPlugins || _serverCatalog.Directory!=_modManager.ServerMods)return;
        if(_clientCatalog.Items==null || _serverCatalog.Items==null)
        {
            _forge.Postpone(ForgePlace()); // the list says why
            return;
        }
        var check=_forge.CheckAsync(AllMods(),_settings.Runtime,ForgePlace);
        RenderMods();
        await check;
        RenderMods();
        RenderForgeBadge();
    }

    private List<ModEntry> AllMods()=>[.._clientCatalog.Items??[],.._serverCatalog.Items??[]];

    private void RenderForge()
    {
        ForgeButton.Content=ForgeText.T("Check");
        ForgeDailyBox.Content=ForgeText.T("Daily");
        ForgeDailyBox.IsChecked=_settings.CheckModUpdates==true;
        ForgeButton.IsEnabled=!_forge.Checking && !_clientCatalog.Reading && !_serverCatalog.Reading && _clientCatalog.Items!=null && _serverCatalog.Items!=null;
        ForgeInfo.Text=_forge.Summary(AllMods());
    }

    /// <summary>The row of the navigation button is built in LiveStyle and again after a change of theme or language.</summary>
    private void RenderForgeBadge()
    {
        if(NavMods.Content is not Grid grid || grid.Children.OfType<StackPanel>().FirstOrDefault() is not {} row)return;
        foreach(var old in row.Children.OfType<Border>().ToList())row.Children.Remove(old);
        int updates=Local?_forge.Updates(AllMods()):0;
        if(updates>0)row.Children.Add(ForgeView.Badge(updates));
        ToolTip.SetTip(NavMods,updates>0?ForgeText.F("Badge",updates):null);
    }

    private void OpenForgePage(object? sender,RoutedEventArgs e)
    {
        if(sender is Button{Tag:string url})OpenUrl(url);
    }
}
