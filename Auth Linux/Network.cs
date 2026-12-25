using System.Text;
using System.Text.Json;

namespace SptAuth.Linux;

/// <summary>
/// Address and port of the server. Fika replaces SPT's network settings with its own (fika.jsonc, server.SPT.http),
/// so both files are kept equal. Only the named values are touched, comments and order stay.
/// </summary>
public static class Network
{
    private static readonly JsonReaderOptions Reader = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static string SptFile(string runtime) => Path.Combine(runtime, "SPT_Data", "configs", "http.json");
    private static string FikaFolder(string runtime) => Path.Combine(runtime, "user", "mods", "fika-server");
    private static string FikaFile(string runtime) => Path.Combine(FikaFolder(runtime), "assets", "configs", "fika.jsonc");
    private const string FikaPrefix = "server/SPT/http/";

    /// <summary>Fika is installed but has not written its settings yet (it does so at the first start).</summary>
    public static bool FikaPending(string runtime) => Directory.Exists(FikaFolder(runtime)) && !File.Exists(FikaFile(runtime));

    public static (string Ip, int Port, bool AdminFromAnywhere) Read(string runtime)
    {
        var spt = Find(File.ReadAllBytes(SptFile(runtime)));
        var http = spt;
        var prefix = "";
        if (File.Exists(FikaFile(runtime)))
        {
            http = Find(File.ReadAllBytes(FikaFile(runtime)));
            prefix = FikaPrefix;
        }
        string Value(string key) => http.TryGetValue(prefix + key, out var v) ? v.Raw : spt[key].Raw;
        bool Flag(string key) => spt.TryGetValue("webAuthenticationConfig/" + key, out var v) && v.Raw == "true";
        return (JsonSerializer.Deserialize<string>(Value("ip"))!, int.Parse(Value("port")), Flag("enableDefaultUser") && Flag("allowDefaultUserFromAnyIp"));
    }

    /// <summary>Sign-in to the web console is switched off: everybody who reaches the server is its administrator.</summary>
    public static bool ConsoleOpen(string runtime) => Find(File.ReadAllBytes(SptFile(runtime))).TryGetValue("webAuthenticationConfig/enabled", out var v) && v.Raw == "false";

    public static void Write(string runtime, bool open, int port)
    {
        var ip = open ? "\"0.0.0.0\"" : "\"127.0.0.1\"";
        var http = new Dictionary<string, string> { ["ip"] = ip, ["backendIp"] = ip, ["port"] = port.ToString(), ["backendPort"] = port.ToString() };
        // prepare both files before the first one is written
        var fika = File.Exists(FikaFile(runtime)) ? Change(FikaFile(runtime), http.ToDictionary(p => FikaPrefix + p.Key, p => p.Value)) : null;
        // SPT ships with a well-known web console account (administrator): never offer it to other computers
        if (open) http["webAuthenticationConfig/allowDefaultUserFromAnyIp"] = "false";
        var spt = Change(SptFile(runtime), http);
        Replace(SptFile(runtime), spt);
        if (fika != null) Replace(FikaFile(runtime), fika);
    }

    private static byte[] Change(string file, Dictionary<string, string> values)
    {
        var bytes = File.ReadAllBytes(file);
        var found = Find(bytes);
        if (values.Keys.FirstOrDefault(k => !found.ContainsKey(k)) is { } missing) throw new UserError($"{file}: \"{missing}\" not found, nothing changed.");
        foreach (var (key, value) in values.OrderByDescending(v => found[v.Key].Start))
            bytes = [.. bytes[..found[key].Start], .. Encoding.UTF8.GetBytes(value), .. bytes[found[key].End..]];
        return bytes;
    }

    private static void Replace(string file, byte[] bytes)
    {
        File.WriteAllBytes(file + ".tmp", bytes);
        File.Move(file + ".tmp", file, true);
    }

    /// <summary>All simple values with their path ("a/b/c") and byte range; values inside arrays are left out.</summary>
    private static Dictionary<string, (string Raw, int Start, int End)> Find(byte[] bytes)
    {
        int bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        var json = new Utf8JsonReader(bytes.AsSpan(bom), Reader);
        var result = new Dictionary<string, (string, int, int)>();
        var path = new List<string>();
        var name = "";
        while (json.Read())
            switch (json.TokenType)
            {
                case JsonTokenType.PropertyName: name = json.GetString()!; break;
                case JsonTokenType.StartArray: json.Skip(); break;
                case JsonTokenType.StartObject: path.Add(name); break;
                case JsonTokenType.EndObject: path.RemoveAt(path.Count - 1); break;
                default:
                    int start = bom + (int)json.TokenStartIndex, end = bom + (int)json.BytesConsumed;
                    result[string.Join('/', path.Skip(1).Append(name))] = (Encoding.UTF8.GetString(bytes[start..end]), start, end);
                    break;
            }
        return result;
    }
}
