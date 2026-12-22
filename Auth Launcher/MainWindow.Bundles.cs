using System.Text;
using SptAuth.Services;
using SptAuth.Sync;

namespace SptAuth;

/// <summary>Asset bundles of the server's mods: shown and fetched before the game starts, in the panel of the mod sync.</summary>
public partial class MainWindow
{
    /// <summary>false: cancelled, the start stops here. Throws when the download failed.</summary>
    private async Task<bool> FetchBundlesAsync(string gamePath, string runtime, bool local, IReadOnlyList<BundleManifestItem> manifest)
    {
        if (_api is not { } api || manifest.Count == 0) return true;
        PlayText.Text = R("Проверка модов…", "Checking mods…");
        var missing = await Task.Run(() => GameReadiness.MissingBundles(gamePath, runtime, local, manifest));
        if (missing.Count == 0) return true;

        ShowBundleChoice(api.Address, missing);
        _syncChoice = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int choice = await _syncChoice.Task;
        _syncChoice = null;
        string cancelled = R("Загрузка отменена.", "Download cancelled.");
        if (choice != 2)
        {
            await DismissAsync(ShowMain);
            SetStatus(cancelled);
            return false;
        }

        ShowSyncProgress();
        SyncFileBar.IsVisible = false; // several files at once, only the total says something
        using var cancel = new CancellationTokenSource();
        _syncCancel = cancel;
        var speed = new SpeedMeter();
        var progress = new Progress<SyncProgress>(p => { UpdateSyncProgress(p, speed); SyncFileSize.Text = ""; });
        try
        {
            await Task.Run(() => BundleService.DownloadAsync(api, gamePath, missing, progress, cancel.Token));
            SyncStats.Text = R("Готово", "Done") + " · " + SyncRules.FormatBytes(missing.Sum(b => b.Size));
            SyncSpeed.Text = "";
            await Task.Delay(500);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetStatus(cancelled);
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException)
        {
            throw new IOException(R("Не удалось загрузить файлы модов: ", "Could not download the mod files: ") + ex.Message, ex);
        }
        finally
        {
            _syncCancel = null;
            await DismissAsync(ShowMain);
        }
    }

    private void ShowBundleChoice(string address, IReadOnlyList<BundleManifestItem> missing)
    {
        SyncTitle.Text = R("Файлы модов (бандлы)", "Mod files (bundles)");
        SyncSummary.Text = Loc.Choice("Модам сервера {0} нужны эти файлы. Загрузить: {1} файлов, {2}.", "The mods of server {0} need these files. To download: {1} files, {2}.")
            .Replace("{0}", address).Replace("{1}", missing.Count.ToString()).Replace("{2}", SyncRules.FormatBytes(missing.Sum(b => b.Size)));
        var list = new StringBuilder();
        foreach (var bundle in missing.Take(300))
            list.Append("↓  ").Append(bundle.FileName).Append("   ").AppendLine(SyncRules.FormatBytes(bundle.Size));
        if (missing.Count > 300) list.Append(Loc.Choice("… и ещё {0}", "… and {0} more").Replace("{0}", (missing.Count - 300).ToString()));
        SyncList.Text = list.ToString().TrimEnd();
        SyncListBox.IsVisible = true;
        SyncRemove.IsVisible = SyncProgressBox.IsVisible = SyncSkip.IsVisible = false;
        SyncCancel.Content = R("Отмена", "Cancel");
        SyncStart.Content = R("Загрузить и играть", "Download and play");
        SyncStart.IsVisible = SyncStart.IsEnabled = true;
        ShowModal(SyncPanel);
    }
}
