using System.Reflection;
using System.Text;
using SptAuth.Services;

namespace SptAuth.Host;

/// <summary>
/// Updates: compares the installed versions with the releases on GitHub and installs them on request. Looks only after a
/// click or, when switched on, once when the host opens; downloads and replaces files only after the question was
/// answered with yes. Download, signature, backup and undo: <see cref="SelfUpdate"/>, shared with the launcher.
/// </summary>
public partial class MainWindow
{
    private bool _checkingUpdates, _updating;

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

    private static string UpdateMessage(Exception ex) => ex is not UpdateException update ? Text.F("updFailed", ex.Message)
        : update.Problem == UpdateProblem.Locked ? Text.T("updLocked") : Text.F("upd" + update.Problem, update.Detail);

    private async Task CheckUpdates(bool manual)
    {
        if (_checkingUpdates || _updating) return;
        _checkingUpdates = true;
        UpdateButton.IsEnabled = false;
        if (manual) Report(Text.T("updChecking"), false);
        try
        {
            var place = SelfUpdate.Find(HostSettings.BaseDir);
            // the server mods of the package belong to the server this host runs
            if (!SameFolder(place.Runtime, RuntimeFolder)) throw new UpdateException(UpdateProblem.Place, RuntimeFolder);
            var releases = await SelfUpdate.ReleasesAsync();
            var (offers, unsigned) = await SelfUpdate.CheckAsync(place, releases);
            var lines = new List<string>();
            foreach (var part in place.Parts)
                lines.Add(offers.FirstOrDefault(o => o.Part == part) is { } offer ? Describe(offer, place) : Text.F("updCurrent", part.Name, part.Version));
            if (GiftCodeLock() is { } gift && releases.Where(r => r.Prefix == "gift-code-lock-v").Select(r => r.Release).MaxBy(r => r.Version) is { } newest)
                lines.Add(newest.Version > gift ? Text.F("updNewer", "Gift Code Lock", gift, newest.Version) : Text.F("updCurrent", "Gift Code Lock", gift));
            // no link and no way to install: a release that does not come from the owner of the key looks like this
            if (unsigned.Count > 0) lines.Add(Text.F("updUnsigned", string.Join(", ", unsigned)));
            Report(string.Join("\n", lines), manual || offers.Count > 0 || unsigned.Count > 0);
            var ready = offers.Where(o => !o.NeedsNewerSpt(place)).ToList();
            if (ready.Count == 0)
            {
                if (offers.Count > 0 && !manual) Notify(Text.T("updTitle"), string.Join("\n", lines), problem: false);
                return;
            }
            // found on its own: a message is enough, the server may be starting right now
            // a question that opened meanwhile (stop the server, restore) stays in front, the lines above tell enough
            if (manual)
            {
                if (!DialogOpen || SettingsPanel.IsVisible) await OfferUpdate(place, ready);
            }
            else
                Notify(Text.T("updTitle"), string.Join("\n", ready.Select(o => $"{o.Part.Name} {o.Release.Version}")), problem: false, open: () =>
                {
                    ShowFromTray();
                    // looks again: the message may be hours old
                    if (!DialogOpen) _ = CheckUpdates(manual: true);
                });
        }
        catch (Exception ex)
        {
            Report(UpdateMessage(ex), manual);
        }
        finally
        {
            _checkingUpdates = false;
            UpdateButton.IsEnabled = !_updating;
        }
    }

    private static string Describe(SelfUpdate.Offer offer, SelfUpdate.Place place) =>
        offer.NeedsNewerSpt(place) ? Text.F("updNeedsSpt", offer.Part.Name, offer.Release.Version, offer.Signed.MinSpt, place.Spt)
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
        : SelfUpdate.Blockers(place) is { Count: > 0 } running ? Text.F("updRunning", string.Join(", ", running)) : null;

    private void Report(string text, bool show)
    {
        UpdateText.IsVisible = true;
        UpdateText.Text = text;
        if (show) HostLine(text, LineKind.Host);
    }
}
