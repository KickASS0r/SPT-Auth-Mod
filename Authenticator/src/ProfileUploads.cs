using SptAuth.Shared;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

/// <summary>One uploaded profile. The profile itself is not part of it (loaded only when it is put in place).</summary>
/// <param name="State">pending, approved (waits until the player is offline), applied, rejected, failed or replaced</param>
/// <param name="Base">state of the server profile the decision was based on, see <see cref="ProfileUploads.Stamp"/></param>
public sealed record ProfileUpload(
    long Id,
    string ProfileId,
    DateTime TimeUtc,
    string? Ip,
    string State,
    long Size,
    string? Nickname,
    int? Level,
    int Items,
    long Roubles,
    int UnknownItems,
    string Base,
    string? Note,
    string? By,
    DateTime? DecidedUtc)
{
    public bool Open => State is "pending" or "approved";
}

/// <summary>What the checks read from a profile file.</summary>
public sealed record ProfileFile(string Id, string Username, long? Aid, ProfileSummary Summary, string? SptVersion, List<string> Templates);

/// <summary>
/// Players bring back a profile they played on their own server: they upload it in the launcher, the server owner
/// approves it in the SIC (or in SPT AUTH Host), then it replaces the profile on this server. The owner can switch
/// uploads off, or switch the approval off; then a checked upload is put in place by itself.
/// The state before is always kept in the profile history, so every import can be undone.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed partial class ProfileUploads(
    AuthSettings settings,
    AuthStore store,
    HistoryStore data,
    ProfileHistory history,
    SaveServer saves,
    ItemHelper items,
    ISptLogger<ProfileUploads> logger) : IOnUpdate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProfileUploadOptions Options => settings.Options.ProfileUpload;

    /// <summary>Uploads need the profile history: without it a wrong import could not be undone.</summary>
    public bool Available => Options.Enabled && history.Enabled;

    public int MaxBytes => Options.MaxMegabytes * 1024 * 1024;

    public List<ProfileUpload> List() => ReadUploads(null);
    public ProfileUpload? Latest(string profileId) => ReadUploads(profileId).FirstOrDefault();
    public ProfileUpload? OpenOf(string profileId) => ReadUploads(profileId).FirstOrDefault(u => u.Open);

    /// <summary>For display: a damaged database must not take the page or the launcher's question down.</summary>
    private List<ProfileUpload> ReadUploads(string? profileId)
    {
        try
        {
            return data.Uploads(profileId);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            history.Stop(ex);
            return [];
        }
    }

    /// <summary>What the player gets now: level, items and roubles of the profile on this server.</summary>
    public ProfileSummary? Current(string profileId)
    {
        if (!Profile(profileId, out var profile))
        {
            return null;
        }
        var pmc = profile.CharacterData?.PmcData;
        var list = pmc?.Inventory?.Items?.ToList() ?? [];
        long roubles = list.Where(i => i.Template.ToString() == ProfileSummary.Rouble).Sum(i => (long)(i.Upd?.StackObjectsCount ?? 1));
        return new ProfileSummary(pmc?.Info?.Nickname, pmc?.Info?.Level, list.Count, roubles);
    }

    /// <summary>Progress marker of the server profile. When it moves, the player went on playing here.</summary>
    private string Stamp(string profileId) => Profile(profileId, out var profile)
        ? $"{profile.CharacterData?.PmcData?.Info?.Experience}/{profile.CharacterData?.PmcData?.Inventory?.Items?.Count()}"
        : "";

    private bool Profile(string profileId, out SPTarkov.Server.Core.Models.Eft.Profile.SptProfile profile)
    {
        profile = null!;
        var id = new MongoId(profileId);
        if (!saves.ProfileExists(id))
        {
            return false;
        }
        profile = saves.GetProfile(id);
        return profile is not null;
    }

    // ---------- upload by the player ----------

    /// <summary>Checks and stores an upload of the signed-in player; an older open upload of the profile is replaced.</summary>
    public async Task<(ProfileUpload? Upload, string? Error)> SubmitAsync(string profileId, string username, byte[] json, string ip)
    {
        if (!Available)
        {
            return (null, "upload_disabled");
        }
        json = WithoutMark(json);
        var (file, error) = Check(json, profileId);
        if (file is null)
        {
            store.Audit("profile_upload_refused", profileId, username, ip, error);
            return (null, error);
        }
        int unknown = Unknown(file);
        // approval off means off: items this server does not know are only reported, the state before stays in the history
        bool automatic = !Options.RequireApproval;
        long id;
        await _gate.WaitAsync();
        try
        {
            id = data.AddUpload(profileId, ip, automatic ? "approved" : "pending", automatic ? "automatic" : null, json, file.Summary, unknown, Stamp(profileId));
        }
        finally
        {
            _gate.Release();
        }
        store.Audit("profile_uploaded", profileId, username, ip, $"#{id}, level {file.Summary.Level}, {file.Summary.Items} items" + (unknown > 0 ? $", {unknown} unknown" : ""));
        if (automatic)
        {
            logger.Info($"[Authenticator] {username} uploaded a profile (#{id}); approval is off, it is put in place as soon as the player is offline.");
            if (unknown > 0)
            {
                logger.Warning($"[Authenticator] Profile upload #{id} of {username} has {unknown} item(s) this server does not know; a mod may be missing here.");
            }
            await ProcessAsync(id);
        }
        else
        {
            Ask(username, id);
        }
        return (data.Upload(id), null);
    }

    private void Ask(string username, long id)
    {
        logger.Warning($"[Authenticator] {username} uploaded a profile (#{id}) and waits for your approval: SIC, Authenticator, \"Profile uploads\", or console: uploads");
        // SPT AUTH Host shows this as a message; a plain console window only gets the log line above
        if (Console.IsOutputRedirected)
        {
            ConsoleChannel.WriteLine("@json upload " + JsonSerializer.Serialize(new { id, user = username }));
        }
    }

    // ---------- decision of the server owner ----------

    /// <summary>Approves an upload. It replaces the profile at once, or when the player is offline.</summary>
    public async Task<(ProfileUpload? Upload, string? Error)> ApproveAsync(long id, string by)
    {
        if (!Options.Enabled)
        {
            return (null, "transfer-off");
        }
        await _gate.WaitAsync();
        try
        {
            if (data.Upload(id) is not { State: "pending" } upload)
            {
                return (null, "no-upload");
            }
            if (!history.Enabled)
            {
                return (null, "history-off");
            }
            data.SetUpload(id, "approved", by, null, Stamp(upload.ProfileId));
            _givenUp.TryRemove(id, out _); // an earlier attempt failed, this one counts
            store.Audit("profile_upload_approved", upload.ProfileId, Username(upload.ProfileId), null, $"#{id} ({by})");
        }
        catch (Exception ex) when (ProfileHistory.Unreadable(ex))
        {
            GiveUp(id, ex);
            return (null, "failed");
        }
        finally
        {
            _gate.Release();
        }
        try
        {
            await ProcessAsync(id);
            return (data.Upload(id), null);
        }
        catch (Exception ex) when (ProfileHistory.Unreadable(ex))
        {
            GiveUp(id, ex);
            return (null, "failed");
        }
    }

    /// <returns>True when refused, false when the upload does not wait any more, null when it failed.</returns>
    public async Task<bool?> RejectAsync(long id, string by)
    {
        await _gate.WaitAsync();
        try
        {
            if (data.Upload(id) is not { Open: true } upload)
            {
                return false;
            }
            data.SetUpload(id, "rejected", by, null);
            store.Audit("profile_upload_rejected", upload.ProfileId, Username(upload.ProfileId), null, $"#{id} ({by})");
            logger.Info($"[Authenticator] Profile upload #{id} of {Username(upload.ProfileId)} rejected by {by}.");
            return true;
        }
        catch (Exception ex) when (ProfileHistory.Unreadable(ex))
        {
            GiveUp(id, ex);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Refuses uploads whose profile was removed, whatever removed it: nobody could approve or refuse them any more. A
    /// profile the server only failed to read still has its file, its upload stays.
    /// </summary>
    public async Task CloseOrphansAsync()
    {
        if (!history.Enabled)
        {
            return;
        }
        foreach (var upload in data.Uploads().Where(u => u.Open && !_givenUp.ContainsKey(u.Id)))
        {
            if (!saves.ProfileExists(new MongoId(upload.ProfileId)) && !File.Exists(Path.Combine("user", "profiles", upload.ProfileId + ".json")))
            {
                await RejectAsync(upload.Id, "profile removed");
            }
        }
    }

    public string? SetOptions(bool? enabled, bool? requireApproval, string by)
    {
        if (settings.SaveUpload(enabled, requireApproval) is { } error)
        {
            logger.Error($"[Authenticator] config.json not changed: {error}");
            return "config";
        }
        string state = $"uploads {(Options.Enabled ? "on" : "off")}, approval {(Options.RequireApproval ? "on" : "off")}";
        store.Audit("profile_upload_settings", null, null, null, $"{state} ({by})");
        logger.Warning($"[Authenticator] Profile uploads changed by {by}: {state}.");
        return null;
    }

    // ---------- putting it in place ----------

    /// <summary>Uploads that failed in a way that could not even be noted: not tried again every ten seconds.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> _givenUp = [];

    private void GiveUp(long id, Exception ex)
    {
        _givenUp[id] = true;
        logger.Error($"[Authenticator] Profile upload #{id} stopped until the next start of the server: {ex.Message}");
    }

    public async Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (secondsSinceLastRun < 10 || !Available)
        {
            return false;
        }
        try
        {
            await CloseOrphansAsync();
            foreach (var id in data.ApprovedUploads().Where(id => !_givenUp.ContainsKey(id)))
            {
                try
                {
                    await ProcessAsync(id);
                }
                catch (Exception ex) when (ProfileHistory.Unreadable(ex))
                {
                    GiveUp(id, ex);
                }
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            history.Stop(ex); // the list of the uploads itself: the database of the history
        }
        return true;
    }

    /// <summary>Puts an approved upload in place when the player is offline; otherwise it stays approved.</summary>
    private async Task ProcessAsync(long id)
    {
        await _gate.WaitAsync();
        try
        {
            // switched off: an approved upload rests until the owner switches it on again
            if (!Options.Enabled || data.Upload(id) is not { State: "approved" } upload || history.Blocker(upload.ProfileId) is "active" or "in-raid")
            {
                return;
            }
            string user = Username(upload.ProfileId) ?? upload.ProfileId;
            if (Stamp(upload.ProfileId) != upload.Base)
            {
                // the player went on playing here: never overwrite that without a new look
                data.SetUpload(id, "pending", null, "changed");
                Ask(user, id);
                return;
            }
            byte[]? json;
            try
            {
                json = data.UploadData(id);
            }
            catch (Exception ex) when (ProfileHistory.Unreadable(ex))
            {
                logger.Error($"[Authenticator] Profile upload #{id} cannot be read: {ex.Message}");
                json = null;
            }
            if (json is null)
            {
                data.SetUpload(id, "failed", upload.By, "no-data");
                return;
            }
            // names and ids may have changed since the upload
            var (file, problem) = Check(json, upload.ProfileId);
            if (file is null)
            {
                Fail(problem!);
                return;
            }
            var (undo, error) = await history.ReplaceAsync(upload.ProfileId, json, "before_upload", upload.By ?? "?");
            if (undo is null)
            {
                if (error is not ("active" or "in-raid"))
                {
                    Fail(error ?? "failed");
                }
                return;
            }
            try
            {
                data.SetUpload(id, "applied", upload.By, "#" + undo);
            }
            catch (Exception ex) when (ProfileHistory.Unreadable(ex))
            {
                logger.Error($"[Authenticator] Profile upload #{id} of {user} is in place, the state before is copy #{undo}, but that could not be noted.");
                throw;
            }
            store.Audit("profile_upload_applied", upload.ProfileId, user, null, $"#{id}, undo #{undo} ({upload.By})");
            logger.Warning($"[Authenticator] Profile upload #{id} of {user} is in place; the state before is copy #{undo}.");

            void Fail(string reason)
            {
                data.SetUpload(id, "failed", upload.By, reason);
                store.Audit("profile_upload_failed", upload.ProfileId, user, null, $"#{id}: {reason}");
                logger.Error($"[Authenticator] Profile upload #{id} of {user} was not put in place ({reason}); the profile is unchanged.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The server owner puts a profile file in place, also one of a player who is new on this server.</summary>
    public async Task<(string? ProfileId, bool Created, long? UndoId, int Unknown, string? Error)> ImportAsync(byte[] json, string by)
    {
        json = WithoutMark(json);
        var (file, error) = Check(json, null);
        if (file is null)
        {
            return (null, false, null, 0, error);
        }
        int unknown = Unknown(file);
        await _gate.WaitAsync();
        try
        {
            if (saves.ProfileExists(new MongoId(file.Id)))
            {
                var (undo, problem) = await history.ReplaceAsync(file.Id, json, "before_upload", by);
                if (undo is null)
                {
                    return (file.Id, false, null, unknown, problem ?? "failed");
                }
                store.Audit("profile_imported", file.Id, file.Username, null, $"undo #{undo} ({by})");
                return (file.Id, false, undo, unknown, null);
            }
            if (!await history.CreateAsync(file.Id, json))
            {
                return (file.Id, true, null, unknown, "broken-file");
            }
            store.Audit("profile_imported", file.Id, file.Username, null, $"new ({by})");
            logger.Warning($"[Authenticator] New profile {file.Username} imported by {by}.");
            return (file.Id, true, null, unknown, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- checks ----------

    [GeneratedRegex(@"\A[0-9a-f]{24}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\A\d+\.\d+")]
    private static partial Regex LinePattern();

    /// <summary>
    /// The file must be a profile with a character, of this server line, and must not take over the name or the ids of
    /// another player: sign-in finds an account by its user name. <paramref name="owner"/> is the signed-in profile,
    /// null for an import by the server owner.
    /// </summary>
    private (ProfileFile? File, string? Error) Check(byte[] json, string? owner)
    {
        ProfileFile? file;
        try
        {
            file = Read(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return (null, "not_a_profile");
        }
        // unknown items are only reported, but an id that is none was never written by a game
        if (file is null || file.Templates.Any(t => !IdPattern().IsMatch(t)))
        {
            return (null, "not_a_profile");
        }
        if (owner is not null && file.Id != owner)
        {
            return (null, "wrong_profile");
        }
        if (file.Summary.Nickname is null)
        {
            return (null, "no_character");
        }
        string line = LinePattern().Match(ServerVersion).Value;
        if (file.SptVersion is null || LinePattern().Match(file.SptVersion).Value != line)
        {
            return (null, "wrong_version");
        }
        if (Profile(file.Id, out var own)
            && (own.ProfileInfo?.Username != file.Username || (own.ProfileInfo?.Aid is { } aid && aid != file.Aid)))
        {
            return (null, "wrong_profile");
        }
        foreach (var (id, other) in saves.GetProfiles())
        {
            var info = other.ProfileInfo;
            if (id.ToString() == file.Id)
            {
                continue;
            }
            if (string.Equals(info?.Username, file.Username, StringComparison.OrdinalIgnoreCase)
                || string.Equals(other.CharacterData?.PmcData?.Info?.Nickname, file.Summary.Nickname, StringComparison.OrdinalIgnoreCase))
            {
                return (null, "name_taken");
            }
            if (info?.Aid is { } used && used == file.Aid)
            {
                return (null, "id_taken");
            }
        }
        return (file, null);
    }

    internal static readonly string ServerVersion =
        typeof(SaveServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Some editors put a byte order mark in front, which the JSON reader refuses.</summary>
    private static byte[] WithoutMark(byte[] json) => json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? json[3..] : json;

    private static ProfileFile? Read(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Child(root, "info") is not { } info || Child(root, "characters") is not { } characters)
        {
            return null;
        }
        if (Http.Str(info, "id") is not { } id || !IdPattern().IsMatch(id) || Http.Str(info, "username") is not { Length: > 0 and <= 64 } username)
        {
            return null;
        }
        var templates = new List<string>();
        foreach (var name in new[] { "pmc", "scav" })
        {
            if (Child(characters, name) is not { } character)
            {
                continue;
            }
            // the character of another profile inside this file would share its items and quests
            if (name == "pmc" && Http.Str(character, "_id") is { Length: > 0 } own && own != id)
            {
                return null;
            }
            if (Child(character, "Inventory") is { } inventory && inventory.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                templates.AddRange(list.EnumerateArray().Select(i => Http.Str(i, "_tpl") ?? ""));
            }
        }
        long? aid = info.TryGetProperty("aid", out var number) && number.TryGetInt64(out var value) ? value : null;
        string? version = Child(root, "spt") is { } spt ? Http.Str(spt, "version") : null;
        return new ProfileFile(id, username, aid, ProfileSummary.Read(json), version, templates);
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    /// <summary>Items whose template this server does not have, usually from a mod that is missing here.</summary>
    private int Unknown(ProfileFile file) =>
        file.Templates.Count(t => !IdPattern().IsMatch(t) || !items.IsItemInDb(new MongoId(t)));

    internal static bool IsId(string text) => IdPattern().IsMatch(text);

    private string? Username(string profileId) => Profile(profileId, out var profile) ? profile.ProfileInfo?.Username : null;

    public string NameOf(string profileId) => Username(profileId) ?? profileId;

    public static string Explain(string? error) => error switch
    {
        "not_a_profile" => "this is not an SPT profile",
        "wrong_profile" => "the file belongs to another profile (id, account id or user name differ)",
        "no_character" => "the profile has no character yet",
        "wrong_version" => "the profile is from another SPT version",
        "name_taken" => "another profile on this server has the same user name or nickname",
        "id_taken" => "another profile on this server has the same account id",
        "broken-file" or "broken-snapshot" => "the server cannot load the file, nothing was changed",
        "changed" => "the player went on playing on this server after the upload",
        "no-upload" => "no upload is waiting for this profile",
        "transfer-off" => "taking profiles along is switched off (uploads on)",
        "config" => "config.json could not be changed, see the server log",
        _ => ProfileHistoryConsoleCommandProvider.Explain(error),
    };
}
