using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;

namespace Authenticator;

/// <summary>Settings in user/mods/Authenticator/config.json. Every value has a safe default.</summary>
public sealed class AuthOptions
{
    /// <summary>false = the mod does nothing at all, the server behaves as without it</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>New players may create a profile with a password themselves</summary>
    public bool AllowRegistration { get; set; } = true;

    /// <summary>
    /// Registration needs a one-time invitation from the server owner; a launcher on the server machine itself does not.
    /// On for new installations. A config.json from before 1.11.0 has no such entry and keeps the open registration.
    /// </summary>
    public bool RequireInvitation { get; set; } = true;

    /// <summary>Invitations stay valid this long unless the owner picks another time</summary>
    public int InvitationHours { get; set; } = 72;

    public const int MaxInvitationHours = 720;

    /// <summary>
    /// A starting password of the web console (SIC), the one every server ships with, is accepted on this machine only (in memory, http.json is not touched). Works also with Enabled = false.
    /// </summary>
    public bool ProtectSicDefaultUser { get; set; } = true;

    /// <summary>Messages in SPT AUTH Host about lockouts, new accounts, password resets and new addresses.</summary>
    public SecurityNoticeOptions SecurityNotices { get; set; } = new();

    /// <summary>"Forgot password" in the launcher creates a setup code for the server operator</summary>
    public bool AllowPasswordReset { get; set; } = true;

    /// <summary>A session token only works from the IP it was issued to</summary>
    public bool BindSessionToIp { get; set; } = true;

    /// <summary>Session ends after this long without any request</summary>
    public int SessionIdleMinutes { get; set; } = 240;

    /// <summary>Session ends this long after login, regardless of activity</summary>
    public int SessionMaxHours { get; set; } = 24;

    /// <summary>Setup codes (first password or password reset) stay valid this long</summary>
    public int SetupCodeHours { get; set; } = 72;

    public int MinPasswordLength { get; set; } = 8;

    /// <summary>
    /// Server WebSocket paths that other mods open without any sign-in and that may stay anonymous (exact path,
    /// trailing slash ignored). Default: SAIN preset sync, which only pushes "preset changed" notices.
    /// An empty list rejects every server WebSocket without a valid token.
    /// </summary>
    public List<string> AnonymousWebSockets { get; set; } = ["/sain/websocket/"];

    /// <summary>
    /// HTTP routes that a tool on a trusted address (AnonymousRouteAddresses) may call without a sign-in (exact path,
    /// trailing slash ignored). They are passed on without any profile, whatever cookie the tool sends. Default: the
    /// read-only Fika status routes that status tools such as Fika Hub poll. An empty list switches this off.
    /// </summary>
    public List<string> AnonymousRoutes { get; set; } = ["/fika/presence/get", "/fika/location/raids", "/fika/client/check/version"];

    /// <summary>
    /// Fixed addresses that may use AnonymousRoutes, default this machine only. Requests that carry a proxy header
    /// (X-Forwarded-For, X-Real-IP, Forwarded) never count: behind a local reverse proxy everybody looks local.
    /// </summary>
    public List<string> AnonymousRouteAddresses { get; set; } = ["127.0.0.1", "::1"];

    /// <summary>
    /// Refuses every request whose path or query names a secret server file (this mod's data folder, user\credentials,
    /// user\certs, Fika's fika.jsonc and headless configs), whatever mod would answer it. File sync mods such as
    /// NarcoNet hand out SPT_Runtime/user/mods to clients; this keeps the account database, setup codes and keys
    /// on the server. Works also with Enabled = false.
    /// </summary>
    public bool BlockSecretFileDownloads { get; set; } = true;

    /// <summary>Versioned profile copies for rollback in the SIC (own database data/profile-history.db).</summary>
    public HistoryOptions ProfileHistory { get; set; } = new();

    /// <summary>Players bring back a profile they played on their own server.</summary>
    public ProfileUploadOptions ProfileUpload { get; set; } = new();

    /// <summary>The SIC may install missing mods from the Forge and have the server restarted. false = links only.</summary>
    public bool AllowModInstall { get; set; } = true;

    public int MaxFailedLoginsPerIp { get; set; } = 10;
    public int MaxFailedLoginsPerUser { get; set; } = 5;
    public int MaxInvalidTokensPerIp { get; set; } = 30;
    public int MaxRegistrationsPerIp { get; set; } = 3;
    public int MaxPasswordResetsPerIp { get; set; } = 3;
    public int FailureWindowMinutes { get; set; } = 15;
    public int LockoutMinutes { get; set; } = 15;

    public void Clamp()
    {
        SessionIdleMinutes = Math.Clamp(SessionIdleMinutes, 5, 7 * 24 * 60);
        SessionMaxHours = Math.Clamp(SessionMaxHours, 1, 30 * 24);
        SetupCodeHours = Math.Clamp(SetupCodeHours, 1, 30 * 24);
        InvitationHours = Math.Clamp(InvitationHours, 1, MaxInvitationHours);
        SecurityNotices ??= new SecurityNoticeOptions();
        MinPasswordLength = Math.Clamp(MinPasswordLength, 8, 128);
        MaxFailedLoginsPerIp = Math.Clamp(MaxFailedLoginsPerIp, 1, 1000);
        MaxFailedLoginsPerUser = Math.Clamp(MaxFailedLoginsPerUser, 1, 1000);
        MaxInvalidTokensPerIp = Math.Clamp(MaxInvalidTokensPerIp, 1, 10000);
        MaxRegistrationsPerIp = Math.Clamp(MaxRegistrationsPerIp, 1, 1000);
        MaxPasswordResetsPerIp = Math.Clamp(MaxPasswordResetsPerIp, 1, 1000);
        FailureWindowMinutes = Math.Clamp(FailureWindowMinutes, 1, 24 * 60);
        LockoutMinutes = Math.Clamp(LockoutMinutes, 1, 24 * 60);
        ProfileHistory ??= new HistoryOptions();
        ProfileHistory.Clamp();
        ProfileUpload ??= new ProfileUploadOptions();
        ProfileUpload.Clamp();
        AnonymousWebSockets = CleanPaths(AnonymousWebSockets);
        AnonymousRoutes = CleanPaths(AnonymousRoutes);
        AnonymousRouteAddresses = (AnonymousRouteAddresses ?? [])
            .Select(a => IPAddress.TryParse(a?.Trim(), out var ip) ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> CleanPaths(List<string>? paths)
    {
        return (paths ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p) && p.Trim().StartsWith('/') && p.Trim().TrimEnd('/').Length > 1)
            .Select(p => p.Trim().TrimEnd('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>
/// Profile history works on its own: it also runs when "Enabled" (password protection) is false.
/// A copy is stored whenever the server wrote a changed profile file.
/// </summary>
public sealed class HistoryOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>The newest copies of each profile that are always kept</summary>
    public int KeepLast { get; set; } = 50;

    /// <summary>Beyond KeepLast: the last copy of each day is kept this many days (0 = none)</summary>
    public int KeepDailyDays { get; set; } = 30;

    /// <summary>How often the profile files are checked for changes</summary>
    public int ScanSeconds { get; set; } = 10;

    /// <summary>A rollback is refused while the player sent a request within this many minutes (or is in a raid)</summary>
    public int ActiveBlockMinutes { get; set; } = 3;

    public void Clamp()
    {
        KeepLast = Math.Clamp(KeepLast, 5, 1000);
        KeepDailyDays = Math.Clamp(KeepDailyDays, 0, 3650);
        ScanSeconds = Math.Clamp(ScanSeconds, 5, 3600);
        ActiveBlockMinutes = Math.Clamp(ActiveBlockMinutes, 1, 60);
    }
}

/// <summary>Uploads by players. The server owner changes both switches on the SIC page or with the console command "uploads".</summary>
public sealed class ProfileUploadOptions
{
    /// <summary>false = the whole function is off: players can neither download nor upload their profile, nothing is put in place</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>true = an upload waits until the server owner approves it; false = it is put in place by itself</summary>
    public bool RequireApproval { get; set; } = true;

    /// <summary>Largest accepted profile file. The web server itself stops at 28 MB.</summary>
    public int MaxMegabytes { get; set; } = 25;

    public void Clamp() => MaxMegabytes = Math.Clamp(MaxMegabytes, 1, 28);
}

public sealed class SecurityNoticeOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>A player signed in from an address the account never used before</summary>
    public bool NewAddress { get; set; } = true;
}

[Injectable(InjectionType.Singleton)]
public sealed class AuthSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public AuthSettings(ISptLogger<AuthSettings> logger)
    {
        Paths = new AuthPaths();
        Options = Load(logger);
    }

    public AuthPaths Paths { get; }
    public AuthOptions Options { get; }

    /// <summary>config.json is older than invitations and nobody has decided yet: registration stays open.</summary>
    public bool InvitationUndecided { get; private set; }

    private AuthOptions Load(ISptLogger<AuthSettings> logger)
    {
        var defaults = new AuthOptions();
        if (!File.Exists(Paths.Config))
        {
            File.WriteAllText(Paths.Config, JsonSerializer.Serialize(defaults, JsonOptions));
            return defaults;
        }

        try
        {
            string text = File.ReadAllText(Paths.Config);
            var loaded = JsonSerializer.Deserialize<AuthOptions>(text, JsonOptions) ?? defaults;
            loaded.Clamp();
            var names = Names(text);
            // SPT AUTH Host writes only "Enabled" on the first start: add the other settings so they can be edited
            bool fresh = names.Count == 0 || names is [nameof(AuthOptions.Enabled)];
            if (!fresh && !names.Contains(nameof(AuthOptions.RequireInvitation), StringComparer.OrdinalIgnoreCase))
            {
                // an update must not lock out players on a server that was open
                loaded.RequireInvitation = false;
                InvitationUndecided = true;
            }
            if (fresh) File.WriteAllText(Paths.Config, JsonSerializer.Serialize(loaded, JsonOptions));
            return loaded;
        }
        catch (JsonException ex)
        {
            // fail closed: a broken config keeps the protection on with default values
            logger.Error($"[Authenticator] config.json is invalid, using safe defaults (protection stays ON): {ex.Message}");
            return defaults;
        }
    }

    /// <summary>Changes the upload switches now and in config.json (all other values stay). Returns the problem, or null.</summary>
    public string? SaveUpload(bool? enabled, bool? requireApproval)
    {
        string? problem = Save(root =>
        {
            if (root[nameof(AuthOptions.ProfileUpload)] is not JsonObject upload)
            {
                root[nameof(AuthOptions.ProfileUpload)] = upload = JsonSerializer.SerializeToNode(Options.ProfileUpload, JsonOptions)!.AsObject();
            }
            upload[nameof(ProfileUploadOptions.Enabled)] = enabled ?? Options.ProfileUpload.Enabled;
            upload[nameof(ProfileUploadOptions.RequireApproval)] = requireApproval ?? Options.ProfileUpload.RequireApproval;
        });
        if (problem is null)
        {
            Options.ProfileUpload.Enabled = enabled ?? Options.ProfileUpload.Enabled;
            Options.ProfileUpload.RequireApproval = requireApproval ?? Options.ProfileUpload.RequireApproval;
        }
        return problem;
    }

    /// <summary>Switches the invitation rule now and in config.json. Returns the problem, or null.</summary>
    public string? SaveRequireInvitation(bool on)
    {
        string? problem = Save(root => root[nameof(AuthOptions.RequireInvitation)] = on);
        if (problem is null)
        {
            Options.RequireInvitation = on;
            InvitationUndecided = false;
        }
        return problem;
    }

    private string? Save(Action<JsonObject> change)
    {
        try
        {
            var root = (File.Exists(Paths.Config)
                ? JsonNode.Parse(File.ReadAllText(Paths.Config), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                : JsonSerializer.SerializeToNode(new AuthOptions(), JsonOptions)) as JsonObject;
            if (root is null)
            {
                return "not a JSON object";
            }
            change(root);
            string temporary = Paths.Config + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(JsonOptions));
            File.Move(temporary, Paths.Config, true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // ArgumentException: a name stands twice in the file
            return ex.Message;
        }
        return null;
    }

    private static List<string> Names(string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.EnumerateObject().Select(p => p.Name).ToList() : [];
    }
}

public sealed class AuthPaths
{
    public AuthPaths()
    {
        ModDirectory = Path.GetDirectoryName(typeof(AuthPaths).Assembly.Location)
            ?? throw new InvalidOperationException("Authenticator: mod directory unknown");
        DataDirectory = Path.Combine(ModDirectory, "data");
        Directory.CreateDirectory(DataDirectory);
    }

    public string ModDirectory { get; }
    public string DataDirectory { get; }
    public string Config => Path.Combine(ModDirectory, "config.json");
    public string Database => Path.Combine(DataDirectory, "authenticator.db");
    public string SetupCodes => Path.Combine(DataDirectory, "setup-codes.txt");
    public string HistoryDatabase => Path.Combine(DataDirectory, "profile-history.db");
}
