using System.Text.Json;
using SptAuth.Host;
using SptAuth.Shared;

namespace SptAuth.Linux;

/// <summary>Mods the owner chose in the SIC, same rules as MainWindow.ModInstall.cs of SPT AUTH Host.</summary>
public sealed partial class Service
{
    private static readonly TimeSpan TrialTimeout = TimeSpan.FromMinutes(10);
    /// <summary>In place, but not proven yet.</summary>
    private volatile ModInstall.Plan? _trial;
    private volatile string? _trialProblem;
    /// <summary>The server has answered with the new mods.</summary>
    private volatile bool _trialWorks;
    private DateTime _installDue, _installWarnedAt;
    private int _installWaits;
    private bool _installWarned, _installUnreadable;

    /// <summary>Right before the start. False: untested mods are stuck in place, the server must not start.</summary>
    private bool PrepareInstall()
    {
        _trialProblem = null;
        _trialWorks = false;
        ForgetInstall();
        var begun = ModInstall.Begin(_config.Runtime);
        _trial = begun.Trial;
        if (begun.Outcome is { } outcome) Tell(outcome);
        if (begun.Warning is { } warning) Say(Text.F("miUnreadable", ConsoleChannel.Clean(warning)));
        if (begun.Blocked is { } blocked) Say(Text.F(begun.Unread ? "miUnread" : "miBlocked", ConsoleChannel.Clean(blocked)));
        if (begun.Trial is { } trial) Say(Text.F("miTry", ConsoleChannel.Clean(trial.Mods)));
        return begun.Blocked is null;
    }

    private void ForgetInstall() => (_installWarned, _installWaits, _installDue) = (false, 0, default);

    private void Tell(ModInstall.Outcome outcome)
    {
        var mods = ConsoleChannel.Clean(outcome.Mods);
        Say(outcome.Problem is { } problem ? Text.F("miFailed", mods, Text.T("miP-" + problem)) : Text.F("miDone", mods));
        if (outcome.Left is { } left) Say(Text.F("miLeft", string.Join(", ", left)));
    }

    /// <summary>Server off. False when a server mod could not be taken out; the next start tries again.</summary>
    private bool EndTrial(bool wanted)
    {
        var trial = _trial!;
        _trial = null;
        if (wanted && _trialWorks && _trialProblem is null)
        {
            try { Tell(ModInstall.Confirm(_config.Runtime, trial)); }
            catch (IOException ex) { Say(Text.F("miLost", ConsoleChannel.Clean(ex.Message))); }
            return true;
        }
        try
        {
            Tell(ModInstall.Undo(_config.Runtime, trial, _trialProblem ?? (wanted ? "interrupted" : "ended")));
            return true;
        }
        catch (IOException ex)
        {
            Say(Text.F("miBlocked", ConsoleChannel.Clean(ex.Message)));
            return false;
        }
    }

    private async Task FailTrial(Server server, string problem)
    {
        _trialProblem ??= problem;
        await server.End();
    }

    /// <summary>Runs beside <see cref="Guard"/>, which asks for the password protection.</summary>
    private async Task Trial(Server server)
    {
        bool expected = Protection.Wanted(_config.Runtime), told = false;
        DateTime? listening = null, works = null;
        var retry = DateTime.MinValue;
        while (_trial is { } trial && server.Running && !_shutdown.IsCancellationRequested)
        {
            if (server.ModsOff) { await FailTrial(server, "mods-off"); return; }
            // _protection is known once the server answers
            if (server.Ready && _trialProblem is null && _protection is { } protection && (protection == "active" || !expected))
            {
                works ??= DateTime.Now;
                _trialWorks = true;
                if (DateTime.Now - works > ModInstall.Proof) try
                {
                    var outcome = ModInstall.Confirm(_config.Runtime, trial);
                    _trial = null;
                    Tell(outcome);
                    return;
                }
                catch (IOException ex)
                {
                    if (!told) Say(Text.F("miUnsaved", ConsoleChannel.Clean(ex.Message)));
                    told = true;
                }
            }
            else if (DateTime.Now - server.StartedAt > TrialTimeout && DateTime.Now > retry)
            {
                if (!server.Ready) { await FailTrial(server, "timeout"); return; }
                // it runs, players may be on it: it saves before it ends; when that fails it goes on and is asked again later
                _trialProblem = "timeout";
                if (await server.Stop(force: false))
                {
                    if (server.StoppedUnsaved) Say(Unsaved);
                    return;
                }
                _trialProblem = null;
                retry = DateTime.Now.AddMinutes(1);
            }
            else if (!server.Ready && _protection is not null)
            {
                listening ??= DateTime.Now;
                if (DateTime.Now - listening > Diagnosis.StartFailureGrace) { await FailTrial(server, "not-ready"); return; }
            }
            try { await Task.Delay(1000, _shutdown.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    // ---------- restart for them ----------

    /// <summary>Called every second.</summary>
    private void CheckInstall()
    {
        if (_server is not { Ready: true, InstallWanted: true } server || _restarting || _backupGate.CurrentCount == 0 || DateTime.Now < _installDue) return;
        _restarting = true;
        _ = Install(server);
    }

    private async Task Install(Server server)
    {
        try
        {
            // the owner can take it back in the SIC until the server stops
            if (Waiting() is not { } plan)
            {
                if (_installUnreadable)
                {
                    _installDue = DateTime.Now.AddSeconds(10);
                    return;
                }
                server.InstallWanted = false;
                bool told = _installWarned || _installWaits > 0;
                ForgetInstall();
                if (told) await Tell(server, "The server restart for new mods is cancelled.");
                return;
            }
            if (_installDue == default) Say(Text.F("miWanted", ConsoleChannel.Clean(plan.Mods)));
            // a backup came in between: players would be surprised
            if (_installWarned && DateTime.Now - _installWarnedAt > TimeSpan.FromMinutes(2)) _installWarned = false;
            var players = await States(server);
            if (_server != server || !server.Running) return; // ended or started anew while it was asked
            // no answer is no "nobody plays": it waits as well, but not for ever
            if ((players is null || players.Contains("raid")) && _installWaits < MaxPostpones)
            {
                _installWaits++;
                _installWarned = false;
                _installDue = DateTime.Now.AddMinutes(PostponeMinutes);
                if (players is null) Say($"The server did not say whether a raid is running, the restart waits {PostponeMinutes} minutes");
                await Tell(server, players is null ? $"Server restart for new mods postponed by {PostponeMinutes} minutes."
                    : $"The server restarts to install mods as soon as running raids are over (checked again in {PostponeMinutes} minutes).");
                return;
            }
            if (!_installWarned && (players is null || players.Any(p => p is "raid" or "online")))
            {
                _installWarned = true;
                _installWarnedAt = DateTime.Now;
                _installDue = DateTime.Now.AddMinutes(1);
                await Tell(server, "Server restart in 1 minute to install mods. Please finish your raid and return to the menu.");
                return;
            }
            if (Waiting() is null || !server.Running) return;
            server.InstallWanted = false;
            Say(Text.T("miRestart"));
            _restartWanted = true;
            if (!await server.Stop(force: false))
            {
                _restartWanted = false;
                ForgetInstall();
                Say("Saving failed, the server keeps running. The mods are installed with its next start.");
            }
            else if (server.StoppedUnsaved) Say(Unsaved);
        }
        catch (Exception ex) { Say("Mod installation: " + ex.Message); }
        finally { _restarting = false; }
    }

    /// <summary>Null when there is none, or when it cannot be read right now (<see cref="_installUnreadable"/>).</summary>
    private ModInstall.Plan? Waiting()
    {
        _installUnreadable = false;
        try { return ModInstall.Read(_config.Runtime) is { State: ModInstall.Ready } plan ? plan : null; }
        catch (ModInstall.DamagedException ex) { Say(Text.F("miUnreadable", ConsoleChannel.Clean(ex.Message))); }
        catch (IOException) { _installUnreadable = true; }
        return null;
    }

    /// <summary>Null when the server did not answer.</summary>
    private static async Task<List<string?>?> States(Server server)
    {
        const string kind = "@json players ";
        try
        {
            var line = (await server.Run("players --json")).FirstOrDefault(l => l.StartsWith(kind, StringComparison.Ordinal));
            if (line is null) return null;
            using var json = JsonDocument.Parse(line[kind.Length..]);
            return [.. json.RootElement.EnumerateArray().Select(p => p.GetProperty("state").GetString())];
        }
        catch (Exception ex) when (ex is UserError or JsonException) { return null; }
    }
}
