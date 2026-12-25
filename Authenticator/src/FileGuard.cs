using System.Text.RegularExpressions;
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
public static partial class SecretFiles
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

    private const int MaxDecoding = 6;

    /// <summary>
    /// The file names a path and query can stand for, the way Windows reads them: URL-decoded until nothing changes,
    /// "." and ".." resolved, no empty parts, no dots or blanks at the end of a part, no ":stream". Lower case with forward
    /// slashes, one at each end. Null when it is encoded so often that it can only be a disguise.
    /// </summary>
    public static string? Normalize(string pathAndQuery, bool resolveParents = true)
    {
        string text = pathAndQuery;
        for (int i = 0; ; i++)
        {
            string decoded = Uri.UnescapeDataString(text);
            if (decoded == text) break;
            if (i == MaxDecoding) return null;
            text = decoded;
        }
        var parts = new List<string>();
        foreach (var raw in text.ToLowerInvariant().Split(Separators))
        {
            var part = raw.Trim();
            if (part == "..")
            {
                if (resolveParents && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            int stream = part.IndexOf(':');
            if (stream >= 0) part = part[..stream];
            part = part.TrimEnd('.', ' ');
            if (part.Length > 0) parts.Add(part);
        }
        return "/" + string.Join('/', parts) + "/";
    }

    // values of a query start a path of their own; "+" is a blank there
    private static readonly char[] Separators = ['/', '\\', '?', '&', '=', '+'];

    /// <summary>Windows short name ("AUTHEN~1"): would name a folder without matching its real name.</summary>
    [GeneratedRegex(@"/[^/~]{1,6}~[0-9]{1,6}(\.[^/.]{1,3})?/", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    public static string? Match(string pathAndQuery, string[] fragments)
    {
        if (Normalize(pathAndQuery) is not { } resolved || Normalize(pathAndQuery, resolveParents: false) is not { } plain)
        {
            return "nested encoding";
        }
        if (ShortName().IsMatch(resolved) || ShortName().IsMatch(plain))
        {
            return "short file name";
        }
        return fragments.FirstOrDefault(f => resolved.Contains(f, StringComparison.Ordinal) || plain.Contains(f, StringComparison.Ordinal));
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
                Http.RememberPeer(context);
                if (settings.Options.BlockSecretFileDownloads)
                {
                    _fragments ??= SecretFiles.Fragments(settings.Paths);
                    string target = (context.Request.Path.Value ?? "") + context.Request.QueryString.Value;
                    if (SecretFiles.Match(target, _fragments) is { } hit)
                    {
                        context.RequestServices.GetService<ISptLogger<FileGuard>>()?
                            .Warning($"[Authenticator] Blocked request for a secret server file ({hit}) from {Http.ClientIp(context)}: {Http.ForLog(context.Request.Path.Value)}");
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                }
                await nextMiddleware(context);
            });
            next(app);
        };
    }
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
