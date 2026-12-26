using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Profile;

namespace Authenticator;

/// <summary>One stored copy of a profile file. Data is not part of it (loaded only for a rollback).</summary>
public sealed record ProfileSnapshot(
    long Id,
    string ProfileId,
    DateTime TimeUtc,
    string Reason,
    string? By,
    long Size,
    string? Nickname,
    int? Level,
    int Items,
    long Roubles);

/// <summary>
/// Versioned copies of user/profiles/&lt;id&gt;.json in their own SQLite file (data/profile-history.db), so the large
/// profile blobs never slow down sign-ins in authenticator.db. Copies are Brotli-compressed; a copy is only stored when
/// the file differs from the last copy of that profile (SHA-256).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class HistoryStore(AuthSettings settings)
{
    private readonly object _lock = new();
    private SqliteConnection? _connection;

    private SqliteConnection Db
    {
        get
        {
            if (_connection is not null)
            {
                return _connection;
            }
            NativeSqlite.Init(settings.Paths.ModDirectory);
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = settings.Paths.HistoryDatabase,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());
            try
            {
                Prepare(connection);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
            _connection = connection;
            return connection;
        }
    }

    private static void Prepare(SqliteConnection connection)
    {
        connection.Open();
        Execute(connection, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS snapshots(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id TEXT NOT NULL,
                time_utc TEXT NOT NULL,
                reason TEXT NOT NULL,
                by TEXT NULL,
                sha256 TEXT NOT NULL,
                size INTEGER NOT NULL,
                nickname TEXT NULL,
                level INTEGER NULL,
                items INTEGER NOT NULL,
                roubles INTEGER NOT NULL,
                data BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_snapshots_profile ON snapshots(profile_id, id);
            CREATE TABLE IF NOT EXISTS uploads(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id TEXT NOT NULL,
                time_utc TEXT NOT NULL,
                ip TEXT NULL,
                state TEXT NOT NULL,
                size INTEGER NOT NULL,
                nickname TEXT NULL,
                level INTEGER NULL,
                items INTEGER NOT NULL,
                roubles INTEGER NOT NULL,
                unknown INTEGER NOT NULL,
                base TEXT NOT NULL,
                note TEXT NULL,
                by TEXT NULL,
                decided_utc TEXT NULL,
                data BLOB NULL);
            CREATE INDEX IF NOT EXISTS ix_uploads_profile ON uploads(profile_id, id);
            CREATE TABLE IF NOT EXISTS upload_mods(upload_id INTEGER PRIMARY KEY, mods TEXT NOT NULL);
            INSERT OR IGNORE INTO meta(key, value) VALUES('schema_version', '1');
            """);
    }

    /// <summary>SHA-256 of the newest copy of each profile.</summary>
    public Dictionary<string, string> LatestHashes()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, """
                SELECT s.profile_id, s.sha256 FROM snapshots s
                JOIN (SELECT profile_id, MAX(id) AS id FROM snapshots GROUP BY profile_id) m ON m.id = s.id
                """);
            using var reader = cmd.ExecuteReader();
            var result = new Dictionary<string, string>();
            while (reader.Read())
            {
                result[reader.GetString(0)] = reader.GetString(1);
            }
            return result;
        }
    }

    public long Insert(string profileId, string reason, string? by, string sha256, byte[] json, ProfileSummary summary)
    {
        byte[] packed = Pack(json);
        lock (_lock)
        {
            using var cmd = Command(Db, """
                INSERT INTO snapshots(profile_id, time_utc, reason, by, sha256, size, nickname, level, items, roubles, data)
                VALUES($p, $t, $r, $b, $h, $s, $n, $l, $i, $m, $d);
                SELECT last_insert_rowid();
                """,
                ("$p", profileId), ("$t", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)), ("$r", reason),
                ("$b", (object?)by ?? DBNull.Value), ("$h", sha256), ("$s", json.LongLength),
                ("$n", (object?)summary.Nickname ?? DBNull.Value), ("$l", (object?)summary.Level ?? DBNull.Value),
                ("$i", summary.Items), ("$m", summary.Roubles), ("$d", packed));
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public List<ProfileSnapshot> List(string profileId, int limit = 1000)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, """
                SELECT id, profile_id, time_utc, reason, by, size, nickname, level, items, roubles
                FROM snapshots WHERE profile_id = $p ORDER BY id DESC LIMIT $n
                """, ("$p", profileId), ("$n", limit));
            using var reader = cmd.ExecuteReader();
            var result = new List<ProfileSnapshot>();
            while (reader.Read())
            {
                result.Add(new ProfileSnapshot(reader.GetInt64(0), reader.GetString(1),
                    DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    reader.GetInt32(8), reader.GetInt64(9)));
            }
            return result;
        }
    }

    /// <summary>Number of copies and stored (compressed) bytes for each profile.</summary>
    public Dictionary<string, (int Count, long Bytes)> Totals()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT profile_id, COUNT(*), SUM(LENGTH(data)) FROM snapshots GROUP BY profile_id");
            using var reader = cmd.ExecuteReader();
            var result = new Dictionary<string, (int, long)>();
            while (reader.Read())
            {
                result[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt64(2));
            }
            return result;
        }
    }

    /// <summary>The profile JSON of one copy, or null when the copy does not belong to that profile.</summary>
    public byte[]? Load(string profileId, long id)
    {
        byte[] packed;
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT data FROM snapshots WHERE id = $id AND profile_id = $p", ("$id", id), ("$p", profileId));
            if (cmd.ExecuteScalar() is not byte[] data)
            {
                return null;
            }
            packed = data;
        }
        return Unpack(packed);
    }

    private static byte[] Pack(byte[] json)
    {
        using var buffer = new MemoryStream();
        using (var brotli = new BrotliStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(json);
        }
        return buffer.ToArray();
    }

    private static byte[] Unpack(byte[] packed)
    {
        using var input = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    // ---------- uploaded profiles (ProfileUploads) ----------

    private const int KeepUploads = 20;
    private const string UploadColumns = "id, profile_id, time_utc, ip, state, size, nickname, level, items, roubles, unknown, base, note, by, decided_utc";

    /// <summary>Stores an upload; an older open one of the same profile is replaced. Only open uploads keep their data.</summary>
    public long AddUpload(string profileId, string ip, string state, string? by, byte[] json, ProfileSummary summary, int unknown, string baseStamp)
    {
        byte[] packed = Pack(json);
        lock (_lock)
        {
            using var tx = Db.BeginTransaction();
            Execute(Db, "UPDATE uploads SET state = 'replaced', data = NULL WHERE profile_id = $p AND state IN ('pending', 'approved')", ("$p", profileId));
            using var cmd = Command(Db, """
                INSERT INTO uploads(profile_id, time_utc, ip, state, size, nickname, level, items, roubles, unknown, base, by, data)
                VALUES($p, $t, $ip, $st, $s, $n, $l, $i, $m, $u, $b, $by, $d);
                SELECT last_insert_rowid();
                """,
                ("$p", profileId), ("$t", Now()), ("$ip", ip), ("$st", state), ("$s", json.LongLength),
                ("$n", (object?)summary.Nickname ?? DBNull.Value), ("$l", (object?)summary.Level ?? DBNull.Value),
                ("$i", summary.Items), ("$m", summary.Roubles), ("$u", unknown), ("$b", baseStamp), ("$by", (object?)by ?? DBNull.Value), ("$d", packed));
            long id = (long)cmd.ExecuteScalar()!;
            Execute(Db, "DELETE FROM uploads WHERE profile_id = $p AND id NOT IN (SELECT id FROM uploads WHERE profile_id = $p ORDER BY id DESC LIMIT $n)",
                ("$p", profileId), ("$n", KeepUploads));
            Execute(Db, "DELETE FROM upload_mods WHERE upload_id NOT IN (SELECT id FROM uploads)");
            tx.Commit();
            return id;
        }
    }

    /// <summary>Server mods of the player at the time of the upload; false when there is a list already.</summary>
    public bool AddUploadMods(long id, string json)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "INSERT OR IGNORE INTO upload_mods(upload_id, mods) VALUES($id, $m)", ("$id", id), ("$m", json));
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public string? UploadMods(long id)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT mods FROM upload_mods WHERE upload_id = $id", ("$id", id));
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>Uploads of one profile or of all, newest first.</summary>
    public List<ProfileUpload> Uploads(string? profileId = null) => ReadUploads(
        $"SELECT {UploadColumns} FROM uploads WHERE $p = '' OR profile_id = $p ORDER BY id DESC LIMIT 200", ("$p", profileId ?? ""));

    public ProfileUpload? Upload(long id) => ReadUploads($"SELECT {UploadColumns} FROM uploads WHERE id = $id", ("$id", id)).FirstOrDefault();

    public List<long> ApprovedUploads() =>
        ReadUploads($"SELECT {UploadColumns} FROM uploads WHERE state = 'approved' ORDER BY id").Select(u => u.Id).ToList();

    public byte[]? UploadData(long id)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT data FROM uploads WHERE id = $id", ("$id", id));
            return cmd.ExecuteScalar() is byte[] packed ? Unpack(packed) : null;
        }
    }

    public void SetUpload(long id, string state, string? by, string? note, string? baseStamp = null)
    {
        lock (_lock)
        {
            Execute(Db, """
                UPDATE uploads SET state = $s, by = $by, note = $n, decided_utc = $t, base = COALESCE($b, base),
                    data = CASE WHEN $s IN ('pending', 'approved') THEN data ELSE NULL END
                WHERE id = $id
                """,
                ("$id", id), ("$s", state), ("$by", (object?)by ?? DBNull.Value), ("$n", (object?)note ?? DBNull.Value),
                ("$t", Now()), ("$b", (object?)baseStamp ?? DBNull.Value));
        }
    }

    private List<ProfileUpload> ReadUploads(string sql, params (string Name, object Value)[] parameters)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, sql, parameters);
            using var reader = cmd.ExecuteReader();
            var result = new List<ProfileUpload>();
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            while (reader.Read())
            {
                result.Add(new ProfileUpload(reader.GetInt64(0), reader.GetString(1), Utc(reader.GetString(2)), Text(3), reader.GetString(4),
                    reader.GetInt64(5), Text(6), reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.GetInt32(8), reader.GetInt64(9),
                    reader.GetInt32(10), reader.GetString(11), Text(12), Text(13), Text(14) is { } decided ? Utc(decided) : null));
            }
            return result;
        }
    }

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    private static DateTime Utc(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    /// <summary>Keeps the newest keepLast copies, then the last copy of each local day for keepDays days.</summary>
    public int Prune(string profileId, int keepLast, int keepDays)
    {
        var all = List(profileId, int.MaxValue);
        var doomed = new List<long>();
        var days = new HashSet<DateOnly>();
        var oldest = DateOnly.FromDateTime(DateTime.Now.AddDays(-keepDays));
        for (int i = 0; i < all.Count; i++)
        {
            var day = DateOnly.FromDateTime(all[i].TimeUtc.ToLocalTime());
            // the list is newest first, so the first copy seen of a day is that day's last one;
            // days already covered by the newest copies need no extra daily copy
            if (i < keepLast)
            {
                days.Add(day);
                continue;
            }
            if (keepDays > 0 && day > oldest && days.Add(day))
            {
                continue;
            }
            doomed.Add(all[i].Id);
        }
        if (doomed.Count == 0)
        {
            return 0;
        }
        lock (_lock)
        {
            using var tx = Db.BeginTransaction();
            foreach (var id in doomed)
            {
                Execute(Db, "DELETE FROM snapshots WHERE id = $id", ("$id", id));
            }
            tx.Commit();
        }
        return doomed.Count;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        return cmd;
    }

    private static void Execute(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = Command(db, sql, parameters);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>What the history list shows of a copy, read from the profile JSON.</summary>
public sealed record ProfileSummary(string? Nickname, int? Level, int Items, long Roubles)
{
    public const string Rouble = "5449016a4bdc2d6f028b456f";

    public static ProfileSummary Read(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("characters", out var characters)
            || !characters.TryGetProperty("pmc", out var pmc) || pmc.ValueKind != JsonValueKind.Object)
        {
            return new ProfileSummary(null, null, 0, 0);
        }
        string? nickname = null;
        int? level = null;
        if (pmc.TryGetProperty("Info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            nickname = info.TryGetProperty("Nickname", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            level = info.TryGetProperty("Level", out var l) && l.TryGetInt32(out var lv) ? lv : null;
        }
        int items = 0;
        long roubles = 0;
        if (pmc.TryGetProperty("Inventory", out var inventory) && inventory.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                items++;
                if (item.TryGetProperty("_tpl", out var tpl) && tpl.GetString() == Rouble)
                {
                    roubles += item.TryGetProperty("upd", out var upd) && upd.TryGetProperty("StackObjectsCount", out var count) && count.TryGetInt64(out var c) ? c : 1;
                }
            }
        }
        return new ProfileSummary(nickname, level, items, roubles);
    }

    /// <summary>
    /// SHA-256 of the profile without fields the server moves on every save, so an idle profile is not copied every minute.
    /// Found 19.12.2026 on 5.0: characters.*.battlePassDocumentLimitData.*.nextResetTime advances at each autosave.
    /// </summary>
    public static string ContentHash(byte[] json)
    {
        try
        {
            return Hash(json);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // a file edited by hand, for example with the same name twice: only without the server's own fields left out
            return Convert.ToHexString(SHA256.HashData(json));
        }
    }

    private static string Hash(byte[] json)
    {
        var root = JsonNode.Parse(json);
        if (root?["characters"] is JsonObject characters)
        {
            foreach (var (_, character) in characters)
            {
                // the server stamps both every minute, also when nothing else happened
                (character?["Health"] as JsonObject)?.Remove("UpdateTime");
                (character?["Hideout"] as JsonObject)?.Remove("sptUpdateLastRunTimestamp");
                if (character?["battlePassDocumentLimitData"] is JsonObject limits)
                {
                    foreach (var (_, limit) in limits)
                    {
                        (limit as JsonObject)?.Remove("nextResetTime");
                    }
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root?.ToJsonString() ?? "")));
    }
}

/// <summary>
/// Stores a copy whenever the server wrote a changed profile file, and puts an old copy back on request.
/// A rollback is refused while the player is active; the state before it is stored first, so a rollback can be undone.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ProfileHistory(
    AuthSettings settings,
    HistoryStore history,
    AuthStore store,
    SaveServer saves,
    PlayerStateProvider state,
    ISptLogger<ProfileHistory> logger) : IOnUpdate
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (DateTime Written, long Length)> _seen = [];
    /// <summary>Checks in a row in which a profile file could not be read.</summary>
    private readonly Dictionary<string, int> _failed = [];
    private Dictionary<string, string>? _hashes;
    private bool _broken;

    private HistoryOptions Options => settings.Options.ProfileHistory;
    public bool Enabled => Options.Enabled && !_broken;
    private static string ProfileDirectory => Path.GetFullPath(Path.Combine("user", "profiles"));
    private static string FileOf(string profileId) => Path.Combine(ProfileDirectory, profileId + ".json");

    public async Task<bool> OnUpdateAsync(long secondsSinceLastRun, CancellationToken cancellationToken)
    {
        if (!Enabled || secondsSinceLastRun < Options.ScanSeconds)
        {
            return false;
        }
        await ScanAsync(cancellationToken);
        return true;
    }

    /// <summary>Stores a copy of every profile file that changed since the last check.</summary>
    public async Task ScanAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            return; // a rollback or manual copy is running
        }
        try
        {
            _hashes ??= history.LatestHashes();
            foreach (var id in saves.GetProfiles().Keys.Select(k => k.ToString()))
            {
                var file = new FileInfo(FileOf(id));
                if (!file.Exists)
                {
                    continue;
                }
                var stamp = (file.LastWriteTimeUtc, file.Length);
                if (_seen.TryGetValue(id, out var last) && last == stamp)
                {
                    continue;
                }
                // a file that could not be read stays unseen: this state is tried again at the next check
                if (await Capture(id, "auto", null, cancellationToken) is not null)
                {
                    _seen[id] = stamp;
                    _failed.Remove(id);
                }
                else if ((_failed[id] = _failed.GetValueOrDefault(id) + 1) == 5)
                {
                    logger.Warning($"[Authenticator] No copies of profile {id} at the moment: its file is locked or damaged.");
                }
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            Stop(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The database or the packed content of one copy is damaged.</summary>
    internal static bool Unreadable(Exception ex) => ex is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException;

    /// <summary>Never let the history disturb the server: report once and switch it off until the next start.</summary>
    internal void Stop(Exception ex)
    {
        if (_broken)
        {
            return;
        }
        _broken = true;
        logger.Error($"[Authenticator] Profile history stopped: {ex.Message}");
    }

    private T Show<T>(Func<T> read, T empty)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            Stop(ex);
            return empty;
        }
    }

    private const long Unchanged = 0;

    /// <summary>
    /// Stores the current profile file when it differs from the last copy. Returns the new copy id, <see cref="Unchanged"/>
    /// when there is nothing new (never with <paramref name="force"/>), or null when the file could not be read.
    /// </summary>
    private async Task<long?> Capture(string profileId, string reason, string? by, CancellationToken cancellationToken, bool force = false)
    {
        byte[] json;
        try
        {
            json = await File.ReadAllBytesAsync(FileOf(profileId), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // the server is writing it: next check
        }
        ProfileSummary summary;
        try
        {
            summary = ProfileSummary.Read(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // half written or broken: never store it
        }
        string hash = ProfileSummary.ContentHash(json);
        _hashes ??= history.LatestHashes();
        if (!force && _hashes.TryGetValue(profileId, out var known) && known == hash)
        {
            return Unchanged;
        }
        long id = history.Insert(profileId, reason, by, hash, json, summary);
        _hashes[profileId] = hash;
        history.Prune(profileId, Options.KeepLast, Options.KeepDailyDays);
        return id;
    }

    public List<ProfileSnapshot> List(string profileId, int limit = 1000) => Show(() => history.List(profileId, limit), []);

    /// <summary>All server profiles with a display name (PMC nickname, else account name), sorted by name.</summary>
    public List<(string Id, string Name)> Profiles() => saves.GetProfiles()
        .Select(p => (p.Key.ToString(), p.Value.CharacterData?.PmcData?.Info?.Nickname is { Length: > 0 } nick
            ? $"{nick} ({p.Value.ProfileInfo?.Username})" : p.Value.ProfileInfo?.Username ?? p.Key.ToString()))
        .OrderBy(p => p.Item2, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public Dictionary<string, (int Count, long Bytes)> Totals() => Show(history.Totals, []);

    /// <summary>Saves the profile from memory and stores a copy now, even when nothing changed.</summary>
    public async Task<(long? Id, string? Error)> SnapshotAsync(string profileId, string by)
    {
        if (!Enabled)
        {
            return (null, "history-off");
        }
        var mongo = new MongoId(profileId);
        if (!saves.ProfileExists(mongo))
        {
            return (null, "no-profile");
        }
        await _gate.WaitAsync();
        try
        {
            await saves.SaveProfileAsync(mongo);
            var id = await Capture(profileId, "manual", by, CancellationToken.None, force: true);
            if (id is null)
            {
                return (null, "failed");
            }
            store.Audit("profile_snapshot", profileId, Username(profileId), null, $"#{id} ({by})");
            return (id, null);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.Error($"[Authenticator] No copy of profile {profileId}: {ex.Message}");
            return (null, "failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Why a rollback is not possible right now, or null.</summary>
    public string? Blocker(string profileId)
    {
        var mongo = new MongoId(profileId);
        if (!saves.ProfileExists(mongo))
        {
            return "no-profile";
        }
        if (state.InRaid(profileId))
        {
            return "in-raid";
        }
        return state.Active(profileId, Options.ActiveBlockMinutes) ? "active" : null;
    }

    /// <summary>
    /// Puts copy <paramref name="snapshotId"/> back: stores the current state ("before_rollback"), writes the copy to
    /// user/profiles/&lt;id&gt;.json and loads it into the server (migration and load callbacks run as at startup).
    /// </summary>
    public async Task<(long? UndoId, string? Error)> RollbackAsync(string profileId, long snapshotId, string by)
    {
        if (!Enabled)
        {
            return (null, "history-off");
        }
        byte[]? json;
        try
        {
            json = history.Load(profileId, snapshotId);
        }
        catch (Exception ex) when (Unreadable(ex))
        {
            logger.Error($"[Authenticator] Copy #{snapshotId} of profile {profileId} cannot be read: {ex.Message}");
            return (null, "broken-snapshot");
        }
        if (json is null)
        {
            return (null, "no-snapshot");
        }
        var (undo, error) = await ReplaceAsync(profileId, json, "before_rollback", by);
        if (undo is not null)
        {
            store.Audit("profile_rollback", profileId, Username(profileId), null, $"#{snapshotId}, undo #{undo} ({by})");
            logger.Warning($"[Authenticator] Profile {profileId} rolled back to copy #{snapshotId} by {by}; the state before is copy #{undo}.");
        }
        return (undo, error);
    }

    /// <summary>
    /// Replaces a profile while the player is offline: stores the current state under <paramref name="reason"/>, writes
    /// the file and loads it into the server. When the server cannot load it, the state from before is put back.
    /// </summary>
    public async Task<(long? UndoId, string? Error)> ReplaceAsync(string profileId, byte[] json, string reason, string by)
    {
        if (!Enabled)
        {
            return (null, "history-off");
        }
        if (Blocker(profileId) is { } blocker)
        {
            return (null, blocker);
        }
        await _gate.WaitAsync();
        try
        {
            if (Blocker(profileId) is { } late)
            {
                return (null, late);
            }
            try
            {
                ProfileSummary.Read(json);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return (null, "broken-snapshot");
            }
            var mongo = new MongoId(profileId);
            // the file on disk must be the memory state before it is kept as the undo copy
            await saves.SaveProfileAsync(mongo);
            long? undo = await Capture(profileId, reason, by, CancellationToken.None, force: true);
            if (undo is null)
            {
                return (null, "failed");
            }
            byte[] previous = await File.ReadAllBytesAsync(FileOf(profileId));
            await Write(profileId, json); // when this fails, file and server still have the state from before
            if (!await Load(profileId))
            {
                if (!await WriteAndLoad(profileId, previous))
                {
                    logger.Error($"[Authenticator] Profile {profileId}: the state before (copy #{undo}) did not load either; restart the server and check the profile.");
                }
                return (null, "broken-snapshot");
            }
            _hashes ??= history.LatestHashes();
            _seen.Remove(profileId);
            return (undo, null);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.Error($"[Authenticator] Profile {profileId} was not replaced: {ex.Message}");
            return (null, "failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Adds a profile file the server does not have yet. False when the server cannot load it; the file is removed then.</summary>
    public async Task<bool> CreateAsync(string profileId, byte[] json)
    {
        await _gate.WaitAsync();
        try
        {
            string file = FileOf(profileId);
            if (File.Exists(file) || saves.ProfileExists(new MongoId(profileId)))
            {
                return false;
            }
            if (await WriteAndLoad(profileId, json))
            {
                return true;
            }
            if (saves.ProfileExists(new MongoId(profileId)))
            {
                saves.DeleteProfileById(new MongoId(profileId));
            }
            File.Delete(file);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The profile as the game would save it now, for the player's own download.</summary>
    public async Task<byte[]?> ExportAsync(string profileId)
    {
        var mongo = new MongoId(profileId);
        if (!saves.ProfileExists(mongo))
        {
            return null;
        }
        await _gate.WaitAsync();
        try
        {
            await saves.SaveProfileAsync(mongo);
            return await File.ReadAllBytesAsync(FileOf(profileId));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>False also when the file cannot be written.</summary>
    private async Task<bool> WriteAndLoad(string profileId, byte[] json)
    {
        try
        {
            await Write(profileId, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error($"[Authenticator] Profile {profileId} cannot be written: {ex.Message}");
            return false;
        }
        return await Load(profileId);
    }

    private static async Task Write(string profileId, byte[] json)
    {
        string file = FileOf(profileId);
        string temporary = file + ".rollback.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, json);
            File.Move(temporary, file, true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task<bool> Load(string profileId)
    {
        var mongo = new MongoId(profileId);
        try
        {
            await saves.LoadProfileAsync(mongo);
            return saves.ProfileExists(mongo) && !saves.IsProfileInvalidOrUnloadable(mongo);
        }
        catch (Exception ex)
        {
            logger.Error($"[Authenticator] Profile {profileId} does not load: {ex.Message}");
            return false;
        }
    }

    private string? Username(string profileId)
    {
        try
        {
            return saves.GetProfile(new MongoId(profileId))?.ProfileInfo?.Username;
        }
        catch
        {
            return null;
        }
    }
}
