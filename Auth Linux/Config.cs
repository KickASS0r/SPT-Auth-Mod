using System.Globalization;
using System.Text.Json;

namespace SptAuth.Linux;

/// <summary>Settings of the service, /etc/sptauth/config.json (written by root, read by the service user).</summary>
public sealed class Config
{
    public string Runtime { get; set; } = "";
    public string User { get; set; } = "sptauth";
    /// <summary>"HH:mm", empty: no daily restart.</summary>
    public string RestartTime { get; set; } = "";
    public int RestartWarnMinutes { get; set; } = 10;
    /// <summary>"HH:mm", empty: no daily backup.</summary>
    public string BackupTime { get; set; } = "";
    public string BackupFolder { get; set; } = "/var/backups/sptauth";
    public int BackupKeep { get; set; } = 7;
    /// <summary>Looks for a new version of SPT AUTH once a day and names it in the log; installs nothing.</summary>
    public bool CheckUpdates { get; set; } = true;
    public string StateFolder { get; set; } = "/var/lib/sptauth";
    public string Socket { get; set; } = "/run/sptauth/control.sock";

    public static string Path => Environment.GetEnvironmentVariable("SPTAUTH_CONFIG") is { Length: > 0 } path ? path : "/etc/sptauth/config.json";
    public string ServerLog => System.IO.Path.Combine(StateFolder, "server.log");
    public string ServerExe => System.IO.Path.Combine(Runtime, OperatingSystem.IsWindows() ? "SPT.Server.exe" : "SPT.Server.Linux");

    public static Config Load()
    {
        if (!File.Exists(Path)) throw new UserError($"{Path} not found. Run install-linux.sh first.");
        Config config;
        try { config = JsonSerializer.Deserialize<Config>(File.ReadAllText(Path), new JsonSerializerOptions { RespectNullableAnnotations = true }) ?? throw new JsonException("empty file"); }
        catch (JsonException ex) { throw new UserError($"{Path}: {ex.Message}"); }
        if (config.Runtime.Length == 0) throw new UserError($"{Path}: \"Runtime\" is empty.");
        foreach (var time in new[] { config.RestartTime, config.BackupTime })
            if (time.Length > 0 && !TryTime(time, out _)) throw new UserError($"{Path}: \"{time}\" is not a time (HH:mm).");
        return config;
    }

    public void Save()
    {
        var temporary = Path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping /* install-linux.sh looks for the folder and the user as they are */ }) + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.Move(temporary, Path, true);
    }

    public static bool TryTime(string text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);
}

/// <summary>A message for the user, shown without a stack trace.</summary>
public sealed class UserError(string message) : Exception(message);
