using System.Globalization;
using System.Text.Json;

namespace SptAuth.Host;

/// <summary>
/// Daily restart: at the set time the players get a message <see cref="HostSettings.RestartWarnMinutes"/> minutes before
/// and one minute before ("msg all", in English like all mod texts), then the host saves and restarts the server.
/// While a player is in a raid (SPT 5.0 reports it) the restart waits 5 minutes, at most 6 times, then it runs anyway.
/// </summary>
public partial class MainWindow
{
    private const int PostponeMinutes = 5, MaxPostpones = 6;
    /// <summary>Slept through by more than this: the restart waits for the next day. A backup in the way only delays it.</summary>
    private const int MissedMinutes = 15;
    private DateTime? _restartDue;
    /// <summary>UTC, so that the change to summer time does not look like a sleeping computer.</summary>
    private DateTime _scheduleCheckedAt = DateTime.UtcNow;
    private readonly HashSet<int> _warned = [];
    private int _postponed;
    private bool _restarting;

    internal static bool TryParseTime(string? text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text?.Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);

    private DateTime? NextRestart()
    {
        if (!_settings.DailyRestart || !TryParseTime(_settings.DailyRestartTime, out var time)) return null;
        var today = DateTime.Today + time;
        return today > DateTime.Now ? today : today.AddDays(1);
    }

    /// <summary>Planned time changed (settings) or the server was just started: start over.</summary>
    private void ResetSchedule()
    {
        _restartDue = null;
        _warned.Clear();
        _postponed = 0;
    }

    /// <summary>Called every second.</summary>
    private void CheckSchedule()
    {
        bool slept = DateTime.UtcNow - _scheduleCheckedAt > TimeSpan.FromMinutes(1);
        _scheduleCheckedAt = DateTime.UtcNow;
        if (!_settings.DailyRestart)
        {
            _restartDue = null;
            return;
        }
        _restartDue ??= NextRestart();
        if (slept && !_restarting && _restartDue is { } missed && DateTime.Now - missed > TimeSpan.FromMinutes(MissedMinutes))
        {
            if (_server.Running) HostLine(Text.F("schedSkipped", missed.ToString("HH:mm")), LineKind.Warning);
            ResetSchedule();
            return;
        }
        if (_restartDue is not { } due || _restarting || _modsOff || BackupBusy || _state != State.Running || !_server.Running) return;
        var left = due - DateTime.Now;
        if (left <= TimeSpan.Zero && (!_warned.Contains(1) || left < TimeSpan.FromMinutes(-1)))
        {
            // something was in the way: the last warning is missing or long out of date, so warn the players now
            _warned.Remove(1);
            _restartDue = DateTime.Now.AddMinutes(1);
            return;
        }
        int warn = Math.Clamp(_settings.RestartWarnMinutes, 0, 60);
        foreach (int minutes in new[] { warn, 1 }.Distinct())
        {
            if (minutes <= 0 || left > TimeSpan.FromMinutes(minutes) || left <= TimeSpan.FromMinutes(minutes - 1) || !_warned.Add(minutes)) continue;
            _server.Send($"msg all Scheduled server restart in {minutes} minute{(minutes == 1 ? "" : "s")}. Please finish your raid and return to the menu.");
            HostLine(Text.F("schedWarned", minutes), LineKind.Host);
        }
        if (left <= TimeSpan.Zero) _ = RunScheduledRestart();
    }

    private async Task RunScheduledRestart()
    {
        _restarting = true;
        var asked = _server.StartedAt;
        try
        {
            // no answer is no "nobody plays": it waits as well, but not for ever
            if (_postponed < MaxPostpones && await InRaid() is var raid and not false)
            {
                if (!_server.Running || _server.StartedAt != asked) return; // ended or started anew while it was asked
                _postponed++;
                _restartDue = DateTime.Now.AddMinutes(PostponeMinutes);
                _warned.Clear();
                _warned.Add(Math.Clamp(_settings.RestartWarnMinutes, 0, 60));
                _warned.Remove(1); // the last warning always comes
                _server.Send(raid == true ? $"msg all Server restart waits for running raids ({PostponeMinutes} more minutes)."
                    : $"msg all Server restart postponed by {PostponeMinutes} minutes.");
                HostLine(Text.F(raid == true ? "schedPostponed" : "schedNoAnswer", PostponeMinutes, _postponed, MaxPostpones), LineKind.Warning);
                return;
            }
            HostLine(Text.T("schedRestart"), LineKind.Host);
            if (await StopServer())
            {
                StartServer();
                bool started = _server.Running;
                Notify(Text.T("schedRestartTitle"), Text.T(started ? "schedRestartDone" : "schedNotStarted"), problem: !started);
            }
            else
            {
                Notify(Text.T("schedRestartTitle"), Text.T("schedRestartFailed"), problem: true);
            }
            // next day
            _restartDue = null;
            _warned.Clear();
            _postponed = 0;
        }
        finally
        {
            _restarting = false;
        }
    }

    /// <summary>Is a player in a raid (only SPT 5.0 reports it)? Null when the server did not answer in time.</summary>
    private async Task<bool?> InRaid() =>
        // answers of a server mod from before 1.10.2 are not accepted at all: waiting for one would not help
        _server.OutdatedMod ? false :
        await Query("players --json", "players") is { ValueKind: JsonValueKind.Array } players
            ? players.EnumerateArray().Any(p => p.TryGetProperty("state", out var s) && s.GetString() == "raid") : null;

    private string ScheduleDetail() =>
        _settings.DailyRestart && (_restartDue ?? NextRestart()) is { } due ? "  ·  " + Text.F("schedNext", due.ToString(due.Date == DateTime.Today ? "HH:mm" : "dd.MM. HH:mm")) : "";
}
