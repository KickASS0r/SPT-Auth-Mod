using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Launcher;
using SPTarkov.Server.Core.Models.Spt.Launcher;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Web.Services;

namespace Authenticator;

/// <summary>
/// Own routes under /authenticator/v1 (plain JSON over the server's HTTPS) plus the launcher routes the mod replaces.
/// Passwords and tokens are never logged.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed partial class AuthApi(
    AuthSettings settings,
    AuthStore store,
    Sessions sessions,
    Throttle throttle,
    IPasswordHasher hasher,
    SaveServer saves,
    LauncherV2Controller launcher,
    ProfileController profiles,
    ProfileHistory history,
    ProfileUploads uploads,
    ModInstaller installer,
    PlayerActivity players,
    SecurityNotices notices,
    HttpResponseUtil responses,
    ISptLogger<AuthApi> logger
)
{
    public const string Prefix = "/authenticator/v1";
    private const int MaxBodyBytes = 8 * 1024;
    private const int MaxPasswordLength = 128;
    private const int MaxUsernameLength = 64;
    private const int MaxCodeLength = 64;

    // checking a password takes much memory and time on purpose; only a few at once, so sign-ins cannot stall the server
    private readonly SemaphoreSlim _hashing = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));

    // looking for the name and creating the profile belong together
    private readonly SemaphoreSlim _registering = new(1, 1);

    // Fika names its headless profiles like this, and SPT AUTH Host finds them by it
    private const string HeadlessPrefix = "headless_";

    private AuthOptions Options => settings.Options;

    public static bool Owns(HttpContext context)
    {
        return context.Request.Path.StartsWithSegments(Prefix);
    }

    public async Task HandleAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var ip = Http.ClientIp(context);
        if (ip is null)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "no_client_address");
            return;
        }

        string action = context.Request.Path.Value![Prefix.Length..].Trim('/').ToLowerInvariant();
        string method = context.Request.Method;
        context.Request.Cookies.TryGetValue("PHPSESSID", out var token);

        if (method == "GET" && action == "session")
        {
            await SessionAsync(context, token, ip);
            return;
        }
        if (method == "GET" && action == "profile")
        {
            await DownloadAsync(context, token, ip);
            return;
        }
        if (action == "upload")
        {
            await (method == "GET" ? UploadStateAsync(context, token, ip) : UploadAsync(context, token, ip, cancellationToken));
            return;
        }
        if (method != "POST")
        {
            await Http.ErrorAsync(context, StatusCodes.Status405MethodNotAllowed, "method_not_allowed");
            return;
        }
        if (action == "uploadmods")
        {
            await UploadModsAsync(context, token, ip, cancellationToken);
            return;
        }
        if (action == "logout")
        {
            if (sessions.TryResolve(token, ip, out var current))
            {
                sessions.Revoke(token!);
                players.LauncherClosed(current);
                store.Audit("logout", current.ProfileId, null, ip.ToString());
            }
            await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
            return;
        }

        var body = await Http.ReadJsonAsync(context, MaxBodyBytes, cancellationToken);
        if (body is not { } json)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }

        switch (action)
        {
            case "presence":
                await PresenceAsync(context, json, ip, token);
                break;
            case "login":
                await LoginAsync(context, json, ip);
                break;
            case "setup":
                await SetupAsync(context, json, ip);
                break;
            case "forgot":
                await ForgotPasswordAsync(context, json, ip);
                break;
            case "register":
                await RegisterAsync(context, json, ip);
                break;
            case "password":
                await ChangePasswordAsync(context, json, ip, token);
                break;
            case "remove":
                await RemoveAsync(context, json, ip, token);
                break;
            case "wipe":
                await WipeAsync(context, json, ip, token);
                break;
            default:
                await Http.ErrorAsync(context, StatusCodes.Status404NotFound, "unknown_action");
                break;
        }
    }

    // ---------- login and password setup ----------

    private async Task LoginAsync(HttpContext context, JsonElement json, IPAddress ip)
    {
        string? username = Http.Str(json, "username");
        string? password = Http.Str(json, "password");
        if (string.IsNullOrEmpty(username) || username.Length > MaxUsernameLength || string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        var account = FindAccount(username);
        string userKey = UserKey(username, account, ip);
        if (await HashSlotAsync(context, ip, userKey) is not { } slot)
        {
            return;
        }
        using var turn = slot;

        bool valid;
        bool needsRehash = false;
        if (account is { PasswordHash: { } hash, Disabled: false })
        {
            valid = hasher.Verify(password, hash, out needsRehash);
        }
        else
        {
            // same work for unknown users, users without password and disabled users: no timing difference
            hasher.Verify(password, hasher.DummyHash, out _);
            valid = false;
        }

        if (!valid || account is null)
        {
            RecordFailure(ip, username, account?.ProfileId, "login_failed", userKey);
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return;
        }

        string current = account.PasswordHash!;
        if (needsRehash && hasher.Hash(password) is var renewed && store.TryReplacePassword(account.ProfileId, current, renewed, newPassword: false))
        {
            current = renewed;
        }
        // blocked or given another password while this request was being checked: the old state must not sign in
        if (sessions.TryIssue(account.ProfileId, current, ip) is not { } token)
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return;
        }
        throttle.Reset(userKey);
        notices.SignedIn(account, ip);
        store.Audit("login", account.ProfileId, account.Username, ip.ToString());
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, SessionPayload(token, account));
    }

    private async Task SetupAsync(HttpContext context, JsonElement json, IPAddress ip)
    {
        string? username = Http.Str(json, "username");
        string? code = Http.Str(json, "setupCode");
        string? password = Http.Str(json, "newPassword");
        if (string.IsNullOrEmpty(username) || username.Length > MaxUsernameLength || string.IsNullOrEmpty(code) || password is null)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        // counted per address only: a code has 80 random bits, and wrong passwords sent by others must not keep a
        // player from using the code the operator gave them
        if (await HashSlotAsync(context, ip, null) is not { } slot)
        {
            return;
        }
        using var turn = slot;
        // check the new password first, so a weak password does not burn the one-time code
        if (PasswordProblem(username, password) is { } problem)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, problem);
            return;
        }

        var account = FindAccount(username);
        // codes exist for profiles without a password (issued at startup) and for "forgot password" requests
        bool valid = account is { Disabled: false } && store.TryConsumeSetupCode(account.ProfileId, SetupCodes.Hash(code));
        if (!valid || account is null)
        {
            RecordFailure(ip, username, account?.ProfileId, "setup_failed", null);
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return;
        }

        throttle.Reset(UserKey(username, account, ip));
        throttle.Reset(UserKey(username));
        bool reset = account.PasswordHash is not null;
        string hash = hasher.Hash(password);
        store.SetPassword(account.ProfileId, hash);
        if (reset)
        {
            // whoever knew the old password is signed out everywhere
            sessions.RevokeAll(account.ProfileId);
        }
        if (sessions.TryIssue(account.ProfileId, hash, ip) is not { } token)
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return;
        }
        if (reset)
        {
            notices.Report("password_reset", account.ProfileId, account.Username, ip.ToString());
        }
        else
        {
            store.Audit("password_setup", account.ProfileId, account.Username, ip.ToString());
        }
        logger.Info(reset ? $"[Authenticator] Password reset with setup code for {account.Username}" : $"[Authenticator] Password set up for {account.Username}");
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, SessionPayload(token, account));
    }

    /// <summary>
    /// "Forgot password": creates a one-time setup code that only the server operator sees (setup-codes.txt and the
    /// server log). The requester never gets the code and the answer is the same for every name, so it neither leaks
    /// codes nor tells which profiles exist. The old password keeps working until the code is used, so a request
    /// by someone else cannot lock the owner out.
    /// </summary>
    private async Task ForgotPasswordAsync(HttpContext context, JsonElement json, IPAddress ip)
    {
        if (!Options.AllowPasswordReset)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "reset_disabled");
            return;
        }
        string ipKey = "forgot-ip:" + Http.RateKey(ip);
        if (throttle.IsLocked(ipKey, out int retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return;
        }
        string? username = Http.Str(json, "username");
        if (username is null || !UsernamePattern().IsMatch(username))
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        throttle.Fail(ipKey, Options.MaxPasswordResetsPerIp);

        var account = FindAccount(username);
        if (account is { Disabled: false })
        {
            notices.Report("reset_requested", account.ProfileId, account.Username, ip.ToString());
            if (store.HasValidSetupCode(account.ProfileId))
            {
                // keep the code the operator may already have handed out
                logger.Warning($"[Authenticator] Password reset requested again for {account.Username} from {ip}; a valid setup code already exists in {settings.Paths.SetupCodes}");
            }
            else
            {
                var expires = DateTime.UtcNow.AddHours(Options.SetupCodeHours);
                string code = SetupCodes.Create();
                // the answer stays the same in both cases: it must not tell whether the account exists
                if (SetupCodes.TryAppend(settings.Paths.SetupCodes, [(account.Username, code)], expires, "password reset requested from " + ip) is { } problem)
                {
                    logger.Error($"[Authenticator] Password reset requested for {account.Username} from {ip}, but the file for the setup code cannot be written: {problem}. Create a code yourself: setupcode {account.Username}");
                }
                else
                {
                    store.ReplaceSetupCode(account.ProfileId, SetupCodes.Hash(code), expires);
                    logger.Warning($"[Authenticator] Password reset requested for {account.Username} from {ip}; setup code written to {settings.Paths.SetupCodes}");
                }
            }
        }
        else
        {
            store.Audit("reset_requested", null, username, ip.ToString(), "unknown");
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
    }

    private async Task RegisterAsync(HttpContext context, JsonElement json, IPAddress ip)
    {
        if (!Options.AllowRegistration)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "registration_closed");
            return;
        }
        string ipKey = "register-ip:" + Http.RateKey(ip);
        if (throttle.IsLocked(ipKey, out int retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return;
        }

        string? username = Http.Str(json, "username");
        string? password = Http.Str(json, "password");
        string? edition = Http.Str(json, "edition");
        if (username is null || !UsernamePattern().IsMatch(username) || string.IsNullOrWhiteSpace(edition) || password is null)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        if (username.StartsWith(HeadlessPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "username_reserved");
            return;
        }
        if (PasswordProblem(username, password) is { } problem)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, problem);
            return;
        }

        string? code = Http.Str(json, "invitation");
        bool needed = Options.RequireInvitation && !Http.IsOwnMachine(context, ip);
        if (needed && string.IsNullOrWhiteSpace(code))
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "invitation_required");
            return;
        }
        if (await HashSlotAsync(context, ip, null) is not { } slot)
        {
            return;
        }
        using var turn = slot;
        // again after waiting: many requests at once get no extra tries
        if (throttle.IsLocked(ipKey, out retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return;
        }
        // before the name is looked up: without an invitation nobody learns which names exist
        long? invitation = string.IsNullOrWhiteSpace(code) || code.Length > MaxCodeLength ? null : store.ReserveInvitation(Invitations.Hash(code));
        if (needed && invitation is null)
        {
            RecordFailure(ip, username, null, "invitation_failed", null);
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "invitation_invalid");
            return;
        }
        throttle.Fail(ipKey, Options.MaxRegistrationsPerIp);
        bool registered = false;
        try
        {
            registered = await RegisterNewAsync(username, edition);
        }
        finally
        {
            if (!registered && invitation is { } unused)
            {
                store.ReleaseInvitation(unused);
            }
        }
        if (!registered)
        {
            await Http.ErrorAsync(context, StatusCodes.Status409Conflict, "register_failed");
            return;
        }
        var created = FindProfile(username);
        if (created is null)
        {
            await Http.ErrorAsync(context, StatusCodes.Status500InternalServerError, "register_failed");
            return;
        }

        store.UpsertAccount(created.Value.ProfileId, username);
        if (invitation is { } used)
        {
            store.SetInvitationProfile(used, created.Value.ProfileId);
            store.Audit("invitation_used", created.Value.ProfileId, username, ip.ToString(), "#" + used);
        }
        string hash = hasher.Hash(password);
        store.SetPassword(created.Value.ProfileId, hash);
        if (sessions.TryIssue(created.Value.ProfileId, hash, ip) is not { } token || store.GetAccount(created.Value.ProfileId) is not { } account)
        {
            await Http.ErrorAsync(context, StatusCodes.Status500InternalServerError, "register_failed");
            return;
        }
        notices.Report("register", account.ProfileId, account.Username, ip.ToString(), invitation is { } number ? $"invitation #{number}" : null);
        logger.Info($"[Authenticator] New profile registered: {account.Username}");
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, SessionPayload(token, account));
    }

    // ---------- actions of a logged-in player ----------

    private async Task ChangePasswordAsync(HttpContext context, JsonElement json, IPAddress ip, string? token)
    {
        if (await RequireReauthAsync(context, json, ip, token, "currentPassword") is not { } account)
        {
            return;
        }
        string? password = Http.Str(json, "newPassword");
        if (password is null || PasswordProblem(account.Username, password) is { } problem)
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, password is null ? "invalid_request" : PasswordProblem(account.Username, password)!);
            return;
        }

        if (!store.TryReplacePassword(account.ProfileId, account.PasswordHash!, hasher.Hash(password), newPassword: true))
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return;
        }
        sessions.RevokeAll(account.ProfileId, exceptToken: token);
        store.Audit("password_changed", account.ProfileId, account.Username, ip.ToString());
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
    }

    private async Task RemoveAsync(HttpContext context, JsonElement json, IPAddress ip, string? token)
    {
        if (await RequireReauthAsync(context, json, ip, token, "password") is not { } account)
        {
            return;
        }
        if (!launcher.Remove(new LoginRequestData { Username = account.Username }))
        {
            await Http.ErrorAsync(context, StatusCodes.Status500InternalServerError, "remove_failed");
            return;
        }
        sessions.RevokeAll(account.ProfileId);
        sessions.RevokeServicesOf(account.ProfileId);
        store.DeleteAccount(account.ProfileId);
        store.Audit("profile_removed", account.ProfileId, account.Username, ip.ToString());
        logger.Info($"[Authenticator] Profile removed: {account.Username}");
        try
        {
            await uploads.CloseOrphansAsync();
        }
        catch (Exception ex)
        {
            // the profile is gone, that is what the player asked for; the regular check of the uploads tries again
            logger.Warning($"[Authenticator] Open upload of a removed profile not closed yet: {ex.Message}");
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
    }

    private async Task WipeAsync(HttpContext context, JsonElement json, IPAddress ip, string? token)
    {
        if (await RequireReauthAsync(context, json, ip, token, "password") is not { } account)
        {
            return;
        }
        string? edition = Http.Str(json, "edition");
        if (string.IsNullOrWhiteSpace(edition))
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        bool wiped = launcher.Wipe(new RegisterData { Username = account.Username, Edition = edition });
        store.Audit(wiped ? "profile_wiped" : "profile_wipe_failed", account.ProfileId, account.Username, ip.ToString(), edition);
        await Http.WriteJsonAsync(context, wiped ? StatusCodes.Status200OK : StatusCodes.Status409Conflict, new { ok = wiped });
    }

    /// <summary>The launcher says that it is open (repeatedly) or that it closes: {"open": true|false}.</summary>
    private async Task PresenceAsync(HttpContext context, JsonElement json, IPAddress ip, string? token)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("open", out var open)
            || open.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        if (!sessions.TryResolve(token, ip, out var session))
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "not_logged_in");
            return;
        }
        if (open.GetBoolean())
        {
            players.LauncherOpen(session);
        }
        else
        {
            players.LauncherClosed(session);
            players.Leave(session);
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
    }

    private async Task SessionAsync(HttpContext context, string? token, IPAddress ip)
    {
        if (!sessions.TryResolve(token, ip, out var session) || store.GetAccount(session.ProfileId) is not { } account)
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "not_logged_in");
            return;
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new
        {
            ok = true,
            username = account.Username,
            profileId = account.ProfileId,
            idleMinutes = Options.SessionIdleMinutes,
            expiresUtc = session.CreatedUtc.AddHours(Options.SessionMaxHours),
        });
    }

    // ---------- take the profile along and bring it back ----------

    private const int MaxTransfers = 10;

    /// <summary>The signed-in account of a player; answers the request itself when there is none.</summary>
    private async Task<Account?> PlayerAsync(HttpContext context, string? token, IPAddress ip)
    {
        if (sessions.TryResolve(token, ip, out var session) && store.GetAccount(session.ProfileId) is { Disabled: false } account)
        {
            return account;
        }
        await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "not_logged_in");
        return null;
    }

    /// <summary>A few transfers in the usual time window are enough for a player and keep the server responsive.</summary>
    private async Task<bool> MayTransferAsync(HttpContext context, string kind, string profileId)
    {
        string key = kind + ":" + profileId;
        if (throttle.IsLocked(key, out int retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return false;
        }
        throttle.Fail(key, MaxTransfers);
        return true;
    }

    /// <summary>The caller's own profile file, to play on with it on an own server.</summary>
    private async Task DownloadAsync(HttpContext context, string? token, IPAddress ip)
    {
        if (await PlayerAsync(context, token, ip) is not { } account)
        {
            return;
        }
        if (!uploads.Options.Enabled)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, "transfer_disabled");
            return;
        }
        if (!await MayTransferAsync(context, "download", account.ProfileId))
        {
            return;
        }
        if (await history.ExportAsync(account.ProfileId) is not { } json)
        {
            await Http.ErrorAsync(context, StatusCodes.Status404NotFound, "not_found");
            return;
        }
        store.Audit("profile_downloaded", account.ProfileId, account.Username, ip.ToString());
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentLength = json.Length;
        await context.Response.Body.WriteAsync(json);
    }

    private async Task UploadStateAsync(HttpContext context, string? token, IPAddress ip)
    {
        if (await PlayerAsync(context, token, ip) is { } account)
        {
            await Http.WriteJsonAsync(context, StatusCodes.Status200OK, UploadPayload(uploads.Latest(account.ProfileId)));
        }
    }

    private async Task UploadAsync(HttpContext context, string? token, IPAddress ip, CancellationToken cancellationToken)
    {
        if (context.Request.Method != "POST")
        {
            await Http.ErrorAsync(context, StatusCodes.Status405MethodNotAllowed, "method_not_allowed");
            return;
        }
        // who sends it and whether it is wanted comes first, then the large body
        if (await PlayerAsync(context, token, ip) is not { } account)
        {
            return;
        }
        if (!uploads.Available)
        {
            await Http.ErrorAsync(context, StatusCodes.Status403Forbidden, uploads.Options.Enabled ? "upload_disabled" : "transfer_disabled");
            return;
        }
        if (!await MayTransferAsync(context, "upload", account.ProfileId))
        {
            return;
        }
        if (await Http.ReadBytesAsync(context, uploads.MaxBytes, cancellationToken) is not { } json)
        {
            await Http.ErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "file_too_large");
            return;
        }
        var (upload, error) = await uploads.SubmitAsync(account.ProfileId, account.Username, json, ip.ToString());
        if (upload is null)
        {
            await Http.ErrorAsync(context, error == "upload_disabled" ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest, error ?? "failed");
            return;
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, UploadPayload(upload));
    }

    /// <summary>After an upload the launcher names the server mods of the player, so that the owner sees which are missing here.</summary>
    private async Task UploadModsAsync(HttpContext context, string? token, IPAddress ip, CancellationToken cancellationToken)
    {
        if (await PlayerAsync(context, token, ip) is not { } account || !await MayTransferAsync(context, "uploadmods", account.ProfileId))
        {
            return;
        }
        if (await Http.ReadJsonAsync(context, ModInstaller.MaxListBytes, cancellationToken) is not { } json || !installer.Take(account.ProfileId, json))
        {
            await Http.ErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_request");
            return;
        }
        await Http.WriteJsonAsync(context, StatusCodes.Status200OK, new { ok = true });
    }

    /// <summary>What the launcher shows; who decided stays on the server.</summary>
    private object UploadPayload(ProfileUpload? last) => new
    {
        ok = true,
        transferEnabled = uploads.Options.Enabled,
        uploadEnabled = uploads.Available,
        approval = uploads.Options.RequireApproval,
        maxBytes = uploads.MaxBytes,
        uploadState = last?.State,
        uploadTimeUtc = last?.TimeUtc,
        uploadNote = last?.Note is { } note && !note.StartsWith('#') ? note : null,
    };

    /// <summary>Destructive actions need a valid session AND the current password again.</summary>
    private async Task<Account?> RequireReauthAsync(HttpContext context, JsonElement json, IPAddress ip, string? token, string passwordField)
    {
        if (!sessions.TryResolve(token, ip, out var session) || store.GetAccount(session.ProfileId) is not { PasswordHash: { } hash, Disabled: false } account)
        {
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "not_logged_in");
            return null;
        }
        string userKey = UserKey(account.Username, account, ip);
        if (await HashSlotAsync(context, ip, userKey) is not { } slot)
        {
            return null;
        }
        using var turn = slot;
        string? password = Http.Str(json, passwordField);
        if (string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength || !hasher.Verify(password, hash, out _))
        {
            RecordFailure(ip, account.Username, account.ProfileId, "reauth_failed", userKey);
            await Http.ErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_credentials");
            return null;
        }
        return account;
    }

    // ---------- launcher routes replaced by the mod ----------

    /// <summary>/launcher/v2/profiles: only the caller's own profile, nothing without a session.</summary>
    public Task ProfilesAsync(HttpContext context, SessionState? session)
    {
        List<MiniProfile> list = session is null ? [] : [profiles.GetMiniProfile(new MongoId(session.ProfileId))];
#if SPT41
        // SPT 4.1 has no HideProfiles flag; an empty list is all an anonymous caller gets
        return Http.WriteZlibJsonAsync(context, responses.NoBody(new LauncherV2ProfilesResponse { Response = list }));
#else
        return Http.WriteZlibJsonAsync(context, responses.NoBody(new LauncherV2ProfilesResponse { Response = list, HideProfiles = session is null }));
#endif
    }

    /// <summary>/launcher/v2/profile: the caller's own profile, whatever username the body names.</summary>
    public Task ProfileAsync(HttpContext context, SessionState session)
    {
        return Http.WriteZlibJsonAsync(context, responses.NoBody(new LauncherV2ProfileResponse { Response = profiles.GetMiniProfile(new MongoId(session.ProfileId)) }));
    }

    // ---------- helpers ----------

    private object SessionPayload(string token, Account account)
    {
        return new
        {
            ok = true,
            token,
            username = account.Username,
            profileId = account.ProfileId,
            idleMinutes = Options.SessionIdleMinutes,
            maxHours = Options.SessionMaxHours,
        };
    }

    private (string ProfileId, string Username)? FindProfile(string username)
    {
        foreach (var (id, profile) in saves.GetProfiles())
        {
            if (profile.ProfileInfo?.Username == username)
            {
                return (id.ToString(), username);
            }
        }
        return null;
    }

    /// <summary>The server itself only refuses exactly the same name; uploads and console commands ignore the case.</summary>
    private async Task<bool> RegisterNewAsync(string username, string edition)
    {
        await _registering.WaitAsync();
        try
        {
            return !saves.GetProfiles().Values.Any(p => string.Equals(p.ProfileInfo?.Username, username, StringComparison.OrdinalIgnoreCase))
                && await launcher.Register(new RegisterData { Username = username, Edition = edition });
        }
        finally
        {
            _registering.Release();
        }
    }

    private Account? FindAccount(string username)
    {
        return FindProfile(username) is { } profile ? store.GetAccount(profile.ProfileId) : null;
    }

    private string? PasswordProblem(string username, string password)
    {
        if (password.Length < Options.MinPasswordLength)
        {
            return "password_too_short";
        }
        if (password.Length > MaxPasswordLength)
        {
            return "password_too_long";
        }
        if (string.Equals(password, username, StringComparison.OrdinalIgnoreCase))
        {
            return "password_equals_username";
        }
        return null;
    }

    private static string IpKey(IPAddress ip) => "login-ip:" + Http.RateKey(ip);
    private static string UserKey(string username) => "login-user:" + username.ToLowerInvariant();

    /// <summary>
    /// Failures are counted per user name. An address the player has signed in from before counts on its own, so
    /// strangers who send wrong passwords for that name do not lock the player out at home.
    /// </summary>
    private string UserKey(string username, Account? account, IPAddress ip)
    {
        string address = Http.RateKey(ip);
        bool known = account is not null && store.SignInAddresses(account.ProfileId)
            .Any(a => IPAddress.TryParse(a, out var earlier) && Http.RateKey(earlier) == address);
        return known ? UserKey(username) + "|" + address : UserKey(username);
    }

    private bool IsLocked(IPAddress ip, string? userKey, out int retryAfterSeconds)
    {
        return throttle.IsLocked(IpKey(ip), out retryAfterSeconds)
            || (userKey is not null && throttle.IsLocked(userKey, out retryAfterSeconds));
    }

    /// <summary>
    /// Waits for a turn to work on a password. The lock is checked before and again after waiting, so many requests at
    /// once get no extra tries. Null = already answered.
    /// </summary>
    private async Task<IDisposable?> HashSlotAsync(HttpContext context, IPAddress ip, string? userKey)
    {
        if (IsLocked(ip, userKey, out int retry))
        {
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return null;
        }
        if (!await _hashing.WaitAsync(TimeSpan.FromSeconds(15), context.RequestAborted))
        {
            await Http.ErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "busy", 5);
            return null;
        }
        if (IsLocked(ip, userKey, out retry))
        {
            _hashing.Release();
            await Http.ErrorAsync(context, StatusCodes.Status429TooManyRequests, "too_many_attempts", retry);
            return null;
        }
        return new Slot(_hashing);
    }

    private sealed class Slot(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }

    private void RecordFailure(IPAddress ip, string username, string? profileId, string eventName, string? userKey)
    {
        store.Audit(eventName, profileId, Http.ForLog(username, MaxUsernameLength), ip.ToString());
        bool ipLocked = throttle.Fail(IpKey(ip), Options.MaxFailedLoginsPerIp);
        bool userLocked = userKey is not null && throttle.Fail(userKey, Options.MaxFailedLoginsPerUser);
        if (ipLocked || userLocked)
        {
            notices.Report("lockout", profileId, Http.ForLog(username, MaxUsernameLength), ip.ToString(), ipLocked ? "ip" : "user");
            logger.Warning($"[Authenticator] Too many failed attempts ({(ipLocked ? "IP " + ip : "user " + Http.ForLog(username, MaxUsernameLength))}), locked for {Options.LockoutMinutes} min");
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{2,24}\z")]
    private static partial Regex UsernamePattern();
}
