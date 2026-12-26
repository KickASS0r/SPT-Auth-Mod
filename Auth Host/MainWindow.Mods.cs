using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Installed mods, read only, as in the SPT AUTH launcher: server mods from SPT_Runtime\user\mods and client plugins
/// from BepInEx\plugins of the game folder (the parent of SPT_Runtime). Uses the launcher's ModScanner, so both
/// programs list the same mods; plugin code is never loaded.
/// </summary>
public partial class MainWindow
{
    private sealed class Catalog
    {
        public string? Directory;
        public List<ModEntry>? Items;
        public string? Error;
        public int Generation;
        public bool Reading;
    }

    private readonly Catalog _clientCatalog = new(), _serverCatalog = new();
    private ModSide _modsSide = ModSide.Server;
    private int _copyEpoch;

    private string RuntimeFolder => Path.GetDirectoryName(Path.GetFullPath(_settings.ServerExePath))!;
    private string ServerModsFolder => Path.Combine(RuntimeFolder, "user", "mods");
    private string ClientPluginsFolder =>
        Path.Combine(Directory.GetParent(RuntimeFolder.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? RuntimeFolder, "BepInEx", "plugins");

    private void WireMods()
    {
        ModsButton.Click += async (_, _) => await ShowMods();
        ModsClientTab.Click += (_, _) => { _modsSide = ModSide.Client; RenderMods(); };
        ModsServerTab.Click += (_, _) => { _modsSide = ModSide.Server; RenderMods(); };
        ModsSearchBox.TextChanged += (_, _) => RenderMods();
        ModsRefreshButton.Click += async (_, _) => await (_diagnosisTab ? Diagnose() : ReloadMods());
        CloseModsButton.Click += (_, _) => HideModal();
        WireForge();
    }

    private void LocalizeMods()
    {
        SicButton.Content = "SIC";
        ToolTip.SetTip(SicButton, Text.T("sicHint"));
        ModsTitle.Text = Text.T("mods");
        ModsSearchBox.Watermark = Text.T("search");
        ModNameTitle.Text = Text.T("modsName");
        ModVersionTitle.Text = Text.T("modsVersion");
        ModForgeTitle.Text = "FORGE";
        ModsRefreshButton.Content = Text.T("refresh");
        CloseModsButton.Content = Text.T("close");
        Resources["ModCopyHint"] = Text.T("modsCopyHint");
        RenderMods();
    }

    private async Task ShowMods()
    {
        if (DialogOpen) return;
        ModsSearchBox.Text = "";
        ++_copyEpoch;
        ModCopyStatus.Text = "";
        // the warning on the button is why the window is opened
        if (_serverProblems > 0) _diagnosisTab = true;
        else
        {
            // so is the number of updates, and it may belong to the other list
            int client = _forge.Updates(_clientCatalog.Items), server = _forge.Updates(_serverCatalog.Items);
            if (client + server > 0) _diagnosisTab = false;
            if (server == 0 && client > 0) _modsSide = ModSide.Client;
            else if (client == 0 && server > 0) _modsSide = ModSide.Server;
        }
        RenderDiagnosisTab();
        ShowPanel(ModsPanel);
        if (!_diagnosisTab) ModsSearchBox.Focus();
        if (_diagnosisTab) _ = Diagnose();
        await ReloadMods();
    }

    private Task ReloadMods()
    {
        _forge.Refresh(RuntimeFolder);
        var client = ReadCatalog(ModSide.Client, _clientCatalog, ClientPluginsFolder);
        var server = ReadCatalog(ModSide.Server, _serverCatalog, ServerModsFolder);
        RenderMods();
        return Task.WhenAll(client, server);
    }

    private async Task ReadCatalog(ModSide side, Catalog catalog, string directory)
    {
        if (catalog.Directory != directory)
        {
            catalog.Directory = directory;
            catalog.Items = null;
        }
        else if (catalog.Reading) return;
        int generation = ++catalog.Generation;
        catalog.Reading = true;
        catalog.Error = null;
        void FirstPage(List<ModEntry> page) => Dispatcher.UIThread.Post(() =>
        {
            if (catalog.Generation != generation || !catalog.Reading || catalog.Items != null) return;
            catalog.Items = page;
            if (side == _modsSide) RenderMods();
        });
        try
        {
            var items = await Task.Run(() => ModScanner.Scan(side, directory, FirstPage));
            if (catalog.Generation == generation && (catalog.Items == null || !catalog.Items.SequenceEqual(items)))
                catalog.Items = items;
        }
        catch (Exception ex)
        {
            if (catalog.Generation == generation)
            {
                catalog.Error = ex.Message;
                catalog.Items = null;
            }
        }
        finally
        {
            if (catalog.Generation == generation)
            {
                catalog.Reading = false;
                RenderMods();
                UpdateModsButton();
            }
        }
    }

    private void RenderMods()
    {
        if (!ModsPanel.IsVisible) return;
        bool client = _modsSide == ModSide.Client;
        ModsRefreshButton.IsEnabled = !_clientCatalog.Reading && !_serverCatalog.Reading && !_diagnosing;
        ModsClientTab.Classes.Set("primary", client);
        ModsServerTab.Classes.Set("primary", !client);
        ModsClientTab.Content = ForgeView.Label(Text.F("modsClientTab", _clientCatalog.Items?.Count.ToString() ?? "…"), _forge.Updates(_clientCatalog.Items));
        ModsServerTab.Content = ForgeView.Label(Text.F("modsServerTab", _serverCatalog.Items?.Count.ToString() ?? "…"), _forge.Updates(_serverCatalog.Items));
        var catalog = client ? _clientCatalog : _serverCatalog;
        var q = ModsSearchBox.Text?.Trim() ?? "";
        var list = q.Length == 0 ? catalog.Items : catalog.Items?.Where(m => m.Matches(q)).ToList();
        ModsList.ItemsSource = list == null ? null : _forge.Rows(list);
        ModsFolderText.Text = catalog.Directory ?? "";
        ModsEmptyText.Text = catalog.Error ?? (catalog.Reading ? Text.T("modsLoading")
            : q.Length > 0 ? Text.T("modsNoMatch") : Text.T("modsEmpty"));
        ModsEmptyText.IsVisible = list == null || list.Count == 0;
        RenderDiagnosisTab();
        RenderForge();
    }

    private async void CopyModName(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name } || Clipboard is not { } clipboard) return;
        int epoch = ++_copyEpoch;
        try
        {
            await clipboard.SetTextAsync(name);
            ModCopyStatus.Text = Text.F("modsCopied", name);
        }
        catch (Exception ex)
        {
            ModCopyStatus.Text = ex.Message;
        }
        await Task.Delay(2500);
        if (epoch == _copyEpoch) ModCopyStatus.Text = "";
    }
}
