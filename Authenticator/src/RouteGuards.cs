using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Utils;

namespace Authenticator;

/// <summary>Thrown by the route guards: the server's router stops, no other router sees the request.</summary>
public sealed class RouteRefusedException(string route) : Exception($"Refused by the Authenticator: {route}");

/// <summary>
/// Second line of defence behind <see cref="AuthGate"/>, inside the server's own router. SPT 5.0 also runs routes that
/// arrive over the lobby WebSocket, and those never pass an HTTP listener. The launcher routes only know a user name,
/// so with the protection on nobody may reach them there. The low typePriority puts this router before the server's
/// own ones; HttpRouter asks all of them in turn and an exception ends that. The account API calls the launcher
/// controller directly and is not affected.
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: 0)]
public sealed class LauncherGuardRouter(JsonUtil json, AuthSettings settings) : StaticRouter(json, Guarded.Select(url => new RouteAction(url,
    (route, _, _, output, _) => settings.Options.Enabled
        ? throw new RouteRefusedException(route)
        : new ValueTask<object>(output ?? string.Empty))).ToList())
{
    private static readonly string[] Guarded =
    [
        "/launcher/v2/login",
        "/launcher/v2/register",
        "/launcher/v2/remove",
        "/launcher/v2/wipe",
        "/launcher/v2/profile",
        "/launcher/v2/profiles",
        "/launcher/profiles",
    ];
}

/// <summary>
/// The notifier routes take the profile from the path instead of the session. Only the caller's own id passes.
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: 0)]
public sealed class NotifierGuardRouter(JsonUtil json, AuthSettings settings) : DynamicRouter(json, Guarded.Select(part => new RouteAction(part,
    (route, _, session, output, _) => settings.Options.Enabled && !NotifierPath.BelongsTo(route, session)
        ? throw new RouteRefusedException("notifier path of another profile")
        : new ValueTask<object>(output ?? string.Empty))).ToList())
{
    private static readonly string[] Guarded = ["/?last_id", "/notifierServer", "/push/notifier/get/"];
}

public static class NotifierPath
{
    public static bool Is(string path)
    {
        return path.Contains("/notifierServer", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/push/notifier", StringComparison.OrdinalIgnoreCase);
    }

    public static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];

    public static bool BelongsTo(string path, MongoId session)
    {
        return !session.IsEmpty && LastSegment(path.Split('?')[0]).Equals(session.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
