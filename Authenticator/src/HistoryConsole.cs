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
public sealed class ProfileHistoryConsoleCommandProvider(ProfileHistory history, SaveServer saves)
{
    public string[] ConsoleCommandHelp() =>
    [
        "history|<profile> [all] [--json]|Stored copies of a profile (newest 15, \"all\" lists every copy)",
        "snapshot|<profile|all>|Store a copy of a profile now",
        "rollback|<profile> <copy>|Put a stored copy back (player must be offline; the current state is stored first)",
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
        "active" => "the player is online; try again a few minutes after they closed the game",
        "no-snapshot" => "no such copy for this profile",
        "broken-snapshot" => "the copy does not load, nothing was changed",
        _ => "failed, see the server log",
    };
}
