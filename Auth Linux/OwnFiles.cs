using System.Runtime.InteropServices;

namespace SptAuth.Linux;

/// <summary>
/// Profiles, accounts and keys are only for the service user. systemd gives the service such a mask (UMask in
/// sptauth.service), a command that is started by hand gets that of the terminal and has to set it itself.
/// </summary>
public static class OwnFiles
{
    private const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    [DllImport("libc", EntryPoint = "umask")]
    private static extern uint SetMask(uint mask);

    /// <summary>What this program writes from now on can only be opened by its own user.</summary>
    public static void Mask()
    {
        if (!OperatingSystem.IsWindows()) SetMask(0x3F); // 077
    }

    /// <summary>
    /// Closes what earlier versions left open for other users of the computer after a restore, an import or "network".
    /// Returns a note for the log when something was open or cannot be closed.
    /// </summary>
    public static string? Close(string runtime)
    {
        if (OperatingSystem.IsWindows()) return null;
        var user = Path.Combine(runtime, "user");
        string[] paths =
        [
            Path.Combine(user, "profiles"), Path.Combine(user, "profileData"), Path.Combine(user, "credentials"), Path.Combine(user, "certs"),
            Path.Combine(user, "mods", "Authenticator", "data"),
            Path.Combine(user, "mods", "fika-server", "assets", "configs", "fika.jsonc"),
        ];
        var closed = new List<string>();
        var open = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) continue;
                var mode = File.GetUnixFileMode(path);
                if ((mode & Others) == 0) continue;
                File.SetUnixFileMode(path, mode & ~Others);
                closed.Add(Path.GetRelativePath(user, path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { open.Add($"{path} may be readable for other users of this computer: {ex.Message}"); }
        }
        if (closed.Count > 0) open.Add("Closed for other users of this computer: " + string.Join(", ", closed));
        return open.Count > 0 ? string.Join("\n", open) : null;
    }
}
