using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Authenticator;

/// <summary>
/// Secret server files a client must never get: this mod's data (accounts, setup codes, profile history),
/// SPT's web console credentials and TLS key, Fika's config (web API key) and headless configs.
/// Matching is on the request path and query after URL decoding, so "/sync/fetch/SPT_Runtime%2Fuser%2F..." counts.
/// </summary>
public static class SecretFiles
{
    public static string[] Fragments(AuthPaths paths)
    {
        string mod = Path.GetFileName(paths.ModDirectory.TrimEnd(Path.DirectorySeparatorChar)).ToLowerInvariant();
        return
        [
            "user/mods/" + mod + "/data",
            "authenticator/data/",
            "user/credentials",
            "user/certs",
            "fika-server/assets/configs/fika.jsonc",
            "fika-server/assets/scripts",
            "headlessconfig.json",
        ];
    }

    /// <summary>Path and query, URL-decoded (twice, for double encoding), forward slashes, lower case.</summary>
    public static string Normalize(string pathAndQuery)
    {
        string text = pathAndQuery;
        for (int i = 0; i < 2; i++)
        {
            try { text = Uri.UnescapeDataString(text.Replace('+', ' ')); }
            catch (UriFormatException) { break; }
        }
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Replace('\\', '/').ToLowerInvariant())
            if (c != '/' || sb.Length == 0 || sb[^1] != '/') sb.Append(c);
        return sb.ToString();
    }

    public static string? Match(string pathAndQuery, string[] fragments)
    {
        string text = Normalize(pathAndQuery);
        return fragments.FirstOrDefault(f => text.Contains(f, StringComparison.Ordinal));
    }
}

/// <summary>
/// First middleware of the pipeline (before WebSockets, SPT routes, mod controllers and the web console):
/// refuses requests that name a secret file, see <see cref="SecretFiles"/>.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class FileGuard(AuthSettings settings) : IStartupFilter
{
    private string[]? _fragments;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (settings.Options.BlockSecretFileDownloads)
                {
                    _fragments ??= SecretFiles.Fragments(settings.Paths);
                    string target = (context.Request.Path.Value ?? "") + context.Request.QueryString.Value;
                    if (SecretFiles.Match(target, _fragments) is { } hit)
                    {
                        context.RequestServices.GetService<ISptLogger<FileGuard>>()?
                            .Warning($"[Authenticator] Blocked request for a secret server file ({hit}) from {Http.ClientIp(context)}: {Shorten(context.Request.Path.Value)}");
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                }
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private static string Shorten(string? path) => path is null ? "" : path.Length <= 120 ? path : path[..120] + "…";
}

/// <summary>
/// At start: if a file sync mod (NarcoNet) serves SPT_Runtime/user/mods without excluding the secret files,
/// say so in the server log with the lines to add. The files stay blocked by <see cref="FileGuard"/> either way.
/// </summary>
[Injectable(InjectionType.Singleton, typePriority: OnLoadOrder.PostLoad + 101)]
public sealed class FileSyncCheck(AuthSettings settings, ISptLogger<FileSyncCheck> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var mods = Directory.GetParent(settings.Paths.ModDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
            if (mods is null) return Task.CompletedTask;
            foreach (var folder in Directory.EnumerateDirectories(mods))
            {
                if (!File.Exists(Path.Combine(folder, "NarcoNet.Server.dll"))) continue;
                var config = Path.Combine(folder, "config.yaml");
                if (!File.Exists(config)) continue;
                var missing = Missing(File.ReadAllText(config), mods);
                if (missing.Count == 0) continue;
                string block = settings.Options.BlockSecretFileDownloads
                    ? "The Authenticator blocks these downloads (BlockSecretFileDownloads), but clients still see the file names."
                    : "BlockSecretFileDownloads is OFF: clients can download them!";
                logger.Warning($"[Authenticator] NarcoNet ({Path.GetFileName(folder)}) serves SPT_Runtime/user/mods without excluding secret files. {block} "
                    + $"Add to 'exclusions' in {config}: " + string.Join(", ", missing));
            }
        }
        catch (Exception ex)
        {
            logger.Warning($"[Authenticator] File sync check failed: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    /// <summary>Exclusions a NarcoNet config lacks, when it serves the server mods folder at all.</summary>
    public List<string> Missing(string yaml, string modsFolder)
    {
        var lines = yaml.Split('\n').Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0).ToList();
        bool servesMods = lines.Any(l => l.Replace("path:", "").Trim().TrimStart('-').Trim().Trim('"').TrimEnd('/')
            .Equals("SPT_Runtime/user/mods", StringComparison.OrdinalIgnoreCase));
        if (!servesMods) return [];
        string mod = Path.GetFileName(settings.Paths.ModDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var wanted = new List<string> { $"SPT_Runtime/user/mods/{mod}/data" };
        if (Directory.Exists(Path.Combine(modsFolder, "fika-server")))
        {
            wanted.Add("SPT_Runtime/user/mods/fika-server/assets/configs/fika.jsonc");
            wanted.Add("SPT_Runtime/user/mods/fika-server/assets/scripts");
        }
        return wanted.Where(w => !lines.Any(l => l.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
