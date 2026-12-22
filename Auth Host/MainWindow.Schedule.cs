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
    private DateTime? _restartDue;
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

    /// <summary>Planned time changed (settings): start over.</summary>
    private void ResetSchedule()
    {
        _restartDue = null;
        _warned.Clear();
        _postponed = 0;
    }

    /// <summary>Called every second.</summary>
    private void CheckSchedule()
    {
        if (!_settings.DailyRestart)
        {
            _restartDue = null;
            return;
        }
        _restartDue ??= NextRestart();
        if (_restartDue is not { } due || _restarting || _modsOff || BackupBusy || _state != State.Running || !_server.Running) return;
        var left = due - DateTime.Now;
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
        try
        {
            if (_postponed < MaxPostpones && await Query("players --json", "players") is { ValueKind: JsonValueKind.Array } players
                && players.EnumerateArray().Any(p => p.TryGetProperty("state", out var s) && s.GetString() == "raid"))
            {
                _postponed++;
                _restartDue = DateTime.Now.AddMinutes(PostponeMinutes);
                _warned.Clear();
                _warned.Add(Math.Clamp(_settings.RestartWarnMinutes, 0, 60));
                _server.Send($"msg all Server restart waits for running raids ({PostponeMinutes} more minutes).");
                HostLine(Text.F("schedPostponed", PostponeMinutes, _postponed, MaxPostpones), LineKind.Warning);
                return;
            }
            HostLine(Text.T("schedRestart"), LineKind.Host);
            if (await StopServer())
            {
                StartServer();
                Notify(Text.T("schedRestartTitle"), Text.T("schedRestartDone"), problem: false);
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

    private string ScheduleDetail() =>
        _settings.DailyRestart && (_restartDue ?? NextRestart()) is { } due ? "  ·  " + Text.F("schedNext", due.ToString(due.Date == DateTime.Today ? "HH:mm" : "dd.MM. HH:mm")) : "";
}
