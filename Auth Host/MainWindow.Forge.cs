using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Newer versions of the installed mods on the Forge: button in the mods window, number on the button "Mods". Asks only after
/// a click; that click also starts the daily check, which can be switched off next to it. Never installs anything.
/// </summary>
public partial class MainWindow
{
    private readonly ForgeView _forge = new();

    private void WireForge()
    {
        ForgeText.Language = () => Text.Language;
        ForgeButton.Click += async (_, _) =>
        {
            if (_settings.CheckModUpdates == null)
            {
                _settings.CheckModUpdates = true;
                _settings.Save();
            }
            await ReloadMods(); // a mod updated since the list was read counts with its new version
            await CheckForge();
        };
        ForgeDailyBox.Click += (_, _) =>
        {
            _settings.CheckModUpdates = ForgeDailyBox.IsChecked == true;
            _settings.Save();
        };
    }

    private bool _modsMayBeRead; // a cut-off restore was undone first

    /// <summary>Every second. Waits while files are replaced: reading a dll would be in the way.</summary>
    private void CheckForgeSchedule()
    {
        if (_modsMayBeRead && _settings.CheckModUpdates == true && !_busy && !_updating && !BackupBusy
            && !_clientCatalog.Reading && !_serverCatalog.Reading && _forge.Due(RuntimeFolder)) _ = CheckForgeDaily();
    }

    /// <summary>Another server folder was chosen: the number on the button must not be the one of the old folder.</summary>
    private async Task ReloadMovedMods()
    {
        var reading = ReloadMods();
        UpdateModsButton();
        await reading;
    }

    private bool _forgeDaily;

    private async Task CheckForgeDaily()
    {
        if (_forgeDaily) return;
        _forgeDaily = true;
        try
        {
            await ReloadMods();
            if (_settings.CheckModUpdates == true) await CheckForge();
        }
        finally { _forgeDaily = false; }
    }

    private async Task CheckForge()
    {
        // another folder was chosen while the mods were read: the next tick tries again with its mods
        if (_forge.Checking || _clientCatalog.Reading || _serverCatalog.Reading
            || _clientCatalog.Directory != ClientPluginsFolder || _serverCatalog.Directory != ServerModsFolder) return;
        if (_clientCatalog.Items == null || _serverCatalog.Items == null)
        {
            _forge.Postpone(RuntimeFolder); // the list says why
            return;
        }
        var check = _forge.CheckAsync(AllMods(), RuntimeFolder, () => RuntimeFolder);
        RenderMods();
        await check;
        RenderMods();
        UpdateModsButton();
    }

    private List<ModEntry> AllMods() => [.. _clientCatalog.Items ?? [], .. _serverCatalog.Items ?? []];

    private void RenderForge()
    {
        ForgeButton.Content = ForgeText.T("Check");
        ForgeDailyBox.Content = ForgeText.T("Daily");
        ForgeDailyBox.IsChecked = _settings.CheckModUpdates == true;
        ForgeButton.IsVisible = ForgeRow.IsVisible = !_diagnosisTab;
        ForgeButton.IsEnabled = !_forge.Checking && !_clientCatalog.Reading && !_serverCatalog.Reading && _clientCatalog.Items != null && _serverCatalog.Items != null;
        ForgeInfo.Text = _forge.Summary(AllMods());
    }

    private void OpenForgePage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex)
        {
            _forge.Fail(ex.Message);
            RenderForge();
        }
    }
}
