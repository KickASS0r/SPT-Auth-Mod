using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using SptAuth.Services;
using SptAuth.Sync;

namespace SptAuth;

/// <summary>
/// Mod sync before the game starts: the server (SptAuth.Server 1.5.0+) lists the client files it hands out, the
/// launcher shows what changes and fetches it with live progress. Runs before the game, so no restart is needed.
/// </summary>
public partial class MainWindow
{
    private TaskCompletionSource<int>? _syncChoice; // 0 cancel, 1 play without sync, 2 sync
    private CancellationTokenSource? _syncCancel;

    private void SetupModSync()
    {
        SyncCancel.Click += (_, _) => CancelSync();
        SyncSkip.Click += (_, _) => _syncChoice?.TrySetResult(1);
        SyncStart.Click += (_, _) => _syncChoice?.TrySetResult(2);
        KeyDown += (_, e) =>
        {
            if (SyncPanel.IsVisible && e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; CancelSync(); }
        };
    }

    private void CancelSync()
    {
        if (_syncCancel is { } running) running.Cancel();
        else _syncChoice?.TrySetResult(0);
    }

    private static bool SameFolder(string a, string? b) =>
        b is not null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>false: the start stops here (cancelled). Throws when the sync failed.</summary>
    private async Task<bool> SyncModsAsync(string gamePath)
    {
        if (_api is not { } api) return true;
        // the server's own game folder is the source itself
        if (Local && SameFolder(gamePath, Path.GetDirectoryName(Path.GetFullPath(_settings.Runtime)))) return true;

        PlayText.Text = R("Проверка модов…", "Checking mods…");
        SyncManifest? manifest;
        try { manifest = await api.GetSyncManifestAsync("player", CancellationToken.None); }
        catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message); }
        if (manifest is null) return true; // server without mod sync
        if (await PlanSyncAsync(manifest, gamePath) is not { } plan)
        {
            SetStatus(R("Синхронизация модов отменена.", "Mod sync cancelled."));
            return false;
        }
        if (plan.Empty)
        {
            if (SyncPanel.IsVisible) await DismissAsync(ShowMain);
            return true;
        }

        ShowSyncChoice(api.Address, manifest, plan);
        _syncChoice = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int choice = await _syncChoice.Task;
        _syncChoice = null;
        if (choice != 2)
        {
            await DismissAsync(ShowMain);
            if (choice == 0) SetStatus(R("Синхронизация модов отменена.", "Mod sync cancelled."));
            return choice == 1;
        }

        bool remove = SyncRemove.IsVisible && SyncRemove.IsChecked == true;
        ShowSyncProgress();
        using var cancel = new CancellationTokenSource();
        _syncCancel = cancel;
        var speed = new SpeedMeter();
        var progress = new Progress<SyncProgress>(p => UpdateSyncProgress(p, speed));
        await api.ReportSyncAsync("start", plan.Download.Count, plan.DownloadBytes);
        try
        {
            await ModSyncService.ApplyAsync(api, gamePath, manifest, plan, remove, progress, cancel.Token);
            await api.ReportSyncAsync("done");
            SyncStats.Text = R("Готово", "Done") + " · " + SyncRules.FormatBytes(plan.DownloadBytes);
            SyncSpeed.Text = "";
            await Task.Delay(500);
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await api.ReportSyncAsync("cancel");
            SetStatus(R("Синхронизация модов отменена.", "Mod sync cancelled."));
            return false;
        }
        catch (OperationCanceledException ex) // nobody cancelled: a time limit ran out
        {
            await api.ReportSyncAsync("failed");
            throw new IOException(R("Синхронизация модов не удалась: ", "Mod sync failed: ") + Loc.Message("The server did not answer in time. Please try again."), ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException)
        {
            await api.ReportSyncAsync("failed");
            throw new IOException(R("Синхронизация модов не удалась: ", "Mod sync failed: ") + ex.Message, ex);
        }
        finally
        {
            _syncCancel = null;
            await DismissAsync(ShowMain);
        }
    }

    /// <summary>
    /// Compares the files, null when the player cancelled. Reading a large mod folder for the first time takes a while:
    /// after a moment a window with "Cancel" appears instead of a launcher that seems to hang.
    /// </summary>
    private async Task<SyncPlan?> PlanSyncAsync(SyncManifest manifest, string gamePath)
    {
        using var cancel = new CancellationTokenSource();
        _syncCancel = cancel;
        bool done = false;
        try
        {
            var token = cancel.Token;
            var work = Task.Run(() => ModSyncService.Plan(manifest, gamePath, token), token);
            if (await Task.WhenAny(work, Task.Delay(1500)) != work)
            {
                SyncTitle.Text = R("Синхронизация модов", "Mod sync");
                SyncSummary.Text = R("Проверка модов…", "Checking mods…");
                SyncCancel.Content = R("Отмена", "Cancel");
                SyncRemove.IsVisible = false;
                ShowSyncProgress();
                SyncFile.Text = "";
                SyncFileBar.IsVisible = false;
                SyncTotalBar.IsIndeterminate = true;
                ShowModal(SyncPanel);
            }
            var plan = await work.WaitAsync(token); // one large file may still be read to its end behind it
            done = true;
            return plan;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        finally
        {
            _syncCancel = null;
            SyncTotalBar.IsIndeterminate = false;
            if (!done && SyncPanel.IsVisible) await DismissAsync(ShowMain);
        }
    }

    private void ShowSyncChoice(string address, SyncManifest manifest, SyncPlan plan)
    {
        SyncTitle.Text = R("Синхронизация модов", "Mod sync");
        var summary = new StringBuilder();
        summary.Append(Loc.Choice("Сервер {0} задаёт моды клиента.", "Server {0} sets the client mods.").Replace("{0}", address));
        if (plan.Download.Count > 0)
            summary.Append(' ').Append(Loc.Choice("Загрузить: {0} файлов, {1}.", "To download: {0} files, {1}.")
                .Replace("{0}", plan.Download.Count.ToString()).Replace("{1}", SyncRules.FormatBytes(plan.DownloadBytes)));
        if (plan.Remove.Count > 0)
            summary.Append(' ').Append(Loc.Choice("Нет на сервере: {0} файлов.", "Not on the server: {0} files.").Replace("{0}", plan.Remove.Count.ToString()));
        var code = plan.Download.Where(f => SyncRules.IsCode(f.Path)).ToList();
        if (code.Count > 0)
            summary.Append("\n\n⚠  ").Append(Loc.Choice(
                "Программных файлов: {0}. Они будут работать на этом ПК с твоими правами. Синхронизируйся только с серверами, владельцу которых доверяешь.",
                "Program files among them: {0}. They will run on this PC with your rights. Only sync with servers whose owner you trust.").Replace("{0}", code.Count.ToString()));
        SyncSummary.Text = summary.ToString();

        // every file, and what matters first: program code, then what gets removed, then the rest
        SyncList.ItemsSource = code.Select(f => "⚠  ↓  " + f.Path + "   " + SyncRules.FormatBytes(f.Size))
            .Concat(plan.Remove.Select(r => "✕  " + r))
            .Concat(plan.Download.Where(f => !SyncRules.IsCode(f.Path)).Select(f => "↓  " + f.Path + "   " + SyncRules.FormatBytes(f.Size)))
            .ToList();
        SyncListBox.IsVisible = true;

        SyncRemove.Content = R("Удалить файлы, которых нет на сервере (копия в SptAuth-sync\\backup)",
            "Remove files the server does not have (backup in SptAuth-sync\\backup)");
        SyncRemove.IsVisible = plan.Remove.Count > 0;
        SyncRemove.IsChecked = true;
        SyncRemove.IsEnabled = true;
        SyncProgressBox.IsVisible = false;
        SyncCancel.Content = R("Отмена", "Cancel");
        SyncSkip.Content = R("Играть без синхронизации", "Play without sync");
        SyncSkip.IsVisible = !manifest.Required;
        SyncSkip.IsEnabled = SyncStart.IsEnabled = true;
        SyncStart.Content = R("Синхронизировать и играть", "Sync and play");
        SyncStart.IsVisible = true;
        ShowModal(SyncPanel);
    }

    private void ShowSyncProgress()
    {
        SyncListBox.IsVisible = false;
        SyncRemove.IsEnabled = false;
        SyncSkip.IsVisible = SyncStart.IsVisible = false;
        SyncProgressBox.IsVisible = true;
        SyncFile.Text = R("Подключение…", "Connecting…");
        SyncFileSize.Text = SyncStats.Text = SyncSpeed.Text = "";
        SyncFileBar.IsVisible = true;
        SyncFileBar.Value = SyncTotalBar.Value = 0;
    }

    private void UpdateSyncProgress(SyncProgress p, SpeedMeter speed)
    {
        double rate = speed.Add(p.Done);
        SyncFile.Text = p.File;
        SyncFileSize.Text = SyncRules.FormatBytes(p.FileDone) + " / " + SyncRules.FormatBytes(p.FileSize);
        SyncFileBar.Value = p.FileSize > 0 ? (double)p.FileDone / p.FileSize : 1;
        SyncTotalBar.Value = p.Total > 0 ? (double)p.Done / p.Total : 1;
        SyncStats.Text = SyncRules.FormatBytes(p.Done) + " / " + SyncRules.FormatBytes(p.Total) + "  ·  " +
            Loc.Choice("{0} из {1} файлов", "{0} of {1} files").Replace("{0}", p.FilesDone.ToString()).Replace("{1}", p.Files.ToString()) +
            "  ·  " + (p.Total > 0 ? (int)(100.0 * p.Done / p.Total) : 100) + " %";
        if (rate > 0)
        {
            SyncSpeed.Text = SyncRules.FormatBytes((long)rate) + "/s" +
                (SyncRules.TimeLeft(p.Total - p.Done, rate) is { } left ? "  ·  " + R("осталось", "left") + " " + left : "");
        }
    }

    /// <summary>Download rate over the last few seconds.</summary>
    private sealed class SpeedMeter
    {
        private readonly Queue<(double Time, long Bytes)> _samples = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public double Add(long bytes)
        {
            double now = _clock.Elapsed.TotalSeconds;
            _samples.Enqueue((now, bytes));
            while (_samples.Count > 2 && now - _samples.Peek().Time > 3) _samples.Dequeue();
            var first = _samples.Peek();
            return now - first.Time > 0.2 ? (bytes - first.Bytes) / (now - first.Time) : 0;
        }
    }
}
