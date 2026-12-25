using System.Text;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Updates of SPT AUTH from the releases on GitHub. Looks only after a click or, when switched on, once after the start;
/// downloads and replaces files only after the question was answered with yes. Download, signature, backup and undo:
/// <see cref="SelfUpdate"/>, shared with the host.
/// </summary>
public partial class MainWindow
{
    bool _checkingUpdates;

    void SetupUpdates()
    {
        UpdateRow.IsVisible = OperatingSystem.IsWindows();
        CheckUpdateButton.Click += async (_, _) => await CheckUpdatesAsync(manual: true);
    }

    void LocalizeUpdates()
    {
        CheckUpdatesBox.Content = R("Проверять обновления SPT AUTH на GitHub при запуске", "Look for SPT AUTH updates on GitHub at startup");
        CheckUpdateButton.Content = R("Проверить сейчас", "Check now");
    }

    /// <summary>An update that just happened, or one that was cut off by a power loss.</summary>
    string? UpdateNotice()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (SelfUpdate.Recover(SelfUpdate.Find(Settings.BaseDir)))
                return R("Последнее обновление было прервано. Прежние файлы восстановлены, обнови ещё раз.", "The last update was cut off. The previous files are back, please update again.");
        }
        catch (UpdateException ex) when (ex.Problem == UpdateProblem.Place) { }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException) { return UpdateMessage(ex); }
        return Program.Updated ? R("Обновлено до версии", "Updated to version") + " " + LauncherVersionText.Text : null;
    }

    static string UpdateMessage(Exception ex)
    {
        if (ex is not UpdateException update) return ex.Message;
        var text = update.Problem switch
        {
            UpdateProblem.Place => R("Обновление работает, только если лаунчер лежит в папке SPT_Runtime установки SPT 4.1 или 5.0. Обнови вручную.", "The updater works only when the launcher lies in the SPT_Runtime folder of an SPT 4.1 or 5.0 installation. Please update by hand."),
            UpdateProblem.Network => R("GitHub недоступен.", "GitHub cannot be reached."),
            UpdateProblem.Signature => R("Ничего не установлено: подпись недействительна. Сообщи об этом.", "Nothing was installed: the signature is not valid. Please report this."),
            UpdateProblem.Package => R("Ничего не установлено: в пакете есть лишнее для обновления.", "Nothing was installed: the package holds something that does not belong into an update."),
            UpdateProblem.Running => R("Сначала закрой эти программы:", "Close these programs first:"),
            UpdateProblem.Locked => R("Другое окно SPT AUTH сейчас обновляет эту папку.", "Another SPT AUTH window is updating this folder right now."),
            UpdateProblem.Changed => R("Установленная версия тем временем изменилась. Проверь обновления ещё раз.", "The installed version has changed meanwhile. Please check for updates again."),
            UpdateProblem.Write => R("Не удалось заменить файлы, прежняя версия восстановлена.", "The files could not be replaced, the previous version is back."),
            _ => R("Обновление не удалось, и не все прежние файлы возвращены. Они в папке резервной копии:", "The update failed and not every previous file could be put back. They are in the backup folder:"),
        };
        return update.Detail == "" ? text : text + "\n" + update.Detail;
    }

    static string Describe(SelfUpdate.Offer offer, SelfUpdate.Place place)
    {
        var line = $"{offer.Part.Name}: {offer.Part.Version} → {offer.Release.Version}";
        if (offer.NeedsNewerSpt(place)) return line + "\n" + R("Сначала обнови SPT, нужна версия", "Update SPT first, it needs version") + " " + offer.Signed.MinSpt + $" (SPT {place.Spt})";
        return line + $" ({offer.Signed.Size / 1048576.0:0.0} MB)";
    }

    async Task CheckUpdatesAsync(bool manual)
    {
        if (_checkingUpdates || !OperatingSystem.IsWindows()) return;
        _checkingUpdates = true;
        CheckUpdateButton.IsEnabled = false;
        var title = R("Обновление SPT AUTH", "SPT AUTH update");
        try
        {
            if (manual) ShowUpdateState(R("Запрос к GitHub…", "Asking GitHub…"));
            var place = SelfUpdate.Find(Settings.BaseDir);
            var (offers, unsigned) = await SelfUpdate.CheckAsync(place, await SelfUpdate.ReleasesAsync());
            // no link and no way to install: a release that does not come from the owner of the key looks like this
            var warning = unsigned.Count == 0 ? "" : R("На GitHub есть версии без действительной подписи SPT AUTH. Не устанавливай их и сообщи об этом:", "There are versions on GitHub without a valid signature of SPT AUTH. Do not install them, please report this:") + " " + string.Join(", ", unsigned);
            if (offers.Count == 0)
            {
                if (warning != "") { if (manual) ShowUpdateState(warning); else SetStatus(warning); }
                else if (manual) ShowUpdateState(R("Установлена последняя версия.", "The latest version is installed."));
                return;
            }
            var ready = offers.Where(o => !o.NeedsNewerSpt(place)).ToList();
            var body = new StringBuilder(string.Join("\n", offers.Select(o => Describe(o, place))));
            if (warning != "") body.Append("\n\n").Append(warning);
            if (manual) ShowUpdateState(body.ToString());
            // found on its own: never in front of another dialog or while something runs
            else if (Locked || ModalBackdrop.IsVisible || AcknowledgeOverlay.IsVisible || !IsVisible || IsGameRunning())
            {
                SetStatus(R("Доступно обновление SPT AUTH, см. настройки.", "An SPT AUTH update is available, see the settings."));
                return;
            }
            if (ready.Count > 0)
            {
                var first = ready.FirstOrDefault(o => o.Part.TagPrefix == "spt-auth-launcher-v") ?? ready[0];
                body.Append("\n\n").Append(first.Release.Url);
                body.Append("\n\n").Append(R(
                    "Файлы загружаются с GitHub, их подпись проверяется, затем лаунчер перезапускается. Сервер этого лаунчера сохраняется и останавливается. Профили и настройки остаются, прежние файлы лежат в SptAuth-update\\backup.",
                    "The files are downloaded from GitHub, their signature is checked, then the launcher restarts. The server of this launcher is saved and stopped for it. Profiles and settings stay, the previous files are kept in SptAuth-update\\backup."));
                // last and with a heading: whoever controls the page on GitHub controls this text
                if (SelfUpdate.Notes(first.Release.Notes, Loc.Language == "de") is { Length: > 0 } notes)
                    body.Append("\n\n").Append(R("Текст релиза на GitHub (не подписан):", "Text of the release on GitHub (not signed):")).Append("\n").Append(notes);
            }
            var answer = ready.Count == 0
                ? ShowAcknowledgement(title, body.ToString())
                : ShowAcknowledgement(title, body.ToString(), acceptText: R("Обновить", "Update now"), alternateText: R("Позже", "Later"), alternate: () => { });
            // the window may open on its own: a key pressed at that moment must not agree
            if (ready.Count > 0 && !answer.IsCompleted) AcknowledgeAlternate.Focus();
            bool yes = await answer;
            if (yes && ready.Count > 0) await InstallUpdatesAsync(place, ready, title);
        }
        catch (Exception ex)
        {
            if (manual) ShowUpdateState(UpdateMessage(ex));
            else SetStatus(UpdateMessage(ex));
        }
        finally
        {
            _checkingUpdates = false;
            CheckUpdateButton.IsEnabled = true;
        }
    }

    void ShowUpdateState(string text)
    {
        UpdateState.Text = text;
        UpdateState.IsVisible = true;
    }

    async Task InstallUpdatesAsync(SelfUpdate.Place place, List<SelfUpdate.Offer> offers, string title)
    {
        if (Locked || _isDismissing || _savingBackup || IsGameRunning())
        {
            await ShowAcknowledgement(title, Loc.T(IsGameRunning() ? "exitGameRunning" : "exitOperationInProgress"));
            return;
        }
        // before the download: a server of this launcher can be stopped here, everything else only by the user
        if (SelfUpdate.Blockers(place, ignoreServer: _server.StartedByUs) is { Count: > 0 } running)
        {
            await ShowAcknowledgement(title, UpdateMessage(new UpdateException(UpdateProblem.Running, string.Join(", ", running))));
            return;
        }
        if (SettingsPanel.IsVisible) CancelAppearance();
        _editing = true;
        UpdatePlayButton();
        string? failed = null;
        bool stopped = false;
        try
        {
            ShowLoading(title);
            var packages = new List<(SelfUpdate.Offer, byte[])>();
            foreach (var offer in offers)
            {
                var name = $"{offer.Part.Name} {offer.Release.Version}";
                var progress = new Progress<long>(bytes => { if (_editing) LoadingDetail.Text = $"{name}: {bytes * 100 / offer.Signed!.Size} %"; });
                packages.Add((offer, await SelfUpdate.DownloadAsync(offer, progress)));
            }
            if (_server.StartedByUs)
            {
                LoadingDetail.Text = Loc.T("waitingForServerStop");
                stopped = true;
                await StopOwned();
            }
            else if (!Local || _serverState == ServerState.Online) await LeaveServerAsync(_api);
            LoadingDetail.Text = R("Подпись верна, замена файлов…", "The signature is valid, replacing the files…");
            await Task.Run(() => SelfUpdate.Install(place, packages));
            try { SelfUpdate.StartNew(); }
            catch (Exception ex)
            {
                ShowMain();
                await ShowAcknowledgement(title, R("Обновление установлено. Запусти SPT AUTH ещё раз вручную.", "The update is installed. Please start SPT AUTH again by hand.") + "\n" + ex.Message);
            }
            _approvedClose = true;
            Close();
            return;
        }
        catch (Exception ex)
        {
            failed = UpdateMessage(ex);
        }
        finally
        {
            _editing = false;
            UpdatePlayButton();
        }
        if (stopped || !_ready) await InitAsync();
        else ShowMain();
        await ShowAcknowledgement(title, failed);
    }
}
