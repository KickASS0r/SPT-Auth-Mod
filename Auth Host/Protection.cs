using System.Text;
using System.Text.Json;

namespace SptAuth.Host;

/// <summary>
/// The switch "Enabled" in user/mods/Authenticator/config.json (password sign-in). Only that value is touched, every
/// other setting and comment stays as it is. The server reads the file at its next start.
/// </summary>
public static class Protection
{
    private static readonly JsonReaderOptions Reader = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static string Folder(string runtime) => Path.Combine(runtime, "user", "mods", "Authenticator");
    private static string Config(string runtime) => Path.Combine(Folder(runtime), "config.json");

    public static bool Installed(string runtime) => File.Exists(Path.Combine(Folder(runtime), "Authenticator.dll"));

    /// <summary>A fresh install: no settings and no accounts yet. Existing installations keep what they have.</summary>
    public static bool Undecided(string runtime) =>
        Installed(runtime) && !File.Exists(Config(runtime)) && !File.Exists(Path.Combine(Folder(runtime), "data", "authenticator.db"));

    /// <summary>
    /// True when a running server has to answer with the password protection. A missing Authenticator.dll next to existing accounts
    /// counts too, for example after a virus scanner took it away. Removing the mod means deleting its folder, then nothing is expected.
    /// </summary>
    public static bool Wanted(string runtime) =>
        (Installed(runtime) || File.Exists(Path.Combine(Folder(runtime), "data", "authenticator.db"))) && Read(runtime).Enabled;

    /// <summary>What the mod will do at the next start; Broken: the mod ignores the file and keeps the protection on.</summary>
    public static (bool Enabled, bool Broken) Read(string runtime)
    {
        if (!File.Exists(Config(runtime))) return (true, false);
        try
        {
            return (Find(File.ReadAllBytes(Config(runtime))).Enabled ?? true, false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return (true, true);
        }
    }

    /// <summary>Null when written, else the reason. A broken file is never overwritten.</summary>
    public static string? Write(string runtime, bool enabled)
    {
        var path = Config(runtime);
        var temporary = path + ".tmp";
        try
        {
            byte[] result;
            if (File.Exists(path))
            {
                var old = File.ReadAllBytes(path);
                var found = Find(old);
                string value = enabled ? "true" : "false";
                string text = found.Enabled != null ? value : "\n  \"Enabled\": " + value + (found.Empty ? "\n" : ",");
                result = [.. old[..found.Start], .. Encoding.UTF8.GetBytes(text), .. old[found.End..]];
            }
            else
            {
                // the mod adds its other settings with their defaults on the next start
                result = Encoding.UTF8.GetBytes($"{{\n  \"Enabled\": {(enabled ? "true" : "false")}\n}}\n");
            }
            File.WriteAllBytes(temporary, result);
            File.Move(temporary, path, true);
            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch { /* nothing to clean up */ }
            return ex.Message;
        }
    }

    /// <summary>Byte range of the top-level value (the last one counts), or the place right after the opening brace.</summary>
    private static (bool? Enabled, int Start, int End, bool Empty) Find(byte[] bytes)
    {
        int bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        var json = new Utf8JsonReader(bytes.AsSpan(bom), Reader);
        if (!json.Read() || json.TokenType != JsonTokenType.StartObject) throw new JsonException("config.json is not a JSON object");
        int start = bom + (int)json.BytesConsumed, end = start;
        bool? enabled = null;
        bool empty = true;
        while (json.Read())
        {
            if (json.TokenType != JsonTokenType.PropertyName || json.CurrentDepth != 1) continue;
            empty = false;
            bool match = json.ValueTextEquals("Enabled");
            json.Read();
            if (match)
            {
                if (json.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw new JsonException("\"Enabled\" is neither true nor false");
                enabled = json.TokenType == JsonTokenType.True;
                start = bom + (int)json.TokenStartIndex;
                end = bom + (int)json.BytesConsumed;
            }
            else
            {
                json.Skip();
            }
        }
        return (enabled, start, end, empty);
    }
}
