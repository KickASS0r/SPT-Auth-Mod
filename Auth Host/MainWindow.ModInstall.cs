using System.Text.Json;
using Avalonia.Threading;
using SptAuth.Shared;

namespace SptAuth.Host;

/// <summary>
/// Installs mods the owner chose in the SIC. The Authenticator loads and checks them, the host restarts the server (raids
/// first, like the daily restart), puts them in place while it is off and takes them out again when it does not come up.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan TrialTimeout = TimeSpan.FromMinutes(10);
    /// <summary>In place, but not proven yet.</summary>
    private ModInstall.Plan? _trial;
    private string? _trialProblem;
    /// <summary>Since when the server answers with the new mods.</summary>
    private DateTime? _trialWorks;
    private DateTime _trialRetry;
    private bool _trialTold;

    private bool _installWanted, _installWarned, _installUnreadable;
    private int _installWaits;
    private DateTime _installDue, _installWarnedAt;

    // ---------- start with new mods ----------

    /// <summary>Right before the start. False: untested mods are stuck in place, the server must not start.</summary>
    private bool PrepareInstall()
    {
        _trial = null;
        _trialProblem = null;
        _trialWorks = null;
        _trialRetry = default;
        _trialTold = _installWanted = false;
        var begun = ModInstall.Begin(RuntimeFolder);
        if (begun.Outcome is { } outcome) ShowOutcome(outcome);
        if (begun.Warning is { } warning) HostLine(Text.F("miUnreadable", ConsoleChannel.Clean(warning)), LineKind.Warning);
        if (begun.Blocked is { } blocked)
        {
            ShowBlocked(begun.Unread ? "miUnread" : "miBlocked", blocked);
            return false;
        }
        if (begun.Trial is { } trial)
        {
            _trial = trial;
            HostLine(Text.F("miTry", ConsoleChannel.Clean(trial.Mods)), LineKind.Host);
        }
        return true;
    }

    /// <summary>The server does not work with the new mods: it is ended, <see cref="EndTrial"/> does the rest. False without new mods.</summary>
    private bool FailTrial(string problem)
    {
        if (_trial is null) return false;
        // a stop saves and takes its time, but without mods nothing can save and nobody is kept out
        if (_userStop && problem != "mods-off") return true;
        // it could not save and still has the progress of the players: the usual warning has to do
        if (_server.StopRefused && problem != "mods-off") return false;
        _trialProblem ??= problem;
        _server.Kill();
        return true;
    }

    /// <summary>The server has ended before the new mods were proven: takes them out and starts again without them.</summary>
    private bool EndTrial()
    {
        if (_trial is not { } trial) return false;
        _trial = null;
        bool wanted = _userStop || Environment.TickCount64 < _forcedEndUntil || _closeAllowed;
        SetState(State.Stopped);
        bool keep = wanted && _trialWorks != null && _trialProblem is null;
        try
        {
            ShowOutcome(keep ? ModInstall.Confirm(RuntimeFolder, trial)
                : ModInstall.Undo(RuntimeFolder, trial, _trialProblem ?? (wanted ? "interrupted" : "ended")));
        }
        catch (IOException ex)
        {
            if (keep)
            {
                HostLine(Text.F("miLost", ConsoleChannel.Clean(ex.Message)), LineKind.Warning);
                return true;
            }
            ShowBlocked("miBlocked", ex.Message);
            return true;
        }
        if (!wanted)
            DispatcherTimer.RunOnce(() =>
            {
                if (_state == State.Stopped && !_closeAllowed) StartServer();
            }, TimeSpan.FromSeconds(1));
        return true;
    }

    private void CheckTrial()
    {
        if (_trial is not { } trial || _trialProblem != null || !_server.Running) return;
        if (_state == State.Running && !_modsOff && !_protectionWanted && Listens()) _trialWorks ??= DateTime.Now;
        if (_trialWorks is not { } since)
        {
            if (DateTime.Now - _server.StartedAt <= TrialTimeout || DateTime.Now < _trialRetry) return;
            if (_state != State.Running || ForcedStop) FailTrial("timeout");
            else if (!_busy) _ = StopTrial("timeout");
            return;
        }
        if (DateTime.Now - since < ModInstall.Proof || _userStop || DateTime.Now < _trialRetry) return;
        try
        {
            var outcome = ModInstall.Confirm(RuntimeFolder, trial);
            _trial = null;
            ShowOutcome(outcome);
        }
        catch (IOException ex)
        {
            // as long as the plan is there the next start would take the mods out
            if (!_trialTold) HostLine(Text.F("miUnsaved", ConsoleChannel.Clean(ex.Message)), LineKind.Warning);
            _trialTold = true;
            _trialRetry = DateTime.Now.AddSeconds(10); // each try holds the window for a moment
        }

        bool Listens() => _server.ProcessId is { } pid && SicUrl(RuntimeFolder, out _) is { } url && new Uri(url).Port is var port
            && (PortOwner.Is(port, pid) ?? Diagnosis.IsListening(port));
    }

    /// <summary>The server runs, players may be on it: it saves before it ends.</summary>
    private async Task StopTrial(string problem)
    {
        _trialProblem = problem;
        _busy = true;
        try
        {
            StopAllHeadless();
            SetState(State.Stopping);
            // nobody may be there to answer a question; one that could not save is never ended by force
            var stopping = _server.StopAsync(TimeSpan.FromMinutes(5));
            while (!stopping.IsCompleted && !_server.StopRefused) await Task.WhenAny(stopping, Task.Delay(500));
            if (!_server.StopRefused && !await stopping) await _server.KillAsync();
            if (!_server.Running) return;
            // saving failed: it goes on, and is asked again later
            SetState(State.Running);
            _trialProblem = null;
            _trialRetry = DateTime.Now.AddMinutes(1);
        }
        finally { _busy = false; }
    }

    private void ShowOutcome(ModInstall.Outcome outcome)
    {
        var mods = ConsoleChannel.Clean(outcome.Mods);
        var text = outcome.Problem is { } problem ? Text.F("miFailed", mods, Text.T("miP-" + problem)) : Text.F("miDone", mods);
        if (outcome.Left is { } left) text += " " + Text.F("miLeft", string.Join(", ", left));
        HostLine(text, outcome.Problem is null ? LineKind.Host : LineKind.Error);
        Notify(Text.T("miTitle"), text, problem: outcome.Problem != null);
    }

    private void ShowBlocked(string key, string reason)
    {
        var text = Text.F(key, ConsoleChannel.Clean(reason));
        HostLine(text, LineKind.Error);
        Notice(text);
        Notify(Text.T("miTitle"), text, problem: true);
    }

    // ---------- restart for them ----------

    private void OnInstallWanted()
    {
        var plan = WaitingInstall();
        if (plan is null && !_installUnreadable) return;
        _installWanted = true;
        _installWarned = false;
        _installWaits = 0;
        _installDue = DateTime.Now;
        var text = Text.F("miWanted", ConsoleChannel.Clean(plan?.Mods ?? "…"));
        HostLine(text, LineKind.Host);
        Notify(Text.T("miTitle"), text, problem: false);
    }

    /// <summary>Null when there is none, or when it cannot be read right now (<see cref="_installUnreadable"/>).</summary>
    private ModInstall.Plan? WaitingInstall()
    {
        _installUnreadable = false;
        try { return ModInstall.Read(RuntimeFolder) is { State: ModInstall.Ready } plan ? plan : null; }
        catch (ModInstall.DamagedException ex) { HostLine(Text.F("miUnreadable", ConsoleChannel.Clean(ex.Message)), LineKind.Warning); }
        catch (IOException) { _installUnreadable = true; }
        return null;
    }

    /// <summary>Called every second.</summary>
    private void CheckInstall()
    {
        CheckTrial();
        if (!_installWanted || _restarting || _busy || _modsOff || BackupBusy || _state != State.Running || !_server.Running || DateTime.Now < _installDue) return;
        _ = RunInstall();
    }

    private async Task RunInstall()
    {
        _restarting = true;
        try
        {
            // the owner can take it back in the SIC until the server stops
            if (WaitingInstall() is null)
            {
                if (_installUnreadable)
                {
                    _installDue = DateTime.Now.AddSeconds(10);
                    return;
                }
                _installWanted = false;
                if (_installWarned || _installWaits > 0) _server.Send("msg all The server restart for new mods is cancelled.");
                return;
            }
            // a backup or an open question came in between: players would be surprised
            if (_installWarned && DateTime.Now - _installWarnedAt > TimeSpan.FromMinutes(2)) _installWarned = false;
            var asked = _server.StartedAt;
            // a server mod from before 1.10.2 cannot answer: only the warning is left
            var players = _server.OutdatedMod ? ["online"] : await Query("players --json", "players") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(p => Str(p, "state")).ToList() : null;
            if (!_server.Running || _server.StartedAt != asked) return; // ended or started anew while it was asked
            // no answer is no "nobody plays": it waits as well, but not for ever
            if ((players is null || players.Contains("raid")) && _installWaits < MaxPostpones)
            {
                _installWaits++;
                _installWarned = false;
                _installDue = DateTime.Now.AddMinutes(PostponeMinutes);
                _server.Send(players is null ? $"msg all Server restart for new mods postponed by {PostponeMinutes} minutes."
                    : $"msg all The server restarts to install mods as soon as running raids are over (checked again in {PostponeMinutes} minutes).");
                HostLine(Text.F(players is null ? "schedNoAnswer" : "schedPostponed", PostponeMinutes, _installWaits, MaxPostpones), LineKind.Warning);
                return;
            }
            if (!_installWarned && (players is null || players.Any(p => p is "raid" or "online")))
            {
                _installWarned = true;
                _installWarnedAt = DateTime.Now;
                _installDue = DateTime.Now.AddMinutes(1);
                _server.Send("msg all Server restart in 1 minute to install mods. Please finish your raid and return to the menu.");
                HostLine(Text.F("schedWarned", 1), LineKind.Host);
                return;
            }
            if (WaitingInstall() is null || _busy || BackupBusy || !_server.Running) return;
            _installWanted = false;
            HostLine(Text.T("miRestart"), LineKind.Host);
            if (await StopServer()) StartServer();
            else
            {
                HostLine(Text.T("miStopFailed"), LineKind.Warning);
                Notify(Text.T("miTitle"), Text.T("miStopFailed"), problem: true);
            }
        }
        finally
        {
            _restarting = false;
        }
    }
}
