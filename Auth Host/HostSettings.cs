using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SptAuth.Host;

/// <summary>Settings of SPT AUTH Host, stored next to the exe in SptAuthHost.json.</summary>
public sealed class HostSettings
{
    /// <summary>Path to SPT.Server.exe, absolute or relative to the host folder.</summary>
    public string ServerExe { get; set; } = "SPT.Server.exe";

    /// <summary>"en" / "de" / "ru" / "zh". Empty: the language of the SPT AUTH launcher next to it, else Windows.</summary>
    public string? Language { get; set; }

    /// <summary>"teal" / "classic" / "midnight". Empty: the theme of the SPT AUTH launcher next to it.</summary>
    public string? Theme { get; set; }

    /// <summary>Start the server as soon as the window opens.</summary>
    public bool StartOnOpen { get; set; }

    /// <summary>Start the server again after a crash (at most 3 times in 10 minutes).</summary>
    public bool RestartAfterCrash { get; set; }

    /// <summary>Closing the window while the server runs keeps both running in the notification area.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Restart the server once a day at <see cref="DailyRestartTime"/>, after a warning to the players.</summary>
    public bool DailyRestart { get; set; }

    /// <summary>Local time "HH:mm" of the daily restart.</summary>
    public string DailyRestartTime { get; set; } = "05:00";

    /// <summary>Minutes before the daily restart when the players get the first message.</summary>
    public int RestartWarnMinutes { get; set; } = 5;

    /// <summary>Show a desktop message when the server crashes or restarts on its own.</summary>
    public bool Notifications { get; set; } = true;

    /// <summary>Look for newer releases on GitHub when the host opens and then once a day. Only looks: nothing is downloaded without a click.</summary>
    public bool CheckUpdates { get; set; } = true;

    /// <summary>False in files written up to 1.12.0, where the search was off unless chosen: <see cref="Load"/> turns it on once.</summary>
    public bool UpdatesOnByDefault { get; set; }

    /// <summary>Compare the mods with the Forge when the host opens and then once a day. Null until the first check by hand: the Forge sees the list of mods.</summary>
    public bool? CheckModUpdates { get; set; }

    /// <summary>Fika headless clients (SPT 4.1): which game folder runs which headless profile.</summary>
    public List<HeadlessSetting> Headless { get; set; } = [];

    /// <summary>Start the headless clients marked "with server" once the server is ready, stop them with it.</summary>
    public bool HeadlessWithServer { get; set; } = true;

    /// <summary>Start a headless client again when it ends (Fika ends it after a number of raids, or it crashed).</summary>
    public bool HeadlessRestart { get; set; } = true;

    /// <summary>Folder for the backup archives. Empty: SptAuth-Backups in the SPT folder.</summary>
    public string? BackupFolder { get; set; }

    /// <summary>Also put BepInEx/plugins and patchers into the backup.</summary>
    public bool BackupClientMods { get; set; }

    /// <summary>One automatic backup per day at <see cref="BackupTime"/> ("HH:mm", local), the newest <see cref="BackupKeep"/> stay.</summary>
    public bool BackupDaily { get; set; }
    public string BackupTime { get; set; } = "04:30";
    public int BackupKeep { get; set; } = 7;
    public DateTime? BackupLastAuto { get; set; }

    /// <summary>Performance monitor at the left of the console, opened with a click on the server state.</summary>
    public bool ShowMonitor { get; set; }

    /// <summary>Lines kept in the console view.</summary>
    public int MaxLines { get; set; } = 20000;

    public List<string> History { get; set; } = [];

    /// <summary>Address of the last invitation, offered again for the next one.</summary>
    public string? InviteAddress { get; set; }

    /// <summary>Number of the newest security notice that was on screen; empty before the first start with notices.</summary>
    public long? SecuritySeen { get; set; }

    /// <summary>The hint about invitations for an existing server was written to the console once.</summary>
    public bool InvitationHintShown { get; set; }

    public static string BaseDir => AppContext.BaseDirectory;
    private static string FilePath => Path.Combine(BaseDir, "SptAuthHost.json");
    public static string ServerLogPath => Path.Combine(BaseDir, "SptAuthHost-server.log");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ServerExePath => Path.GetFullPath(Path.IsPathRooted(ServerExe) ? ServerExe : Path.Combine(BaseDir, ServerExe));

    /// <summary>Copy of a file that could not be read completely, made by the last <see cref="Load"/>; null when all was fine.</summary>
    [JsonIgnore]
    public string? Unreadable { get; private set; }

    /// <summary>The file, or its copy, could not be made safe: nothing is saved until the next start, so that it stays as it is.</summary>
    [JsonIgnore]
    public bool Locked { get; private set; }

    /// <summary>Names of the values that <see cref="Load"/> could not read. A name goes once the value differs from its default at a save: it was chosen anew then, also when it returns to the default.</summary>
    private HashSet<string> _lost = [];

    /// <summary>
    /// Each value on its own: one that was written wrong by hand gets its default and does not cost the others.
    /// The next save replaces the file, so it is kept as a copy then. A null just means the default.
    /// </summary>
    public static HostSettings Load()
    {
        var settings = new HostSettings();
        bool readable = true;
        try
        {
            if (!File.Exists(FilePath)) return settings;
            using var file = JsonDocument.Parse(ReadPatiently(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var value in file.RootElement.EnumerateObject())
            {
                if (value.Value.ValueKind == JsonValueKind.Null || typeof(HostSettings).GetProperty(value.Name) is not { SetMethod.IsPublic: true } property) continue;
                try
                {
                    if (property.Name == nameof(Headless)) settings.Headless = [.. value.Value.EnumerateArray().Select(ReadHeadless).OfType<HeadlessSetting>()];
                    else property.SetValue(settings, value.Value.Deserialize(property.PropertyType));
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { readable = false; settings._lost.Add(property.Name); }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { readable = false; settings.LoseAll(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.Locked = true;
            settings.LoseAll();
            return settings;
        }
        settings.History.RemoveAll(line => line is null);
        // the "off" of the update search in files up to 1.12.0 was the default, not a choice
        if (!settings.UpdatesOnByDefault) settings.CheckUpdates = true;
        if (!readable)
            try
            {
                var copy = FilePath + ".broken";
                File.Copy(FilePath, copy, true);
                settings.Unreadable = copy;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { settings.Locked = true; }
        return settings;
    }

    private void LoseAll() => _lost = [.. typeof(HostSettings).GetProperties().Select(p => p.Name)];

    /// <summary>A virus scanner may hold the file for a moment.</summary>
    private static string ReadPatiently()
    {
        for (int attempt = 1; ; attempt++)
            try { return File.ReadAllText(FilePath); }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }

    private static HeadlessSetting? ReadHeadless(JsonElement client)
    {
        if (client.ValueKind == JsonValueKind.Null) return null;
        string? Value(string name) => client.TryGetProperty(name, out var value) ? value.GetString() : null;
        return Value(nameof(HeadlessSetting.ProfileId)) is { } profile && Value(nameof(HeadlessSetting.Folder)) is { } folder
            ? new() { ProfileId = profile, Folder = folder, AutoStart = !client.TryGetProperty(nameof(HeadlessSetting.AutoStart), out var start) || start.ValueKind != JsonValueKind.False } : null;
    }

    /// <summary>Takes over the file after a restore; where the backups are kept stays as it is, unless it could not be read before and was not chosen anew since.</summary>
    /// <param name="all">The file is the one from before a restore that was taken back: what is in memory may come from that restore.</param>
    public void Reload(bool all = false)
    {
        var fresh = Load();
        if (fresh.Locked)
        {
            Locked = true; // the restored file counts from the next start on
            return;
        }
        FindChosen();
        foreach (var property in typeof(HostSettings).GetProperties())
        {
            if (!property.CanWrite || property.GetMethod is not { IsStatic: false }) continue;
            bool stays = !all && (property.Name.StartsWith("Backup", StringComparison.Ordinal) || property.Name == nameof(ServerExe));
            if (!stays || _lost.Contains(property.Name)) property.SetValue(this, property.GetValue(fresh));
            else fresh._lost.Remove(property.Name); // this one was not taken from the file
        }
        _lost = fresh._lost;
        Save();
    }

    private void FindChosen()
    {
        if (_lost.Count == 0) return;
        var defaults = new HostSettings();
        _lost.RemoveWhere(name => typeof(HostSettings).GetProperty(name) is { } property && !Equals(property.GetValue(this), property.GetValue(defaults)));
    }

    public void Save()
    {
        FindChosen();
        if (Locked) return;
        try
        {
            UpdatesOnByDefault = true; // from here on the file holds the user's own choice
            if (History.Count > 100) History.RemoveRange(0, History.Count - 100);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
            File.Move(temporary, FilePath, true);
        }
        catch
        {
            // settings are not critical
        }
    }

    /// <summary>Language and theme of the SPT AUTH launcher (SptAuth.json in the same folder), if there is one.</summary>
    private static (string? Language, string? Theme) Launcher()
    {
        try
        {
            var path = Path.Combine(BaseDir, "SptAuth.json");
            if (!File.Exists(path)) return (null, null);
            var node = JsonNode.Parse(File.ReadAllText(path));
            return ((string?)node?["Language"], (string?)node?["Theme"]);
        }
        catch
        {
            return (null, null);
        }
    }

    public string EffectiveLanguage
    {
        get
        {
            foreach (var code in new[] { Language, Launcher().Language, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName })
                if (code is "en" or "de" or "ru" or "zh") return code;
            return "en";
        }
    }

    public string EffectiveTheme => Theme is { Length: > 0 } theme ? theme : Launcher().Theme ?? "teal";
}

/// <summary>One Fika headless client: its profile and the game folder it runs from.</summary>
public sealed class HeadlessSetting
{
    public string ProfileId { get; set; } = "";

    /// <summary>Game folder with EscapeFromTarkov.exe, FikaHeadlessManager.exe and HeadlessConfig.json.</summary>
    public string Folder { get; set; } = "";

    /// <summary>Started with the server (see <see cref="HostSettings.HeadlessWithServer"/>).</summary>
    public bool AutoStart { get; set; } = true;
}
