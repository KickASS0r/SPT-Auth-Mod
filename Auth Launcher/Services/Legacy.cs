namespace SptAuth.Services;

/// <summary>
/// One-time takeover of the files SPT Echo left behind, so renaming the launcher to SPT AUTH loses nothing.
/// Settings and the local profile lock are copied (the old files stay for SPT Echo); the backup folder is
/// moved because both launchers would otherwise keep separate, diverging histories.
/// </summary>
public static class Legacy
{
    /// <summary>Settings files of earlier versions, newest first.</summary>
    public static readonly string[] SettingsFiles = ["SptLiveLauncher.Plus.json", "SptLiveLauncher.json"];

    const string AccessFile = "SptLiveLauncher.Plus.access.json";
    const string BackupFolder = "LivePlusBackups";

    static readonly HashSet<string> Checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Copies the profile lock of SPT Echo when SPT AUTH has none yet.</summary>
    public static void CopyAccess(string target)
    {
        try
        {
            string old = Path.Combine(Settings.BaseDir, AccessFile);
            if (!File.Exists(target) && File.Exists(old)) File.Copy(old, target);
        }
        catch { /* the lock store reports itself as damaged if it cannot be read */ }
    }

    /// <summary>Moves the backup folder of SPT Echo to the SPT AUTH name, once per runtime and only if the new one is missing.</summary>
    public static void MoveBackups(string runtime, string target)
    {
        lock (Checked)
        {
            if (!Checked.Add(runtime)) return;
            try
            {
                string old = Path.Combine(runtime, "user", BackupFolder);
                if (!Directory.Exists(target) && Directory.Exists(old)) Directory.Move(old, target);
            }
            catch { /* old backups stay where they are and remain usable by hand */ }
        }
    }
}
