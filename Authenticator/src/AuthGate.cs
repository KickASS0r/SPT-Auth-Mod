using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Servers.Http;
using SPTarkov.Server.Core.Servers.Ws;
using SPTarkov.Server.Core.Services.Profile;

namespace Authenticator;

/// <summary>
/// Gatekeeper in front of the SPT server. Registered with typePriority 0, so HttpServer asks it before
/// SptHttpListener (int.MaxValue). It takes every request SptHttpListener would take and forwards it with the
/// real profile ID only when PHPSESSID is a valid session token from the same IP. A bare profile ID never passes.
/// With Enabled = false it takes nothing and the server behaves as without the mod.
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: 0)]
public sealed class AuthGate(
    SptHttpListener spt,
    AuthSettings settings,
    Sessions sessions,
    Throttle throttle,
    AuthApi api,
    AuthStore store,
    ProfileActivityService activity,
    ISptLogger<AuthGate> logger
) : IHttpListener
{
    // routes without any profile reference that the launcher calls before login
    private static readonly HashSet<string> Anonymous = new(StringComparer.OrdinalIgnoreCase)
    {
        "/launcher/v2/ping",
        "/launcher/v2/types",
        "/launcher/v2/version",
        "/launcher/v2/eft-version",
        // SPT 4.1: the BepInEx preloader (spt-prepatch) fetches mod enum entries before the game has a session;
        // the answer holds no profile data. The route does not exist in 5.0.
        "/singleplayer/customEnumEntries",
    };

    // routes a Fika headless manager calls without any cookie before it starts the game (server check, bundle
    // download). None of them names a profile; they pass anonymously only from an address listed on a service token.
    private static readonly HashSet<string> ServiceHostAnonymous = new(StringComparer.OrdinalIgnoreCase)
    {
        "/fika/presence/get",
        "/singleplayer/bundles",
    };
    private const string BundleFilePrefix = "/files/bundle/";

    // original launcher routes that only check a username: replaced by /authenticator/v1
    private static readonly HashSet<string> Replaced = new(StringComparer.OrdinalIgnoreCase)
    {
        "/launcher/v2/login",
        "/launcher/v2/register",
        "/launcher/v2/remove",
        "/launcher/v2/wipe",
    };

    // routes whose answer carries a websocket URL built from the session id: the client must get its token there,
    // never the profile ID (both take EmptyRequestData, so the request body does not matter)
    private static readonly HashSet<string> SocketUrlRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
#if !SPT41
        // 5.0 only: Backend.Lobby = wss://.../ws/session/<session id>; in 4.1 Lobby is the plain backend URL
        "/client/game/config",
#endif
        "/client/notifier/channel/create",
    };

    public bool CanHandle(HttpContext context)
    {
        return settings.Options.Enabled && (AuthApi.Owns(context) || spt.CanHandle(context));
    }

    public async Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default)
    {
        if (AuthApi.Owns(context))
        {
            await api.HandleAsync(context, cancellationToken);
            return;
        }

        var ip = Http.ClientIp(context);
        if (ip is null)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "no_client_address");
            return;
        }
        string path = context.Request.Path.Value ?? string.Empty;
        context.Request.Cookies.TryGetValue("PHPSESSID", out var cookie);
        bool loggedIn = sessions.TryResolve(cookie, ip, out var session, allowService: true);

        if (Replaced.Contains(path))
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "use_authenticator_login");
            return;
        }
        if (path.Equals("/launcher/v2/profiles", StringComparison.OrdinalIgnoreCase))
        {
            await api.ProfilesAsync(context, loggedIn ? session : null);
            return;
        }
        if (loggedIn && path.Equals("/launcher/v2/profile", StringComparison.OrdinalIgnoreCase))
        {
            await api.ProfileAsync(context, session);
            return;
        }

        if (loggedIn)
        {
            await ForwardAsync(context, session, cookie!, cancellationToken);
            return;
        }
        if (Anonymous.Contains(path))
        {
            await spt.HandleAsync(MongoId.Empty(), context, cancellationToken);
            return;
        }
        if ((ServiceHostAnonymous.Contains(path) || path.StartsWith(BundleFilePrefix, StringComparison.OrdinalIgnoreCase))
            && sessions.IsServiceHost(ip))
        {
            await spt.HandleAsync(MongoId.Empty(), context, cancellationToken);
            return;
        }

        if (IsTrustedTool(context, path, ip))
        {
            await spt.HandleAsync(MongoId.Empty(), context, cancellationToken);
            return;
        }

        // The lockout only covers requests that are refused anyway. A valid token (96 random bits, bound to its address)
        // and the public routes above keep working, so a misconfigured tool cannot lock out players on the same address.
        string tokenKey = "token-ip:" + ip;
        if (throttle.IsLocked(tokenKey, out int retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return;
        }

        // path and address only, never the cookie value
        logger.Warning($"[Authenticator] Rejected (no valid sign-in): {path} from {ip}");
        if (throttle.Fail(tokenKey, settings.Options.MaxInvalidTokensPerIp))
        {
            store.Audit("lockout", null, null, ip.ToString(), "invalid_tokens");
            logger.Warning($"[Authenticator] Too many requests without a valid sign-in from {ip}, locked for {settings.Options.LockoutMinutes} min");
        }
        await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "not_logged_in");
    }

    private bool IsTrustedTool(HttpContext context, string path, IPAddress ip)
    {
        var headers = context.Request.Headers;
        return settings.Options.AnonymousRoutes.Contains(path.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)
            && settings.Options.AnonymousRouteAddresses.Contains(ip.ToString(), StringComparer.OrdinalIgnoreCase)
            && !headers.ContainsKey("X-Forwarded-For") && !headers.ContainsKey("X-Real-IP") && !headers.ContainsKey("Forwarded")
            && !headers.ContainsKey("X-Original-For"); // left by the server after it applied X-Forwarded-For
    }

    private async Task ForwardAsync(HttpContext context, SessionState session, string token, CancellationToken cancellationToken)
    {
        var profileId = new MongoId(session.ProfileId);
        activity.SetActivityTimestamp(profileId);

        // SptHttpListener answers with Set-Cookie: PHPSESSID=<session id>; the client must keep its token
        string fromServer = "PHPSESSID=" + session.ProfileId;
        string toClient = "PHPSESSID=" + token;
        context.Response.OnStarting(() =>
        {
            var values = context.Response.Headers.SetCookie;
            if (values.Count > 0)
            {
                context.Response.Headers.SetCookie = new StringValues(
                    values.Select(v => v?.Replace(fromServer, toClient, StringComparison.OrdinalIgnoreCase)).ToArray()
                );
            }
            return Task.CompletedTask;
        });

        string path = context.Request.Path.Value ?? string.Empty;
        if (!SocketUrlRoutes.Contains(path))
        {
            await spt.HandleAsync(profileId, context, cancellationToken);
            return;
        }

        // "responsecompressed: 0" makes SptHttpListener log the whole answer, which here would contain the token
        context.Request.Headers.Remove("responsecompressed");
        var output = await spt.GetResponseObjectAsync(profileId, context, "{}", cancellationToken);
        if (output is null)
        {
            return;
        }
        if (output is string text)
        {
            string rewritten = text
#if !SPT41
                .Replace(SessionRequestWebSocketHandler.HookUrl + session.ProfileId, SessionRequestWebSocketHandler.HookUrl + token, StringComparison.OrdinalIgnoreCase)
#endif
                .Replace(NotifierHook + session.ProfileId, NotifierHook + token, StringComparison.OrdinalIgnoreCase);
            if (rewritten == text)
            {
                logger.Warning($"[Authenticator] {path}: no WebSocket URL found to rewrite");
            }
            await spt.SendResponseAsync(profileId, context.Request, context.Response, "{}", rewritten, cancellationToken);
            return;
        }
        logger.Warning($"[Authenticator] {path}: unexpected response format, WebSocket URL not rewritten");
        await spt.SendResponseAsync(profileId, context.Request, context.Response, "{}", output, cancellationToken);
    }

    private const string NotifierHook = "/notifierServer/getwebsocket/";
}

/// <summary>
/// SPT WebSockets are handled before any IHttpListener, so they get their own check at the very front of the
/// pipeline. AuthGate hands the client socket URLs that end in its session token; here the token is checked
/// (same rules as PHPSESSID) and translated to the profile ID the server expects. A bare profile ID is refused.
/// Sockets whose path does not end in the session id (Fika-style, "Authorization: Basic base64(id:...)") are
/// accepted when that header carries a valid token; the header is rewritten to the profile ID.
/// Other WebSockets (e.g. the web console) are left alone.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class WebSocketGuard(AuthSettings settings, Sessions sessions) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                // This middleware runs before UseWebSockets, where context.WebSockets.IsWebSocketRequest is always
                // false. So every request to a server socket path is checked, upgrade or not.
                if (settings.Options.Enabled
                    && context.RequestServices.GetService<WebSocketServer>() is { } server && server.CanHandle(context))
                {
                    var ip = Http.ClientIp(context);
                    string path = (context.Request.Path.Value ?? string.Empty).TrimEnd('/');
                    string last = path[(path.LastIndexOf('/') + 1)..];

                    if (IsAnonymousSocket(path))
                    {
                        // listed in AnonymousWebSockets (e.g. SAIN preset sync): passed on unchanged, no profile attached
                    }
                    else if (sessions.TryResolve(last, ip, out var session, allowService: true))
                    {
                        context.Request.Path = new PathString(path[..^last.Length] + session.ProfileId);
                    }
                    else if (BasicAuth.TryRead(context.Request.Headers.Authorization, out var user, out var rest)
                        && sessions.TryResolve(user, ip, out var headerSession, allowService: true))
                    {
                        context.Request.Headers.Authorization = BasicAuth.Write(headerSession.ProfileId, rest);
                    }
                    else
                    {
                        context.RequestServices.GetService<ISptLogger<WebSocketGuard>>()?
                            .Warning($"[Authenticator] WebSocket rejected (no valid sign-in): {path[..^last.Length]}… from {ip}");
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                }
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private bool IsAnonymousSocket(string trimmedPath)
    {
        return trimmedPath.Length > 1
            && settings.Options.AnonymousWebSockets.Any(p => string.Equals(p.TrimEnd('/'), trimmedPath, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>"Authorization: Basic base64(user:rest)", as some WebSocket clients send the session id.</summary>
public static class BasicAuth
{
    public static bool TryRead(StringValues header, out string user, out string rest)
    {
        user = rest = string.Empty;
        string? value = header.Count == 1 ? header[0] : null;
        if (value is null || !value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) || value.Length > 512)
        {
            return false;
        }
        try
        {
            string decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value[6..].Trim()));
            int colon = decoded.IndexOf(':');
            user = colon < 0 ? decoded : decoded[..colon];
            rest = colon < 0 ? string.Empty : decoded[colon..];
            return user.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string Write(string user, string rest)
    {
        return "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user + rest));
    }
}
