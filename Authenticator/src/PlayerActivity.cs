using System.Collections.Concurrent;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Authenticator;

/// <summary>
/// When a player last sent a request with a valid sign-in. The server's own activity time also counts requests that only
/// carry the profile ID as a cookie, before anybody checked it; that would let others keep a profile "online".
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class PlayerActivity
{
    private readonly ConcurrentDictionary<string, DateTime> _last = new(StringComparer.OrdinalIgnoreCase);

    public void Touch(string profileId) => _last[profileId] = DateTime.UtcNow;

    public bool ActiveWithin(string profileId, int minutes)
    {
        return _last.TryGetValue(profileId, out var time) && DateTime.UtcNow - time < TimeSpan.FromMinutes(minutes);
    }
}

/// <summary>Closes WebSockets whose session reached its maximum age.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class SocketAgeCheck(AuthSettings settings, Sessions sessions) : IOnUpdate
{
    public Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (secondsSinceLastRun < 60 || !settings.Options.Enabled)
        {
            return Task.FromResult(false);
        }
        sessions.CloseAgedSockets();
        return Task.FromResult(true);
    }
}
