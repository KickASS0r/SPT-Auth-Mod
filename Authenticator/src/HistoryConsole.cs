using System.Globalization;
using System.Text;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Servers;

namespace Authenticator;

/// <summary>
/// Console commands for the profile history. Found by SptAuth.Server (SPT AUTH Host / server console) by convention, without
/// a reference between the mods: an injectable whose type name ends with "ConsoleCommandProvider" and that has
/// <c>string[] ConsoleCommandHelp()</c> ("name|arguments|help" per line) and <c>Task&lt;string?&gt; RunConsoleCommand(string name, string args)</c>
/// (reply text, or null when the command is not its own).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ProfileHistoryConsoleCommandProvider(ProfileHistory history, ProfileUploads uploads, AdminService admin, SaveServer saves)
{
    public string[] ConsoleCommandHelp() =>
    [
        "history|<profile> [all] [--json]|Stored copies of a profile (newest 15, \"all\" lists every copy)",
        "snapshot|<profile|all>|Store a copy of a profile now",
        "rollback|<profile> <copy>|Put a stored copy back (player must be offline; the current state is stored first)",
        "uploads|[on|off] [approval on|off] [--json]|Uploaded profiles that wait for you; off = players can neither download nor upload their profile",
        "approveupload|<profile> <#number>|Put the uploaded profile of a player in place (waits until they are offline); number as shown by \"uploads\"",
        "rejectupload|<profile> <#number>|Refuse the uploaded profile of a player",
        "importprofile|<file>|Put a profile file on this PC in place, also of a new player",
    ];

    public async Task<string?> RunConsoleCommand(string name, string args)
    {
        switch (name.ToLowerInvariant())
        {
            case "history":
                return History(args);
            case "snapshot":
                return await Snapshot(args);
            case "rollback":
                return await Rollback(args);
            case "uploads":
                return Uploads(args);
            case "approveupload":
                return await Decide(args.Trim(), approve: true);
            case "rejectupload":
                return await Decide(args.Trim(), approve: false);
            case "importprofile":
                return await Import(args.Trim().Trim('"'));
            default:
                return null;
        }
    }

    private string History(string args)
    {
        var all = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // --json: one machine-readable line for SPT AUTH Host ("@json history {...}")
        bool json = all.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        var parts = all.Where(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (parts.Length == 0)
        {
            return "Usage: history <profile> [all] [--json]";
        }
        if (Find(parts[0]) is not { } id)
        {
            return json ? "@json history " + JsonSerializer.Serialize(new { profile = parts[0], error = "no-profile", copies = Array.Empty<object>() }) : NotFound(parts[0]);
        }
        var list = history.List(id, parts.Length > 1 && parts[1].Equals("all", StringComparison.OrdinalIgnoreCase) ? 1000 : 15);
        if (json)
        {
            return "@json history " + JsonSerializer.Serialize(new
            {
                profile = id,
                enabled = history.Enabled,
                copies = list.Select(s => new
                {
                    id = s.Id,
                    time = s.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    reason = s.Reason,
                    level = s.Level,
                    items = s.Items,
                    roubles = s.Roubles,
                    by = s.By,
                }),
            });
        }
        if (list.Count == 0)
        {
            return history.Enabled ? $"No copies of {id} yet." : "Profile history is switched off (config.json: ProfileHistory.Enabled).";
        }
        var text = new StringBuilder($"Copies of {list[0].Nickname ?? id} ({id}), newest first:");
        text.Append("\n  copy    time                 reason           level  items  roubles");
        foreach (var s in list)
        {
            text.Append('\n').Append(string.Format(CultureInfo.InvariantCulture, "  #{0,-6} {1:yyyy-MM-dd HH:mm:ss}  {2,-15}  {3,5}  {4,5}  {5,9:N0}{6}",
                s.Id, s.TimeUtc.ToLocalTime(), s.Reason, s.Level?.ToString(CultureInfo.InvariantCulture) ?? "-", s.Items, s.Roubles,
                s.By is null ? "" : "  " + s.By));
        }
        text.Append("\nrollback <profile> <copy> puts one back.");
        return text.ToString();
    }

    private async Task<string> Snapshot(string args)
    {
        var key = args.Trim();
        if (key.Length == 0)
        {
            return "Usage: snapshot <profile|all>";
        }
        var ids = key.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? saves.GetProfiles().Keys.Select(k => k.ToString()).ToList()
            : Find(key) is { } one ? [one] : [];
        if (ids.Count == 0)
        {
            return NotFound(key);
        }
        var lines = new List<string>();
        foreach (var id in ids)
        {
            var (copy, error) = await history.SnapshotAsync(id, "console");
            lines.Add(copy is { } made ? $"{id}: copy #{made} stored." : $"{id}: not stored ({Explain(error)}).");
        }
        return string.Join("\n", lines);
    }

    private async Task<string> Rollback(string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !long.TryParse(parts[1].TrimStart('#'), out var copy))
        {
            return "Usage: rollback <profile> <copy>   (copy numbers: history <profile>)";
        }
        if (Find(parts[0]) is not { } id)
        {
            return NotFound(parts[0]);
        }
        var (undo, error) = await history.RollbackAsync(id, copy, "console");
        return undo is { } before
            ? $"Profile {id} is back at copy #{copy}. The state before is copy #{before} (rollback {parts[0]} {before} undoes it)."
            : $"No rollback: {Explain(error)}.";
    }

    private string Uploads(string args)
    {
        var words = args.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool json = words.Remove("--json");
        bool? enabled = null, approval = null;
        for (int i = 0; i < words.Count; i++)
        {
            bool forApproval = words[i] == "approval";
            if (forApproval)
            {
                i++;
            }
            if (i >= words.Count || words[i] is not ("on" or "off"))
            {
                return "Usage: uploads [on|off] [approval on|off] [--json]";
            }
            if (forApproval)
            {
                approval = words[i] == "on";
            }
            else
            {
                enabled = words[i] == "on";
            }
        }
        string? problem = enabled is null && approval is null ? null : uploads.SetOptions(enabled, approval, Console);
        var open = uploads.List().Where(u => u.Open).ToList();
        if (json)
        {
            return "@json uploads " + JsonSerializer.Serialize(new
            {
                enabled = uploads.Options.Enabled,
                approval = uploads.Options.RequireApproval,
                error = problem,
                open = open.Select(u =>
                {
                    var now = uploads.Current(u.ProfileId);
                    return new
                    {
                        id = u.Id, profile = u.ProfileId, user = uploads.NameOf(u.ProfileId), state = u.State, note = u.Note,
                        time = u.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                        level = u.Level, items = u.Items, roubles = u.Roubles, unknown = u.UnknownItems,
                        nowLevel = now?.Level, nowItems = now?.Items, nowRoubles = now?.Roubles,
                    };
                }),
            });
        }
        if (problem is not null)
        {
            return $"Not changed: {ProfileUploads.Explain(problem)}.";
        }
        var text = new StringBuilder($"Profile uploads {(uploads.Options.Enabled ? "on" : "off")}, approval {(uploads.Options.RequireApproval ? "on" : "off")}.");
        if (!uploads.Options.Enabled)
        {
            text.Append(" Players can neither download nor upload their profile.");
        }
        if (uploads.Options.Enabled && !history.Enabled)
        {
            text.Append(" No upload is taken while the profile history is switched off.");
        }
        if (open.Count == 0)
        {
            return text.Append(" Nothing is waiting.").ToString();
        }
        foreach (var u in open)
        {
            var now = uploads.Current(u.ProfileId);
            text.Append(CultureInfo.InvariantCulture, $"\n  #{u.Id}  {uploads.NameOf(u.ProfileId)}  {u.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {(u.State == "approved" ? "approved, waits until the player is offline" : "waiting for approval")}");
            text.Append(CultureInfo.InvariantCulture, $"\n    level {now?.Level} -> {u.Level}, items {now?.Items} -> {u.Items}, roubles {now?.Roubles:N0} -> {u.Roubles:N0}");
            if (u.UnknownItems > 0)
            {
                text.Append($"\n    {u.UnknownItems} item(s) this server does not know (a mod is missing here)");
            }
            if (u.Note is not null)
            {
                text.Append($"\n    {ProfileUploads.Explain(u.Note)}");
            }
        }
        return text.Append("\napproveupload <profile> <#number> or rejectupload <profile> <#number>").ToString();
    }

    private const string Console = "console";

    /// <summary>
    /// The number is required: a player can replace an upload at any time, and the decision only counts for the one the
    /// owner has seen.
    /// </summary>
    private async Task<string> Decide(string args, bool approve)
    {
        int split = args.LastIndexOf(' ');
        string key = split < 0 ? "" : args[..split].Trim();
        if (key.Length == 0 || !long.TryParse(args[(split + 1)..].TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return $"Usage: {(approve ? "approveupload" : "rejectupload")} <profile> <#number>   (numbers: uploads)";
        }
        if (Find(key) is not { } id)
        {
            return NotFound(key);
        }
        string name = uploads.NameOf(id);
        if (uploads.OpenOf(id) is not { } open)
        {
            return $"No upload of {name} is waiting.";
        }
        if (open.Id != number)
        {
            return $"Upload #{number} of {name} is no longer waiting, the current one is #{open.Id}. Look at it first (uploads).";
        }
        if (!approve)
        {
            return await uploads.RejectAsync(open.Id, Console) switch
            {
                true => $"Upload of {name} refused.",
                false => $"No upload of {name} is waiting.",
                null => $"The upload of {name} could not be refused, see the server log.",
            };
        }
        if (open.State == "approved")
        {
            return $"The upload of {name} is already approved and waits until the player has closed the game.";
        }
        var (done, error) = await uploads.ApproveAsync(open.Id, Console);
        return done?.State switch
        {
            "applied" => $"The uploaded profile of {name} is in place. The state before is copy {done.Note} (rollback {name} {done.Note?.TrimStart('#')} undoes it).",
            "approved" => $"Approved. The profile of {name} is replaced as soon as the player has closed the game (after a crash a few minutes later).",
            _ => $"Not put in place: {ProfileUploads.Explain(error ?? done?.Note)}.",
        };
    }

    private async Task<string> Import(string path)
    {
        if (path.Length == 0)
        {
            return "Usage: importprofile <file>";
        }
        byte[] json;
        try
        {
            if (new FileInfo(path).Length > 100 * 1024 * 1024)
            {
                return "Not imported: the file is larger than 100 MB.";
            }
            json = await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Not imported: " + ex.Message;
        }
        var (id, created, undo, unknown, error) = await uploads.ImportAsync(json, Console);
        if (error is not null || id is null)
        {
            return $"Not imported: {ProfileUploads.Explain(error)}.";
        }
        admin.Load(); // a new profile gets its account now, so a setup code can be issued
        string name = uploads.NameOf(id);
        string note = unknown > 0 ? $" {unknown} item(s) are unknown to this server (a mod is missing here)." : "";
        return created
            ? $"New profile {name} imported.{note} With password sign-in the player needs a setup code: setupcode {name}"
            : $"Profile of {name} replaced.{note} The state before is copy #{undo} (rollback {name} {undo} undoes it).";
    }

    /// <summary>Profile by id, PMC nickname or account name (case-insensitive); null when none or several match.</summary>
    private string? Find(string key) => Find(saves, key);

    internal static string? Find(SaveServer saves, string key)
    {
        var profiles = saves.GetProfiles();
        foreach (var id in profiles.Keys)
        {
            if (string.Equals(id.ToString(), key, StringComparison.OrdinalIgnoreCase))
            {
                return id.ToString();
            }
        }
        var matches = profiles.Where(p =>
                string.Equals(p.Value.CharacterData?.PmcData?.Info?.Nickname, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Value.ProfileInfo?.Username, key, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key.ToString()).Distinct().ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string NotFound(string key) => $"No single profile \"{key}\" (use the profile id from \"players\").";

    public static string Explain(string? error) => error switch
    {
        "history-off" => "profile history is switched off",
        "no-profile" => "profile not found",
        "in-raid" => "the player is in a raid",
        "active" => "the player's game is running; try again once they closed it (after a crash a few minutes later)",
        "no-snapshot" => "no such copy for this profile",
        "broken-snapshot" => "the copy does not load, nothing was changed",
        _ => "failed, see the server log",
    };
}
