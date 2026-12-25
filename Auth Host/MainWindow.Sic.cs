using System.Diagnostics;
using System.Text.Json;

namespace SptAuth.Host;

/// <summary>
/// Opens the server's web console (SIC) in the default browser. The address comes from SPT_Data\configs\http.json;
/// on SPT 4.1 with Fika, fika.jsonc overrides the SPT http settings (server.SPT.http), so it wins when present.
/// A listen address of 0.0.0.0 (all interfaces) is opened as 127.0.0.1.
/// </summary>
public partial class MainWindow
{
    private void WireSic()
    {
        SicButton.Click += (_, _) => OpenSic();
    }

    private void OpenSic()
    {
        string? url = SicUrl(RuntimeFolder, out string? error);
        if (url is null)
        {
            HostLine(Text.F("sicNoAddress", error ?? "?"), LineKind.Error);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            HostLine(Text.F("sicOpened", url), LineKind.Host);
        }
        catch (Exception ex)
        {
            HostLine(ex.Message, LineKind.Error);
        }
    }

    internal static string? SicUrl(string runtime, out string? error)
    {
        error = null;
        string? ip = null;
        int port = 0;
        try
        {
            ReadListen(runtime, ref ip, ref port);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return null;
        }
        if (ip is null || port <= 0)
        {
            error = "http.json: ip/port";
            return null;
        }
        if (ip is "0.0.0.0" or "" or "::" or "*") ip = "127.0.0.1";
        if (ip.Contains(':') && !ip.StartsWith('[')) ip = "[" + ip + "]";
        return $"https://{ip}:{port}/";
    }

    /// <summary>Address and port the server listens on.</summary>
    private static void ReadListen(string runtime, ref string? ip, ref int port)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        string fika = Path.Combine(runtime, "user", "mods", "fika-server", "assets", "configs", "fika.jsonc");
        if (File.Exists(fika))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(fika), options);
            if (doc.RootElement.TryGetProperty("server", out var server) && server.TryGetProperty("SPT", out var spt)
                && spt.TryGetProperty("http", out var http))
                Read(http, ref ip, ref port);
        }
        if (ip is null || port <= 0)
        {
            string file = Path.Combine(runtime, "SPT_Data", "configs", "http.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(file), options);
            Read(doc.RootElement, ref ip, ref port);
        }
    }

    private static void Read(JsonElement http, ref string? ip, ref int port)
    {
        if (http.TryGetProperty("ip", out var i) && i.ValueKind == JsonValueKind.String) ip = i.GetString();
        if (http.TryGetProperty("port", out var p) && p.TryGetInt32(out var value)) port = value;
    }
}
