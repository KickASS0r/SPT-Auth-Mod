using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

/// <summary>
/// When a player's game last sent a request with a valid sign-in. The server's own activity time also counts requests that only
/// carry the profile ID as a cookie, before anybody checked it; that would let others keep a profile "online".
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class PlayerActivity
{
    private sealed class Game
    {
        public DateTime Last;
        public DateTime? Left;
    }

    /// <summary>Lets requests finish that were already running when the game signed off.</summary>
    private static readonly TimeSpan LeaveGrace = TimeSpan.FromSeconds(5);
    // the launcher reports every 30 seconds and says when it closes; this is for a launcher that was killed
    private static readonly TimeSpan LauncherSilence = TimeSpan.FromSeconds(90);
    // longer than every time somebody asks for (ActiveBlockMinutes is at most 60)
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(61);

    // profile -> session (token hash) -> its game: one PC signing off must not hide a game that runs on another one
    private readonly Dictionary<string, Dictionary<string, Game>> _games = new(StringComparer.OrdinalIgnoreCase);
    // the same for launchers that are open, with the time of their last sign of life
    private readonly Dictionary<string, Dictionary<string, DateTime>> _launchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _forgotten = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    /// <param name="gameStart">a new game counts at once, even right after the last one signed off</param>
    public void Touch(SessionState session, bool gameStart = false)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (!_games.TryGetValue(session.ProfileId, out var games))
            {
                _games[session.ProfileId] = games = new(StringComparer.Ordinal);
            }
            if (!games.TryGetValue(session.TokenHash, out var game))
            {
                foreach (string old in games.Where(g => now - g.Value.Last > Keep).Select(g => g.Key).ToList())
                {
                    games.Remove(old);
                }
                games[session.TokenHash] = game = new Game();
            }
            else if (!gameStart && game.Left is { } left && now - left < LeaveGrace)
            {
                return;
            }
            game.Last = now;
            game.Left = null;
        }
    }

    /// <summary>The game of this session signed off properly. Any later request of a game counts again.</summary>
    public void Leave(SessionState session)
    {
        lock (_lock)
        {
            if (_games.TryGetValue(session.ProfileId, out var games) && games.TryGetValue(session.TokenHash, out var game))
            {
                game.Left ??= DateTime.UtcNow;
            }
        }
    }

    /// <summary>The launcher of this session is open.</summary>
    public void LauncherOpen(SessionState session)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (!_launchers.TryGetValue(session.ProfileId, out var open))
            {
                _launchers[session.ProfileId] = open = new(StringComparer.Ordinal);
            }
            foreach (string old in open.Where(l => now - l.Value > LauncherSilence).Select(l => l.Key).ToList())
            {
                open.Remove(old);
            }
            open[session.TokenHash] = now;
        }
    }

    /// <summary>The launcher of this session closes or leaves the server. It only does that when no game runs.</summary>
    public void LauncherClosed(SessionState session)
    {
        lock (_lock)
        {
            if (_launchers.TryGetValue(session.ProfileId, out var open))
            {
                open.Remove(session.TokenHash);
            }
        }
    }

    public bool HasLauncher(string profileId)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            return _launchers.TryGetValue(profileId, out var open) && open.Values.Any(last => now - last < LauncherSilence);
        }
    }

    /// <summary>The admin says this player is gone. The next signed-in request counts again.</summary>
    public void Forget(string profileId)
    {
        lock (_lock)
        {
            _games.Remove(profileId);
            _launchers.Remove(profileId);
            _forgotten[profileId] = DateTime.UtcNow;
        }
    }

    /// <summary>For the time while the sign-in is switched off: the server's own activity times cannot be taken back.</summary>
    public bool ForgottenWithin(string profileId, TimeSpan time)
    {
        lock (_lock)
        {
            return _forgotten.TryGetValue(profileId, out var when) && DateTime.UtcNow - when < time;
        }
    }

    public bool ActiveWithin(string profileId, TimeSpan time)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            return _games.TryGetValue(profileId, out var games)
                && games.Values.Any(g => now - g.Last < time && !(now - g.Left >= LeaveGrace));
        }
    }
}

/// <summary>
/// The one answer to "is this player online?", for the SIC page, rollbacks, uploads and the player list of
/// SptAuth.Server (found there by the type name, no reference between the mods).
/// The game sends a keepalive every 140 seconds, also during a raid. The server's raid flag alone is not enough: it stays
/// set until the server restarts when a game ends without finishing its raid.
/// A game that is closed normally signs off and counts as closed seconds later; the minutes are for crashes and lost
/// connections. An open launcher shows the player as online, but only a game locks the profile (<see cref="Active"/>).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class PlayerStateProvider(AuthSettings settings, Sessions sessions, PlayerActivity players, ProfileActivityService activity)
{
    private const int OnlineMinutes = 5;
    // longer than the online time: a raid must survive a short network failure
    private const int RaidMinutes = 10;
    // without a session the client is refused; this only lets a request finish that was already running
    private static readonly TimeSpan SignedOutGrace = TimeSpan.FromSeconds(15);

    /// <summary>"raid", "online" or "offline"</summary>
    public string ResolvePlayerState(string profileId)
    {
        return InRaid(profileId) ? "raid" : Active(profileId, OnlineMinutes) || LauncherOpen(profileId) ? "online" : "offline";
    }

    private bool LauncherOpen(string profileId) =>
        settings.Options.Enabled && sessions.HasAccess(profileId) && players.HasLauncher(profileId);

    /// <summary>A game uses the profile: it must not be replaced now.</summary>
    public bool Playing(string profileId) => InRaid(profileId) || Active(profileId, settings.Options.ProfileHistory.ActiveBlockMinutes);

    public bool InRaid(string profileId)
    {
#if SPT41
        return false;
#else
        return activity.IsInRaid(new MongoId(profileId)) && Active(profileId, RaidMinutes);
#endif
    }

    /// <summary>Last resort of the server owner: offline at once, without the waiting times. End the sessions first.</summary>
    public void ForceOffline(string profileId)
    {
#if !SPT41
        activity.SetInRaid(new MongoId(profileId), false);
#endif
        players.Forget(profileId);
    }

    public bool Active(string profileId, int minutes)
    {
        if (!settings.Options.Enabled)
        {
            return !players.ForgottenWithin(profileId, TimeSpan.FromMinutes(2)) && activity.ActiveWithinLastMinutes(new MongoId(profileId), minutes);
        }
        return players.ActiveWithin(profileId, sessions.HasAccess(profileId) ? TimeSpan.FromMinutes(minutes) : SignedOutGrace);
    }
}

/// <summary>Closes WebSockets whose session reached its maximum age and ends the access of profiles that were deleted, whatever deleted them.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class SocketAgeCheck(AuthSettings settings, Sessions sessions, SaveServer saves) : IOnUpdate
{
    public Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (secondsSinceLastRun < 60 || !settings.Options.Enabled)
        {
            return Task.FromResult(false);
        }
        sessions.CloseAgedSockets();
        foreach (var id in sessions.Active().Select(s => s.ProfileId).Concat(sessions.ServiceTokens().Select(t => t.ProfileId)).Distinct().ToList())
        {
            // a profile the server only failed to read still has its file
            if (!saves.ProfileExists(new MongoId(id)) && !File.Exists(Path.Combine("user", "profiles", id + ".json")))
            {
                sessions.RevokeAll(id);
                sessions.RevokeServicesOf(id);
            }
        }
        return Task.FromResult(true);
    }
}
