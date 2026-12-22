using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace SptAuth.Host;

/// <summary>
/// Update hint: compares the installed versions with the releases on GitHub (tags "&lt;mod&gt;-v&lt;version&gt;").
/// Only on request (button) or, when switched on, once when the host opens. Sends nothing but the request itself.
/// The repository can be private: then GitHub answers 404 and the host says the check is not possible.
/// </summary>
public partial class MainWindow
{
    private const string Repository = "KickASS0r/SPT-Auth-Mod";
    private static readonly HttpClient Http = CreateHttp();

    private sealed record Installed(string Name, string TagPrefix, Version? Version);
    private sealed record Found(string Name, Version Installed, Version Latest, string Url);

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SPT-AUTH-Host", Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    private void WireUpdates()
    {
        UpdateButton.Click += async (_, _) => await CheckUpdates(manual: true);
    }

    private List<Installed> InstalledParts()
    {
        static Version? Dll(string path)
        {
            try { return File.Exists(path) ? AssemblyName.GetAssemblyName(path).Version : null; }
            catch { return null; }
        }
        static Version? Exe(string path)
        {
            try { return File.Exists(path) && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var v) ? v : null; }
            catch { return null; }
        }
        var mods = Path.Combine(RuntimeFolder, "user", "mods");
        return
        [
            // SptAuth.Server and the Authenticator ship with the host and have its version
            new("SPT AUTH Host", "auth-host-v", Assembly.GetExecutingAssembly().GetName().Version),
            new("SPT AUTH Launcher", "spt-auth-launcher-v", Exe(Path.Combine(RuntimeFolder, "SPT.Auth.Launcher.exe"))),
            new("Gift Code Lock", "gift-code-lock-v", Dll(Path.Combine(mods, "GiftCodeLock", "GiftCodeLock.dll"))),
        ];
    }

    private static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private async Task CheckUpdates(bool manual)
    {
        UpdateButton.IsEnabled = false;
        if (manual)
        {
            UpdateText.IsVisible = true;
            UpdateText.Text = Text.T("updChecking");
        }
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=100");
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Report(Text.F("updNoAccess", (int)response.StatusCode), manual);
                return;
            }
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var releases = document.RootElement.EnumerateArray()
                .Where(r => !(r.TryGetProperty("draft", out var d) && d.GetBoolean()) && !(r.TryGetProperty("prerelease", out var p) && p.GetBoolean()))
                .Select(r => (Tag: r.GetProperty("tag_name").GetString() ?? "", Url: r.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : ""))
                .ToList();

            var found = new List<Found>();
            var lines = new StringBuilder();
            foreach (var part in InstalledParts())
            {
                var latest = releases
                    .Where(r => r.Tag.StartsWith(part.TagPrefix, StringComparison.OrdinalIgnoreCase))
                    .Select(r => (Version: Version.TryParse(r.Tag[part.TagPrefix.Length..], out var v) ? v : null, r.Url))
                    .Where(r => r.Version != null)
                    .OrderByDescending(r => r.Version)
                    .FirstOrDefault();
                if (part.Version is null || latest.Version is null) continue;
                var mine = Short(part.Version);
                var theirs = Short(latest.Version);
                if (lines.Length > 0) lines.Append('\n');
                if (theirs > mine)
                {
                    found.Add(new Found(part.Name, mine, theirs, latest.Url));
                    lines.Append(Text.F("updNewer", part.Name, mine, theirs, latest.Url));
                }
                else
                {
                    lines.Append(Text.F("updCurrent", part.Name, mine));
                }
            }
            if (lines.Length == 0) lines.Append(Text.T("updNothing"));
            Report(lines.ToString(), manual || found.Count > 0);
            if (found.Count > 0 && !manual)
                Notify(Text.T("updTitle"), string.Join("\n", found.Select(f => $"{f.Name} {f.Latest}")), problem: false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Report(Text.F("updFailed", ex.Message), manual);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private void Report(string text, bool show)
    {
        UpdateText.IsVisible = true;
        UpdateText.Text = text;
        if (show) HostLine(text, LineKind.Host);
    }
}
