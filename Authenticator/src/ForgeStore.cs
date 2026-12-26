using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using SPTarkov.DI.Annotations;

namespace Authenticator;

/// <summary>A mod as the Forge names it. Its id says nothing about who made it, so name and author are always shown.</summary>
public sealed record ForgeMod(long Id, string Guid, string Name, string Author, string Slug)
{
    public string Url => $"{ForgeStore.Site}mod/{Id}/{Slug}";
}

/// <param name="Files">The files the Forge found when it checked this version</param>
public sealed record ForgeVersion(string Version, Uri Link, long Size, List<string> Files);

/// <param name="Version">Fits everything that was asked for; null when the Forge has none</param>
public sealed record ForgeNeed(string Guid, string Name, string? Version);

/// <summary>
/// Reads mods from the Forge (sp-mod.com) and loads their packages, only when the server owner asks for it. The Forge
/// then sees the ids of the mods, the SPT version and the address of the server; the hosts it names for a package see
/// the address.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed partial class ForgeStore
{
    internal static readonly string Site = "https://sp-mod.com/";
    private const int MaxAnswer = 8 << 20, MaxRedirects = 5;
    public const long MaxPackage = 1L << 30;

#if SPTAUTH_UPDATE_TEST
    // only in test builds: a Forge on this machine
    private static readonly bool Test = true;
    static ForgeStore() => Site = Environment.GetEnvironmentVariable("SPTAUTH_TEST_FORGE") ?? Site;
#else
    private const bool Test = false;
#endif
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, // every address is checked first
        UseCookies = false,
        UseProxy = false, // a proxy would look the address up itself
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = ConnectAsync,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public ForgeStore() =>
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SPT-AUTH", typeof(ForgeStore).Assembly.GetName().Version?.ToString(3) ?? "1"));

    // the characters the query uses itself must not come from a player
    [GeneratedRegex(@"\A(?![0-9]+\z)[A-Za-z0-9_.\-]{1,150}\z")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"\A[a-z0-9\-]{1,200}\z")]
    private static partial Regex SlugPattern();

    [GeneratedRegex(@"\A[0-9A-Za-z.+\-]{1,60}\z")]
    private static partial Regex VersionPattern();

    public static bool IsGuid(string? guid) => guid is not null && GuidPattern().IsMatch(guid);

    /// <summary>The mods the Forge has under these ids; the others are missing in the answer.</summary>
    public async Task<List<ForgeMod>> FindAsync(IEnumerable<string> guids, CancellationToken cancel)
    {
        var result = new List<ForgeMod>();
        foreach (var part in guids.Where(IsGuid).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(25))
        {
            foreach (var mod in await GetAsync<List<ModData>>($"mods?filter[guid]={string.Join(',', part)}&per_page=50", cancel) ?? [])
            {
                if (mod is { id: > 0 and { } id, guid: { } guid, slug: { } slug } && SlugPattern().IsMatch(slug)
                    && part.FirstOrDefault(g => string.Equals(g, guid, StringComparison.OrdinalIgnoreCase)) is { } asked
                    && !result.Any(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(new ForgeMod(id, asked, Text(mod.name), Text(mod.owner?.name), slug));
                }
            }
        }
        return result;
    }

    /// <summary>The newest version for this SPT that passed the check of the Forge and whose files it lists, or exactly the wanted one.</summary>
    public async Task<ForgeVersion> VersionAsync(ForgeMod mod, string spt, string? wanted, CancellationToken cancel)
    {
        var versions = await GetAsync<List<VersionData>>($"mod/{mod.Id}/versions?filter[spt_version]={spt}&sort=-version&per_page=50", cancel) ?? [];
        var target = new SemanticVersioning.Version(spt);
        foreach (var version in versions.OrderBy(v => v.version?.Contains('-') == true)) // finished versions first, else in the order of the Forge
        {
            if (version is not { id: > 0 and { } id, version: { } number } || !VersionPattern().IsMatch(number)
                || wanted is not null && !string.Equals(number, wanted, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            // one version may have a package for each SPT version
            var build = version.builds?.FirstOrDefault(b => b.verification_status == "passed" && b.spt_version_constraint is { } range
                && SemanticVersioning.Range.TryParse(range, out var parsed) && parsed.IsSatisfied(target));
            if (build is not { link: { } link, content_length: > 0 and { } size } || !Uri.TryCreate(link, UriKind.Absolute, out var uri)
                || !uri.AbsoluteUri.StartsWith($"{Site}mod/download/{mod.Id}/", StringComparison.Ordinal))
            {
                continue;
            }
            if (size > MaxPackage)
            {
                throw new PackageException("too-large");
            }
            if (await GetAsync<TreeData>($"mod/{mod.Id}/versions/{id}/file-tree", cancel, optional: true) is not { truncated: false, files: { Count: > 0 } files })
            {
                continue;
            }
            return new ForgeVersion(number, uri, size, files);
        }
        throw new PackageException("no-version", wanted ?? "");
    }

    /// <summary>
    /// Everything these versions need, also what that needs, in the version that fits all of them together.
    /// What a present mod needs in turn is left out: it runs already.
    /// </summary>
    public async Task<List<ForgeNeed>> NeedsAsync(IReadOnlyCollection<(string Guid, string Version)> mods, string spt, Predicate<string> present, CancellationToken cancel)
    {
        string asked = string.Join(',', mods.Select(m => $"{m.Guid}:{Uri.EscapeDataString(m.Version)}"));
        var answer = await GetAsync<Dictionary<string, List<NeedData>?>>($"mods/dependencies?mods={asked}&spt_version={spt}", cancel) ?? [];
        // the Forge leaves out what it cannot resolve without saying so
        if (mods.Where(m => !answer.Keys.Contains($"{m.Guid}:{m.Version}", StringComparer.OrdinalIgnoreCase)).Select(m => m.Guid).FirstOrDefault() is { } silent)
        {
            throw new PackageException("forge", silent);
        }
        var needs = new Dictionary<string, ForgeNeed>(StringComparer.OrdinalIgnoreCase);
        int left = 2000;
        var open = new Queue<NeedData>(answer.Values.SelectMany(v => v ?? []));
        while (open.TryDequeue(out var need))
        {
            if (left-- == 0)
            {
                throw new PackageException("too-many");
            }
            string name = Text(need.name);
            if (!IsGuid(need.guid))
            {
                throw new PackageException("dependency", name);
            }
            string? version = need.latest_compatible_version?.version is { } number && VersionPattern().IsMatch(number) ? number : null;
            if (need.conflict == true || needs.TryGetValue(need.guid!, out var known) && known.Version is not null && version is not null
                && !string.Equals(known.Version, version, StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException("conflict", name);
            }
            if (!needs.TryGetValue(need.guid!, out var before) || before.Version is null)
            {
                needs[need.guid!] = new ForgeNeed(need.guid!, name, version);
            }
            foreach (var next in present(need.guid!) ? [] : need.dependencies ?? [])
            {
                open.Enqueue(next);
            }
        }
        return [.. needs.Values];
    }

    /// <summary>Loads a package; it has exactly the size the Forge names, or it is refused.</summary>
    public async Task LoadAsync(ForgeVersion version, string file, Action<long> progress, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            var address = version.Link;
            for (int hop = 0; ; hop++)
            {
                if (!Test && address.Scheme != "https" || address.UserInfo.Length > 0 || hop > MaxRedirects)
                {
                    throw new PackageException("address", address.Host);
                }
                using var silence = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                silence.CancelAfter(Silence);
                using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, silence.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
                {
                    address = new Uri(address, next);
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw new PackageException("load", $"{address.Host}: HTTP {(int)response.StatusCode}");
                }
                if (response.Content.Headers.ContentLength is { } length && length != version.Size)
                {
                    throw new PackageException("size", address.Host);
                }
                await using var from = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    idle.CancelAfter(Silence);
                    int read;
                    try { read = await from.ReadAsync(buffer, idle.Token); }
                    catch (IOException ex) { throw new PackageException("load", ex.GetBaseException().Message, ex); }
                    if (read == 0)
                    {
                        break;
                    }
                    if ((total += read) > version.Size)
                    {
                        throw new PackageException("size", address.Host);
                    }
                    await to.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    progress(total);
                }
                if (total != version.Size)
                {
                    throw new PackageException("size", address.Host);
                }
                return;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException or SocketException or IOException { InnerException: SocketException }
            || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new PackageException("load", ex.GetBaseException().Message, ex);
        }
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancel, bool optional = false) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await _http.GetAsync(Site + "api/v0/" + path, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (optional && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new PackageException("busy");
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new PackageException("forge", "HTTP " + (int)response.StatusCode);
            }
            await response.Content.LoadIntoBufferAsync(MaxAnswer, timeout.Token);
            // an empty list instead of an object is how the Forge says "nothing"
            string body = await response.Content.ReadAsStringAsync(timeout.Token);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True
                || !document.RootElement.TryGetProperty("data", out var data))
            {
                throw new PackageException("forge", "success: false");
            }
            return data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 0 ? null : data.Deserialize<T>();
        }
        catch (JsonException ex)
        {
            throw new PackageException("forge", "JSON", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new PackageException("forge", "charset", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException or SocketException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new PackageException("network", ex.GetBaseException().Message, ex);
        }
    }

    /// <summary>
    /// The Forge names any host for a package. The server must not be sent to its own network that way, so the address
    /// that is really used is looked at, not the name.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancel);
        var allowed = Test ? addresses : [.. addresses.Where(IsPublic)];
        if (allowed.Length == 0)
        {
            throw new HttpRequestException($"{context.DnsEndPoint.Host} is no public address");
        }
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancel);
            return new NetworkStream(socket, true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static readonly IPNetwork[] Internal = [.. new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/3",
    }.Select(IPNetwork.Parse)];

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            // NAT64: the last four bytes are the real address
            if (bytes.AsSpan(0, 12).SequenceEqual((ReadOnlySpan<byte>)[0, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0]))
            {
                return IsPublic(new IPAddress(bytes.AsSpan(12)));
            }
            // global addresses are 2000::/3; 2002::/16 (6to4) and 2001::/32 (Teredo) wrap an IPv4 address
            return (bytes[0] & 0xE0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 2) && !(bytes[0] == 0x20 && bytes[1] == 1 && bytes[2] == 0 && bytes[3] == 0);
        }
        return !Internal.Any(n => n.Contains(address));
    }

    private static string Text(string? text) => Http.ForLog(text, 80) is { Length: > 0 } clean ? clean : "?";

    // names as in the JSON of the Forge
    private sealed record ModData(long? id, string? guid, string? name, string? slug, OwnerData? owner);
    private sealed record OwnerData(string? name);
    private sealed record VersionData(long? id, string? version, List<BuildData>? builds);
    private sealed record BuildData(string? link, long? content_length, string? spt_version_constraint, string? verification_status);
    private sealed record TreeData(bool? truncated, List<string>? files);
    private sealed record NeedData(string? guid, string? name, bool? conflict, NeedVersionData? latest_compatible_version, List<NeedData>? dependencies);
    private sealed record NeedVersionData(string? version);
}
