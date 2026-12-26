using System.Reflection;
using System.Text;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Updates: compares the installed versions with the releases on GitHub and installs them on request. Looks only after a
/// click or, when switched on, when the host opens and then once a day; downloads and replaces files only after the question was
/// answered with yes. Download, signature, backup and undo: <see cref="SelfUpdate"/>, shared with the launcher.
/// </summary>
public partial class MainWindow
{
    private bool _checkingUpdates, _updating;
    private bool _askedUpdates; // the running check answers a click, also one that came after it had begun
    private DateTime _nextUpdateCheck = DateTime.MaxValue; // UTC; due once the window has opened
    private string? _announcedUpdate, _foundUpdate;

    private void WireUpdates()
    {
        UpdateButton.Click += async (_, _) => await CheckUpdates(manual: true);
    }

    /// <summary>The first lines after a start: an update that just happened, or one that was cut off.</summary>
    private void ReportUpdate()
    {
        if (Program.Updated) HostLine(Text.F("updDone", Assembly.GetExecutingAssembly().GetName().Version!.ToString(3), Path.Combine(GameRoot, SelfUpdate.Folder, "backup")), LineKind.Host);
        try
        {
            if (SelfUpdate.Recover(SelfUpdate.Find(HostSettings.BaseDir))) HostLine(Text.T("updRecovered"), LineKind.Warning);
        }
        catch (UpdateException ex) when (ex.Problem == UpdateProblem.Place) { }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException)
        {
            HostLine(UpdateMessage(ex), LineKind.Error);
        }
    }

    /// <summary>Every second: a host that stays in the notification area for weeks must hear of new versions too.</summary>
    private void CheckUpdateSchedule()
    {
        if (_settings.CheckUpdates && DateTime.UtcNow >= _nextUpdateCheck) _ = CheckUpdates(manual: false);
    }

    /// <summary>Null when the server mods of SPT AUTH are at least as new as this host.</summary>
    private string? OlderMods() =>
        SelfUpdate.OlderMods(RuntimeFolder, Assembly.GetExecutingAssembly().GetName().Version!) is { Count: > 0 } older
            ? Text.F("updOlderMods", string.Join(", ", older.Select(m => $"{m.Mod} {m.Version}")), Assembly.GetExecutingAssembly().GetName().Version!.ToString(3)) : null;

    private static string UpdateMessage(Exception ex) => ex is not UpdateException update ? Text.F("updFailed", ex.Message)
        : update.Problem == UpdateProblem.Locked ? Text.T("updLocked") : Text.F("upd" + update.Problem, update.Detail);

    private async Task CheckUpdates(bool manual)
    {
        if (_updating) return;
        if (manual) Report(Text.T("updChecking"), false);
        if (_checkingUpdates)
        {
            _askedUpdates |= manual;
            return;
        }
        _checkingUpdates = true;
        _askedUpdates = manual;
        _nextUpdateCheck = DateTime.UtcNow.AddDays(1);
        UpdateButton.IsEnabled = false;
        try
        {
            var place = SelfUpdate.Find(HostSettings.BaseDir);
            // the server mods of the package belong to the server this host runs
            if (!SameFolder(place.Runtime, RuntimeFolder)) throw new UpdateException(UpdateProblem.Place, RuntimeFolder);
            var releases = await SelfUpdate.ReleasesAsync();
            var (offers, unsigned) = await SelfUpdate.CheckAsync(place, releases);
            var lines = new List<string>();
            var older = OlderMods();
            if (older != null) lines.Add(older);
            foreach (var part in place.Parts)
            {
                // two for the host when the newest version needs a newer SPT and the own version repairs older server mods
                var own = offers.Where(o => o.Part == part).ToList();
                if (own.Count == 0) lines.Add(Text.F("updCurrent", part.Name, part.Version));
                lines.AddRange(own.Select(o => Describe(o, place)));
            }
            if (GiftCodeLock() is { } gift && releases.Where(r => r.Prefix == "gift-code-lock-v").Select(r => r.Release).MaxBy(r => r.Version) is { } newest)
                lines.Add(newest.Version > gift ? Text.F("updNewer", "Gift Code Lock", gift, newest.Version) : Text.F("updCurrent", "Gift Code Lock", gift));
            // no link and no way to install: a release that does not come from the owner of the key looks like this
            if (unsigned.Count > 0) lines.Add(Text.F("updUnsigned", string.Join(", ", unsigned)));
            var result = string.Join("\n", lines);
            manual = _askedUpdates;
            // the daily check says the same thing only once
            bool known = !manual && result == _announcedUpdate;
            _announcedUpdate = result;
            Report(result, manual || !known && (offers.Count > 0 || unsigned.Count > 0 || older != null));
            var ready = offers.Where(o => !o.NeedsNewerSpt(place)).ToList();
            // what can be installed; is there nothing, the version that needs a newer SPT, and which
            _foundUpdate = offers.Count == 0 ? null : string.Join(", ", ready.Count > 0 ? ready.Select(o => $"{o.Part.Name} {o.Release.Version}")
                : offers.Select(o => $"{o.Part.Name} {o.Release.Version} (SPT {o.Signed.MinSpt}+)"));
            UpdateTray(_trayStatus);
            if (known) return;
            if (ready.Count == 0)
            {
                if (offers.Count > 0 && !manual) Notify(Text.T("updTitle"), result, problem: false);
                if (manual) ShowCovered(result);
                return;
            }
            // found on its own: a message is enough, the server may be starting right now
            // a question that opened meanwhile (stop the server, restore) stays in front, the lines above tell enough
            if (manual)
            {
                if (!DialogOpen || SettingsPanel.IsVisible) await OfferUpdate(place, ready);
            }
            else
                Notify(Text.T("updTitle"), string.Join("\n", ready.Select(o => $"{o.Part.Name} {o.Release.Version}")), problem: false, open: OpenFoundUpdate);
        }
        catch (Exception ex)
        {
            // started with Windows the network may not be there yet
            _nextUpdateCheck = DateTime.UtcNow.AddHours(1);
            manual = _askedUpdates;
            Report(UpdateMessage(ex), manual);
            if (manual) ShowCovered(UpdateMessage(ex));
        }
        finally
        {
            _checkingUpdates = false;
            UpdateButton.IsEnabled = !_updating;
        }
    }

    /// <summary>Players, mods and the like cover the console: what was asked for from the icon needs a window of its own there.</summary>
    private void ShowCovered(string text)
    {
        if (ModalBackdrop.IsVisible && !SettingsPanel.IsVisible && !DialogOpen) _ = Confirm(Text.T("updTitle"), text, "OK", Text.T("cancel"));
    }

    /// <summary>From the message or the menu of the icon. Looks again: what was found may be days old.</summary>
    private void OpenFoundUpdate()
    {
        ShowFromTray();
        if (DialogOpen) return;
        // open settings cover the console: the result must be on the page that is in front
        ShowSettingsPage(UpdatesTab);
        _ = CheckUpdates(manual: true);
    }

    private static string Describe(SelfUpdate.Offer offer, SelfUpdate.Place place) =>
        offer.NeedsNewerSpt(place) ? Text.F("updNeedsSpt", offer.Part.Name, offer.Release.Version, offer.Signed.MinSpt, place.Spt)
        : offer.Release.Version == offer.Part.Version ? Text.F("updRepair", offer.Part.Name, offer.Release.Version, (offer.Signed.Size / 1048576.0).ToString("0.0"))
        : Text.F("updReady", offer.Part.Name, offer.Part.Version, offer.Release.Version, (offer.Signed.Size / 1048576.0).ToString("0.0"));

    private Version? GiftCodeLock()
    {
        try
        {
            var dll = Path.Combine(ServerModsFolder, "GiftCodeLock", "GiftCodeLock.dll");
            return File.Exists(dll) && AssemblyName.GetAssemblyName(dll).Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : null;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException) { return null; }
    }

    private async Task OfferUpdate(SelfUpdate.Place place, List<SelfUpdate.Offer> offers)
    {
        if (_updating) return;
        var first = offers.FirstOrDefault(o => o.Part.TagPrefix == "auth-host-v") ?? offers[0];
        var text = new StringBuilder(string.Join("\n", offers.Select(o => Describe(o, place)))).Append("\n\n")
            .Append(first.Release.Url).Append("\n\n").Append(Text.T("updAsk"));
        // last and with a heading: whoever controls the page on GitHub controls this text
        if (SelfUpdate.Notes(first.Release.Notes, Text.Language == "de") is { Length: > 0 } notes) text.Append("\n\n").Append(Text.T("updNotes")).Append('\n').Append(notes);
        var answer = Confirm(Text.T("updTitle"), text.ToString(), Text.T("updYes"), Text.T("updLater"));
        // the window opens after a wait for GitHub: a key pressed at that moment must not agree
        ConfirmNo.Focus();
        if (!await answer) return;

        // stopping the server is a decision of its own: players may be on it
        if (UpdateBlocker(place) is { } blocker)
        {
            Report(blocker, true);
            await Confirm(Text.T("updTitle"), blocker, "OK", Text.T("cancel"));
            return;
        }
        ShowSettingsPage(UpdatesTab); // the progress is shown there
        _updating = _busy = true;
        UpdateButton.IsEnabled = StartButton.IsEnabled = false;
        bool done = false;
        try
        {
            var packages = new List<(SelfUpdate.Offer, byte[])>();
            foreach (var offer in offers)
            {
                var name = $"{offer.Part.Name} {offer.Release.Version}";
                Report(Text.F("updLoading", name, 0), true);
                var progress = new Progress<long>(bytes => { if (_updating) UpdateText.Text = Text.F("updLoading", name, bytes * 100 / offer.Signed!.Size); });
                packages.Add((offer, await SelfUpdate.DownloadAsync(offer, progress)));
            }
            Report(Text.T("updInstalling"), true);
            var backup = await Task.Run(() => SelfUpdate.Install(place, packages));
            Report(Text.F("updRestarting", backup), true);
            done = true;
            try { SelfUpdate.StartNew(); }
            catch (Exception ex)
            {
                Report(Text.F("updStartByHand", ex.Message), true);
                await Confirm(Text.T("updTitle"), Text.F("updStartByHand", ex.Message), "OK", Text.T("cancel"));
            }
        }
        catch (Exception ex)
        {
            Report(UpdateMessage(ex), true);
        }
        finally
        {
            _updating = _busy = false;
            if (!done)
            {
                UpdateButton.IsEnabled = true;
                SetState(_state);
            }
        }
        if (done) Close();
        // the message is in the console as well; another question must not lose its place
        else if (!DialogOpen) await Confirm(Text.T("updTitle"), UpdateText.Text ?? "", "OK", Text.T("cancel"));
    }

    private string? UpdateBlocker(SelfUpdate.Place place) =>
        _server.Running || _state == State.Foreign ? Text.T("updStopServer")
        : _busy || BackupBusy ? Text.T("updBusy")
        // taking the restore back later would also take back the new server mods
        : Backup.Unfinished(RuntimeFolder) ? Text.T("bakUnfinished")
        : SelfUpdate.Blockers(place) is { Count: > 0 } running ? Text.F("updRunning", string.Join(", ", running)) : null;

    private void Report(string text, bool show)
    {
        UpdateText.IsVisible = true;
        UpdateText.Text = text;
        if (show) HostLine(text, LineKind.Host);
    }
}
