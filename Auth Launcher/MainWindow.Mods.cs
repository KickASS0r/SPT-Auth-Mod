using Avalonia.Interactivity;
using SptAuth.Services;

namespace SptAuth;

public partial class MainWindow
{
    private ModManager _modManager = null!;
    private ModSide _modsSide=ModSide.Client;
    private sealed class Catalog
    {
        public string? Directory;
        public List<ModEntry>? Items;
        public string? Error;
        public int Generation;
        public bool Reading;
    }
    private readonly Catalog _clientCatalog=new(), _serverCatalog=new();
    private int _copyEpoch;

    private void SetupMods()
    {
        _modManager=new ModManager(_settings);
        OpenModsButton.Click+=(_,_)=>ShowModsPanel();
        ModsClientTab.Click+=(_,_)=>{_modsSide=ModSide.Client;RenderMods();};
        ModsServerTab.Click+=(_,_)=>{_modsSide=ModSide.Server;RenderMods();};
        ModsSearchBox.TextChanged+=(_,_)=>RenderMods();
        ModsRefreshButton.Click+=async (_,_)=>await ReloadModsAsync();
        CloseModsButton.Click+=(_,_)=>CloseCatalogue();
        KeyDown+=(_,e)=>{
            if(ModsPanel.IsVisible && e.Key==Avalonia.Input.Key.Escape)
            { e.Handled=true; CloseCatalogue(); }
        };
    }

    private void CloseCatalogue()
    {
        ++_copyEpoch;
        Dismiss(ShowMain);
    }
    private void OnMenuMods(object? sender,RoutedEventArgs e)
    {
        CloseAccount();
        ShowModsPanel();
    }
    private async void ShowModsPanel()
    {
        if(Locked)return;
        ModsSearchBox.Text="";
        ++_copyEpoch;
        ModCopyStatus.Text="";
        ModCopyStatus.Opacity=0;
        ModNameTitle.Text=R("НАЗВАНИЕ","NAME");
        ModVersionTitle.Text=R("ВЕРСИЯ","VERSION");
        Resources["ModCopyHint"]=R("Скопировать название","Copy name");
        ShowModal(ModsPanel);
        await ReloadModsAsync();
    }
    private Task ReloadModsAsync()
    {
        var client=ReadCatalog(ModSide.Client,_clientCatalog,_modManager.ClientPlugins);
        var server=ReadCatalog(ModSide.Server,_serverCatalog,_modManager.ServerMods);
        if(ModsPanel.IsVisible)RenderMods();
        return Task.WhenAll(client,server);
    }

    private async Task ReadCatalog(ModSide side,Catalog catalog,string directory)
    {
        if(catalog.Directory!=directory)
        {
            catalog.Directory=directory;
            catalog.Items=null;
        }
        else if(catalog.Reading)return;
        int generation=++catalog.Generation;
        catalog.Reading=true;
        catalog.Error=null;
        void FirstPage(List<ModEntry> page)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(()=>{
                if(catalog.Generation!=generation || !catalog.Reading || catalog.Items!=null)return;
                catalog.Items=page;
                if(ModsPanel.IsVisible && side==_modsSide)RenderMods();
            });
        }
        try
        {
            var items=await Task.Run(()=>ModManager.Scan(side,directory,FirstPage));
            if(catalog.Generation==generation && (catalog.Items==null || !catalog.Items.SequenceEqual(items)))
                catalog.Items=items;
        }
        catch(Exception ex)
        {
            if(catalog.Generation==generation)
            {
                catalog.Error=ex.Message;
                catalog.Items=null;
            }
        }
        finally
        {
            if(catalog.Generation==generation)
            {
                catalog.Reading=false;
                if(ModsPanel.IsVisible)RenderMods();
            }
        }
    }

    private void RenderMods()
    {
        if(!ModsPanel.IsVisible)return;
        bool client=_modsSide==ModSide.Client;
        ModsRefreshButton.IsEnabled=!_clientCatalog.Reading && !_serverCatalog.Reading;
        ModsClientTab.Classes.Set("primary",client);
        ModsServerTab.Classes.Set("primary",!client);
        ModsClientTab.Content=Loc.F("modsClientTab",_clientCatalog.Items?.Count.ToString()??"…");
        ModsServerTab.Content=Loc.F("modsServerTab",_serverCatalog.Items?.Count.ToString()??"…");
        var catalog=client?_clientCatalog:_serverCatalog;
        var q=ModsSearchBox.Text?.Trim()??"";
        var list=q.Length==0?catalog.Items:catalog.Items?.Where(m=>m.Matches(q)).ToList();
        ModsList.ItemsSource=list;
        ModsEmptyText.Text=catalog.Error ?? (catalog.Reading?Loc.T("modsLoading"):
            q.Length>0?R("По запросу ничего не найдено","No matches"):Loc.T("modsEmpty"));
        ModsEmptyText.IsVisible=list==null || list.Count==0;
    }
}
