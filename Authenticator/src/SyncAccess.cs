using Microsoft.AspNetCore.Http;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;

namespace Authenticator;

/// <summary>
/// Access check for the mod sync of SptAuth.Server (found there by the type name, no reference between the mods).
/// The sync routes are served before the gatekeeper, so the same rules apply here: a valid session or service token
/// from the same address, never a bare profile ID. Returns the profile ID, null when rejected, "*" when the protection
/// is switched off (then SptAuth.Server falls back to plain SPT behaviour).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SyncAccessProvider(AuthSettings settings, Sessions sessions, Throttle throttle, SecurityNotices notices, ISptLogger<SyncAccessProvider> logger)
{
    public string? ResolveSyncProfile(HttpContext context)
    {
        if (!settings.Options.Enabled) return "*";
        var ip = Http.ClientIp(context);
        if (ip is null) return null;
        string key = "token-ip:" + Http.RateKey(ip);
        context.Request.Cookies.TryGetValue("PHPSESSID", out var cookie);
        if (sessions.TryResolve(cookie, ip, out var session, allowService: true)) return session.ProfileId;
        if (throttle.IsLocked(key, out _)) return null;
        logger.Warning($"[Authenticator] Rejected mod sync request (no valid sign-in) from {ip}");
        if (throttle.Fail(key, settings.Options.MaxInvalidTokensPerIp))
            notices.Report("lockout", null, null, ip.ToString(), "invalid_tokens");
        return null;
    }
}
