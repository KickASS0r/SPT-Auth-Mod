using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SPTarkov.DI.Annotations;

namespace Authenticator;

public sealed record Account(string ProfileId, string Username, string? PasswordHash, bool Disabled);

/// <summary>Account row for the admin page; never carries the password hash.</summary>
public sealed record AccountInfo(
    string ProfileId,
    string Username,
    bool HasPassword,
    bool Disabled,
    DateTime CreatedUtc,
    DateTime? PasswordChangedUtc,
    DateTime? SetupCodeExpiresUtc,
    DateTime? LastSignInUtc);

public sealed record AuditEntry(long Id, DateTime TimeUtc, string Event, string? Username, string? Ip, string? Detail);

public sealed record StoredSession(string TokenHash, string ProfileId, string Ip, DateTime CreatedUtc, DateTime LastSeenUtc);

/// <summary>Long-lived token for an unattended client (e.g. a headless game client); only valid from its listed addresses.</summary>
public sealed record StoredServiceToken(string TokenHash, string ProfileId, string Label, string AllowedIps, DateTime CreatedUtc, DateTime? LastUsedUtc);

/// <summary>
/// SQLite database in user/mods/Authenticator/data. One connection, every call under one lock:
/// the load is a handful of logins and one session write per minute and player.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class AuthStore
{
    private const int SchemaVersion = 1;
    private readonly object _lock = new();
    private readonly AuthSettings _settings;
    private SqliteConnection? _connection;

    public AuthStore(AuthSettings settings)
    {
        _settings = settings;
    }

    private SqliteConnection Db
    {
        get
        {
            if (_connection is not null)
            {
                return _connection;
            }
            NativeSqlite.Init(_settings.Paths.ModDirectory);
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _settings.Paths.Database,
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
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS accounts(
                profile_id TEXT PRIMARY KEY,
                username TEXT NOT NULL,
                password_hash TEXT NULL,
                disabled INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                password_changed_utc TEXT NULL);
            CREATE TABLE IF NOT EXISTS sessions(
                token_hash TEXT PRIMARY KEY,
                profile_id TEXT NOT NULL REFERENCES accounts(profile_id) ON DELETE CASCADE,
                ip TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                last_seen_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS setup_codes(
                code_hash TEXT PRIMARY KEY,
                profile_id TEXT NOT NULL REFERENCES accounts(profile_id) ON DELETE CASCADE,
                created_utc TEXT NOT NULL,
                expires_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                time_utc TEXT NOT NULL,
                event TEXT NOT NULL,
                profile_id TEXT NULL,
                username TEXT NULL,
                ip TEXT NULL,
                detail TEXT NULL);
            CREATE TABLE IF NOT EXISTS service_tokens(
                token_hash TEXT PRIMARY KEY,
                profile_id TEXT NOT NULL REFERENCES accounts(profile_id) ON DELETE CASCADE,
                label TEXT NOT NULL,
                allowed_ips TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                last_used_utc TEXT NULL);
            CREATE TABLE IF NOT EXISTS invitations(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                code_hash TEXT NOT NULL UNIQUE,
                note TEXT NULL,
                created_utc TEXT NOT NULL,
                expires_utc TEXT NOT NULL,
                used_utc TEXT NULL,
                profile_id TEXT NULL,
                revoked_utc TEXT NULL);
            CREATE INDEX IF NOT EXISTS ix_sessions_profile ON sessions(profile_id);
            CREATE INDEX IF NOT EXISTS ix_codes_profile ON setup_codes(profile_id);
            CREATE INDEX IF NOT EXISTS ix_audit_profile ON audit(profile_id, event);
            """);
        Execute(connection, "INSERT OR IGNORE INTO meta(key, value) VALUES('schema_version', $v)", ("$v", SchemaVersion.ToString(CultureInfo.InvariantCulture)));
    }

    // ---------- accounts ----------

    /// <param name="read">
    /// Reads id and user name of all profiles. Called under the lock: a registration adds the profile first and its
    /// account afterwards, so an account seen here always has its profile in the list and is never taken for a stale one.
    /// </param>
    /// <returns>Accounts that were dropped because their profile is gone; their sessions and tokens must end too.</returns>
    public List<string> SyncAccounts(Func<IReadOnlyDictionary<string, string>> read)
    {
        lock (_lock)
        {
            var profiles = read();
            var db = Db;
            using var tx = db.BeginTransaction();
            foreach (var (profileId, username) in profiles)
            {
                Execute(db, """
                    INSERT INTO accounts(profile_id, username, created_utc) VALUES($id, $user, $now)
                    ON CONFLICT(profile_id) DO UPDATE SET username = excluded.username
                    """, ("$id", profileId), ("$user", username), ("$now", Now()));
            }
            // profiles deleted outside the mod: drop their accounts (sessions and codes cascade)
            var gone = ReadStrings(db, "SELECT profile_id FROM accounts").Where(id => !profiles.ContainsKey(id)).ToList();
            foreach (var stale in gone)
            {
                Execute(db, "DELETE FROM accounts WHERE profile_id = $id", ("$id", stale));
            }
            tx.Commit();
            return gone;
        }
    }

    public Account? GetAccount(string profileId)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT profile_id, username, password_hash, disabled FROM accounts WHERE profile_id = $id", ("$id", profileId));
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAccount(reader) : null;
        }
    }

    public List<Account> GetAccounts()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT profile_id, username, password_hash, disabled FROM accounts ORDER BY username");
            using var reader = cmd.ExecuteReader();
            var result = new List<Account>();
            while (reader.Read())
            {
                result.Add(ReadAccount(reader));
            }
            return result;
        }
    }

    public void UpsertAccount(string profileId, string username)
    {
        lock (_lock)
        {
            Execute(Db, """
                INSERT INTO accounts(profile_id, username, created_utc) VALUES($id, $user, $now)
                ON CONFLICT(profile_id) DO UPDATE SET username = excluded.username
                """, ("$id", profileId), ("$user", username), ("$now", Now()));
        }
    }

    public void SetPassword(string profileId, string passwordHash)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE accounts SET password_hash = $hash, password_changed_utc = $now WHERE profile_id = $id",
                ("$hash", passwordHash), ("$now", Now()), ("$id", profileId));
            // a password replaces any pending setup code
            Execute(Db, "DELETE FROM setup_codes WHERE profile_id = $id", ("$id", profileId));
        }
    }

    /// <summary>
    /// Replaces a password hash only while it is still the one that was checked. With <paramref name="newPassword"/>
    /// false it is the same password with newer hash settings, and pending setup codes stay valid.
    /// </summary>
    public bool TryReplacePassword(string profileId, string checkedHash, string passwordHash, bool newPassword)
    {
        lock (_lock)
        {
            using (var cmd = Command(Db, "UPDATE accounts SET password_hash = $hash WHERE profile_id = $id AND password_hash = $old AND disabled = 0",
                ("$hash", passwordHash), ("$id", profileId), ("$old", checkedHash)))
            {
                if (cmd.ExecuteNonQuery() != 1)
                {
                    return false;
                }
            }
            if (newPassword)
            {
                Execute(Db, "UPDATE accounts SET password_changed_utc = $now WHERE profile_id = $id", ("$now", Now()), ("$id", profileId));
                Execute(Db, "DELETE FROM setup_codes WHERE profile_id = $id", ("$id", profileId));
            }
            return true;
        }
    }

    /// <summary>Addresses this account has signed in from successfully since its password was last changed: who used the old one is a stranger now.</summary>
    public List<string> SignInAddresses(string profileId)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, """
                SELECT DISTINCT ip FROM audit WHERE profile_id = $id AND ip IS NOT NULL
                    AND event IN ('login', 'register', 'password_setup', 'password_reset', 'password_changed')
                    AND id >= COALESCE((SELECT MAX(id) FROM audit WHERE profile_id = $id AND event IN ('password_reset', 'password_changed')), 0)
                """, ("$id", profileId));
            using var reader = cmd.ExecuteReader();
            var result = new List<string>();
            while (reader.Read())
            {
                result.Add(reader.GetString(0));
            }
            return result;
        }
    }

    public List<AccountInfo> GetAccountInfos()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, """
                SELECT a.profile_id, a.username, a.password_hash IS NOT NULL, a.disabled, a.created_utc, a.password_changed_utc,
                       (SELECT MAX(c.expires_utc) FROM setup_codes c WHERE c.profile_id = a.profile_id),
                       (SELECT MAX(l.time_utc) FROM audit l WHERE l.profile_id = a.profile_id
                            AND l.event IN ('login', 'register', 'password_setup', 'password_reset'))
                FROM accounts a ORDER BY a.username COLLATE NOCASE
                """);
            using var reader = cmd.ExecuteReader();
            var result = new List<AccountInfo>();
            var now = DateTime.UtcNow;
            while (reader.Read())
            {
                DateTime? codeExpires = reader.IsDBNull(6) ? null : Parse(reader.GetString(6));
                result.Add(new AccountInfo(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt64(2) != 0,
                    reader.GetInt64(3) != 0,
                    Parse(reader.GetString(4)),
                    reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                    codeExpires > now ? codeExpires : null,
                    reader.IsDBNull(7) ? null : Parse(reader.GetString(7))));
            }
            return result;
        }
    }

    public void SetDisabled(string profileId, bool disabled)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE accounts SET disabled = $d WHERE profile_id = $id", ("$d", disabled ? 1 : 0), ("$id", profileId));
        }
    }

    public void DeleteAccount(string profileId)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM accounts WHERE profile_id = $id", ("$id", profileId));
        }
    }

    // ---------- sessions ----------

    public List<StoredSession> LoadSessions()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT token_hash, profile_id, ip, created_utc, last_seen_utc FROM sessions");
            using var reader = cmd.ExecuteReader();
            var result = new List<StoredSession>();
            while (reader.Read())
            {
                result.Add(new StoredSession(reader.GetString(0), reader.GetString(1), reader.GetString(2), Parse(reader.GetString(3)), Parse(reader.GetString(4))));
            }
            return result;
        }
    }

    public void InsertSession(StoredSession session)
    {
        lock (_lock)
        {
            Execute(Db, "INSERT INTO sessions(token_hash, profile_id, ip, created_utc, last_seen_utc) VALUES($h, $id, $ip, $c, $l)",
                ("$h", session.TokenHash), ("$id", session.ProfileId), ("$ip", session.Ip), ("$c", Format(session.CreatedUtc)), ("$l", Format(session.LastSeenUtc)));
        }
    }

    public void TouchSession(string tokenHash, DateTime lastSeenUtc)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE sessions SET last_seen_utc = $l WHERE token_hash = $h", ("$l", Format(lastSeenUtc)), ("$h", tokenHash));
        }
    }

    public void DeleteSession(string tokenHash)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM sessions WHERE token_hash = $h", ("$h", tokenHash));
        }
    }

    public void DeleteSessionsOf(string profileId, string? exceptTokenHash)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM sessions WHERE profile_id = $id AND token_hash IS NOT $keep", ("$id", profileId), ("$keep", (object?)exceptTokenHash ?? DBNull.Value));
        }
    }

    // ---------- setup codes ----------

    // ---------- service tokens ----------

    public List<StoredServiceToken> LoadServiceTokens()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT token_hash, profile_id, label, allowed_ips, created_utc, last_used_utc FROM service_tokens ORDER BY created_utc");
            using var reader = cmd.ExecuteReader();
            var result = new List<StoredServiceToken>();
            while (reader.Read())
            {
                result.Add(new StoredServiceToken(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    Parse(reader.GetString(4)), reader.IsDBNull(5) ? null : Parse(reader.GetString(5))));
            }
            return result;
        }
    }

    public void InsertServiceToken(StoredServiceToken token)
    {
        lock (_lock)
        {
            Execute(Db, "INSERT INTO service_tokens(token_hash, profile_id, label, allowed_ips, created_utc) VALUES($h, $id, $l, $ips, $c)",
                ("$h", token.TokenHash), ("$id", token.ProfileId), ("$l", token.Label), ("$ips", token.AllowedIps), ("$c", Format(token.CreatedUtc)));
        }
    }

    public void TouchServiceToken(string tokenHash, DateTime usedUtc)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE service_tokens SET last_used_utc = $u WHERE token_hash = $h", ("$u", Format(usedUtc)), ("$h", tokenHash));
        }
    }

    public void DeleteServiceToken(string tokenHash)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM service_tokens WHERE token_hash = $h", ("$h", tokenHash));
        }
    }

    public void DeleteServiceTokensOf(string profileId)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM service_tokens WHERE profile_id = $id", ("$id", profileId));
        }
    }

    public void ReplaceSetupCode(string profileId, string codeHash, DateTime expiresUtc)
    {
        lock (_lock)
        {
            Execute(Db, "DELETE FROM setup_codes WHERE profile_id = $id", ("$id", profileId));
            Execute(Db, "INSERT INTO setup_codes(code_hash, profile_id, created_utc, expires_utc) VALUES($h, $id, $now, $exp)",
                ("$h", codeHash), ("$id", profileId), ("$now", Now()), ("$exp", Format(expiresUtc)));
        }
    }

    public bool HasValidSetupCode(string profileId)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT expires_utc FROM setup_codes WHERE profile_id = $id", ("$id", profileId));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (Parse(reader.GetString(0)) > DateTime.UtcNow)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Uses up a setup code; true only for a matching, unexpired code of exactly this profile.</summary>
    public bool TryConsumeSetupCode(string profileId, string codeHash)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT expires_utc FROM setup_codes WHERE code_hash = $h AND profile_id = $id", ("$h", codeHash), ("$id", profileId));
            var expires = cmd.ExecuteScalar() as string;
            Execute(Db, "DELETE FROM setup_codes WHERE code_hash = $h AND profile_id = $id", ("$h", codeHash), ("$id", profileId));
            return expires is not null && Parse(expires) > DateTime.UtcNow;
        }
    }

    // ---------- invitations ----------

    public long AddInvitation(string codeHash, string? note, DateTime expiresUtc)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "INSERT INTO invitations(code_hash, note, created_utc, expires_utc) VALUES($h, $n, $now, $exp) RETURNING id",
                ("$h", codeHash), ("$n", (object?)note ?? DBNull.Value), ("$now", Now()), ("$exp", Format(expiresUtc)));
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Newest first.</summary>
    public List<StoredInvitation> GetInvitations(int limit)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT id, note, created_utc, expires_utc, used_utc, profile_id, revoked_utc FROM invitations ORDER BY id DESC LIMIT $n", ("$n", limit));
            using var reader = cmd.ExecuteReader();
            var result = new List<StoredInvitation>();
            while (reader.Read())
            {
                result.Add(new StoredInvitation(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), Parse(reader.GetString(2)), Parse(reader.GetString(3)),
                    reader.IsDBNull(4) ? null : Parse(reader.GetString(4)), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : Parse(reader.GetString(6))));
            }
            return result;
        }
    }

    /// <summary>
    /// Takes an open invitation in one step, so of two requests with the same code only one gets it. Null when it is
    /// unknown, expired, used or revoked. Times are stored in one fixed format, so they compare as text.
    /// </summary>
    public long? ReserveInvitation(string codeHash)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, """
                UPDATE invitations SET used_utc = $now
                WHERE code_hash = $h AND used_utc IS NULL AND revoked_utc IS NULL AND expires_utc > $now RETURNING id
                """, ("$h", codeHash), ("$now", Now()));
            return cmd.ExecuteScalar() as long?;
        }
    }

    /// <summary>The registration failed: the invitation works again (unless it was revoked meanwhile).</summary>
    public void ReleaseInvitation(long id)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE invitations SET used_utc = NULL WHERE id = $id AND profile_id IS NULL", ("$id", id));
        }
    }

    public void SetInvitationProfile(long id, string profileId)
    {
        lock (_lock)
        {
            Execute(Db, "UPDATE invitations SET profile_id = $p WHERE id = $id", ("$p", profileId), ("$id", id));
        }
    }

    public bool RevokeInvitation(long id)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "UPDATE invitations SET revoked_utc = $now WHERE id = $id AND profile_id IS NULL AND revoked_utc IS NULL", ("$now", Now()), ("$id", id));
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    // ---------- audit ----------

    /// <summary>The number of the new entry.</summary>
    public long Audit(string eventName, string? profileId, string? username, string? ip, string? detail = null)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "INSERT INTO audit(time_utc, event, profile_id, username, ip, detail) VALUES($t, $e, $id, $u, $ip, $d) RETURNING id",
                ("$t", Now()), ("$e", eventName), ("$id", (object?)profileId ?? DBNull.Value), ("$u", (object?)username ?? DBNull.Value),
                ("$ip", (object?)ip ?? DBNull.Value), ("$d", (object?)detail ?? DBNull.Value));
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public long LastAuditId()
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT COALESCE(MAX(id), 0) FROM audit");
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>The newest entries of these kinds, oldest first. A name without an account is left out, and so are password resets for one: anybody can cause those.</summary>
    public List<SecurityNotice> GetNotices(string[] events, int limit)
    {
        lock (_lock)
        {
            var parameters = events.Select((e, i) => ("$e" + i, (object)e)).Append(("$n", limit)).ToArray();
            using var cmd = Command(Db, $"SELECT id, event, profile_id, username, ip, time_utc, detail FROM audit WHERE event IN ({string.Join(", ", events.Select((_, i) => "$e" + i))}) AND NOT (event = 'reset_requested' AND profile_id IS NULL) ORDER BY id DESC LIMIT $n", parameters);
            using var reader = cmd.ExecuteReader();
            var result = new List<SecurityNotice>();
            while (reader.Read())
            {
                string? profileId = reader.IsDBNull(2) ? null : reader.GetString(2);
                result.Add(new SecurityNotice(reader.GetInt64(0), reader.GetString(1), profileId, profileId is null || reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), Parse(reader.GetString(5)), reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
            result.Reverse();
            return result;
        }
    }

    public List<AuditEntry> GetAudit(int limit)
    {
        lock (_lock)
        {
            using var cmd = Command(Db, "SELECT id, time_utc, event, username, ip, detail FROM audit ORDER BY id DESC LIMIT $n", ("$n", limit));
            using var reader = cmd.ExecuteReader();
            var result = new List<AuditEntry>();
            while (reader.Read())
            {
                result.Add(new AuditEntry(reader.GetInt64(0), Parse(reader.GetString(1)), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
            return result;
        }
    }

    // ---------- helpers ----------

    private static Account ReadAccount(SqliteDataReader reader)
    {
        return new Account(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3) != 0);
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

    private static List<string> ReadStrings(SqliteConnection db, string sql)
    {
        using var cmd = Command(db, sql);
        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    private static string Now() => Format(DateTime.UtcNow);
    private static string Format(DateTime utc) => utc.ToString("O", CultureInfo.InvariantCulture);
    private static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

/// <summary>
/// The SPT mod loader loads every top-level .dll of a mod folder as a .NET assembly, so the native SQLite
/// library must live in runtimes/&lt;rid&gt;/native and is resolved from there explicitly.
/// </summary>
internal static class NativeSqlite
{
    private static int _initialised;

    public static void Init(string modDirectory)
    {
        if (Interlocked.Exchange(ref _initialised, 1) != 0)
        {
            return;
        }

        string rid = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
        string file = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : "libe_sqlite3.so";
        string path = Path.Combine(modDirectory, "runtimes", rid, "native", file);

        NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly, (name, _, _) =>
            name.Contains("e_sqlite3", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? NativeLibrary.Load(path) : IntPtr.Zero);
        SQLitePCL.Batteries_V2.Init();
    }
}
