using System.IO;
using System.Text;
using System.Text.Json;

namespace SptAuth.Services;

/// <summary>
/// The server mods next to this launcher, for the owner of a server an own profile was uploaded to: a profile holds
/// items of mods that may be missing there. Names, ids and versions only, never files. Which mod an item comes from is
/// stored nowhere, so the files of the mods are searched for the item ids; that is a hint, no proof.
/// </summary>
public static class ProfileMods
{
    public sealed record Entry(string guid, string name, string? version, List<string> items);

    private const int IdLength = 24, MaxMods = 300, MaxItems = 500, MaxFile = 20 << 20;
    private const long MaxRead = 400L << 20;
    private static readonly string[] Searched = [".dll", ".json", ".jsonc", ".json5", ".js", ".ts"];

    public static List<Entry> Collect(string runtime, byte[] profile)
    {
        var foreign = Foreign(Path.Combine(runtime, "SPT_Data", "database", "templates", "items.json"), profile);
        long left = MaxRead;
        var result = new List<Entry>();
        foreach (var mod in ModScanner.Scan(ModSide.Server, Path.Combine(runtime, "user", "mods"), null))
        {
            // the parts of SPT AUTH come with every server that asks for this
            if (mod.Guid is not { } guid || guid.StartsWith("com.kickass0r.sptauth", StringComparison.OrdinalIgnoreCase)
                || guid.Equals("com.kickass0r.authenticator", StringComparison.OrdinalIgnoreCase)) continue;
            if (result.Count == MaxMods) break;
            var found = new HashSet<string>();
            if (foreign.Count > 0 && mod.Path != null) Search(mod.Path, foreign, found, ref left);
            result.Add(new(guid, mod.Name, mod.Version, found.Take(MaxItems).ToList()));
        }
        return result;
    }

    /// <summary>Item ids of the profile that SPT itself does not have.</summary>
    private static HashSet<string> Foreign(string items, byte[] profile)
    {
        var ids = new HashSet<string>();
        try
        {
            var reader = new Utf8JsonReader(WithoutMark(profile));
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("_tpl"u8) || !reader.Read()) continue;
                if (reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: IdLength } id) ids.Add(id);
            }
            reader = new Utf8JsonReader(WithoutMark(File.ReadAllBytes(items)));
            while (reader.Read())
                if (reader is { TokenType: JsonTokenType.PropertyName, CurrentDepth: 1 }) { ids.Remove(reader.GetString()!); reader.Skip(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return []; }
        return ids;
    }

    private static ReadOnlySpan<byte> WithoutMark(byte[] json) => json.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? json.AsSpan(3) : json;

    private static void Search(string folder, HashSet<string> ids, HashSet<string> found, ref long left)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, MaxRecursionDepth = 10 };
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
            {
                if (!Searched.Contains(file.Extension.ToLowerInvariant()) || file.Length > MaxFile || file.Length > left) continue;
                left -= file.Length;
                try
                {
                    var bytes = File.ReadAllBytes(file.FullName);
                    Find(bytes, 0, 1);
                    // texts in a .NET dll have two bytes for each character and start anywhere
                    if (file.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) { Find(bytes, 0, 2); Find(bytes, 1, 2); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (found.Count == ids.Count) return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        void Find(byte[] bytes, int start, int step)
        {
            Span<char> window = stackalloc char[IdLength];
            var known = ids.GetAlternateLookup<ReadOnlySpan<char>>();
            int run = 0;
            for (int i = start; i < bytes.Length; i += step)
            {
                byte b = bytes[i];
                run = (b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f') && (step == 1 || i + 1 < bytes.Length && bytes[i + 1] == 0) ? run + 1 : 0;
                if (run < IdLength) continue;
                for (int n = 0; n < IdLength; n++) window[n] = (char)bytes[i - (IdLength - 1 - n) * step];
                if (known.TryGetValue(window, out var id)) found.Add(id);
            }
        }
    }
}
