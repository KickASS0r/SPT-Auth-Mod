using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Services;

public enum ForgeState { Update, Blocked, NoVersion, Current, Unlisted, Absent, NoVersionNumber, Unanswered, NoId }

/// <param name="Latest">Newest version for the installed SPT, when the Forge has one. NoVersion: older than the installed one. NoVersionNumber: only the file of the mod has a version, and this one is newer.</param>
/// <param name="Detail">Blocked: the mods that need the installed version. Judged by another part: the version of that part.</param>
public sealed record ForgeResult(ForgeState State, string? Latest = null, string? Url = null, string? Detail = null)
{
    /// <summary>Name of the mod on the Forge: anybody can enter a mod there with the id of another one.</summary>
    public string? Name { get; init; }
}

public enum ForgeProblem { Network, Busy, UnknownSpt, Answer, NoServer }

public sealed class ForgeException(ForgeProblem problem, string detail, Exception? inner = null) : Exception($"{problem}: {detail}", inner)
{
    public ForgeProblem Problem { get; } = problem;
    public string Detail { get; } = detail;
}

/// <summary>
/// Compares the installed mods with the Forge (sp-mod.com). Used by the host and the launcher. The Forge then sees the ids and versions
/// of the mods, the SPT version and the IP address. Nothing is downloaded or installed.
/// The Forge leaves out mods and versions it does not know without saying so, they are looked up a second time here:
/// a mod is only called current when the Forge confirms it.
/// </summary>
public static partial class ForgeCheck
{
    private const string Site = "https://sp-mod.com/";
    private const int MaxQuery = 6000, MaxAnswer = 8 << 20;

    /// <summary>Replaced only by tests.</summary>
    internal static HttpClient Http = Create(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static HttpClient Create(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxAnswer };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SPT-AUTH", typeof(ForgeCheck).Assembly.GetName().Version?.ToString(3) ?? "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return http;
    }

    // the characters the query uses itself must not come from a mod; an id of digits only would mean another mod
    [GeneratedRegex(@"^(?![0-9]+\z)[A-Za-z0-9_.\-]{1,150}\z")]
    private static partial Regex IdPattern();

    // [0-9], not \d: that one also takes digits of other scripts, which int.Parse refuses
    [GeneratedRegex(@"^[vV]?([0-9]{1,9})(?:\.([0-9]{1,9}))?(?:\.([0-9]{1,9}))?(?:\.0+)?(?:-([0-9A-Za-z.\-]{1,40}))?(?:\+.*)?\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^[a-z0-9\-]{1,200}\z")]
    private static partial Regex SlugPattern();

    /// <summary>The plugins of SPT itself are no mods of the Forge.</summary>
    private static bool PartOfSpt(string id) =>
        id.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase) || id.StartsWith("com.spt.", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the answer for a mod is filed under; null when it is not asked for.</summary>
    public static string? Key(ModEntry mod) =>
        mod.Guid is { } id && IdPattern().IsMatch(id) && !PartOfSpt(id) ? id.ToLowerInvariant() + ":" + (Normal(mod.Version) ?? "") : null;

    /// <summary>Nothing the Forge could be asked for, and not a part of SPT itself.</summary>
    public static bool Nameless(ModEntry mod) => Key(mod) == null && !(mod.Guid is { } id && PartOfSpt(id));

    /// <summary>1.2 and v1.2.0.0 are 1.2.0 on the Forge.</summary>
    internal static string? Normal(string? version)
    {
        if (version == null || VersionPattern().Match(version.Trim()) is not { Success: true } m) return null;
        string Number(int group) => m.Groups[group].Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : "0";
        return $"{Number(1)}.{Number(2)}.{Number(3)}" + (m.Groups[4].Success ? "-" + m.Groups[4].Value : "");
    }

    /// <summary>Order of semantic versions; both sides come from <see cref="Normal"/>.</summary>
    internal static int Compare(string a, string b)
    {
        var (left, right) = (a.Split('-', 2), b.Split('-', 2));
        int order = Version.Parse(left[0]).CompareTo(Version.Parse(right[0]));
        if (order != 0 || left.Length + right.Length == 2) return order;
        if (left.Length != right.Length) return right.Length - left.Length; // a version without label is the finished one
        string[] x = left[1].Split('.'), y = right[1].Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool xn = long.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xv), yn = long.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yv);
            order = xn && yn ? xv.CompareTo(yv) : xn != yn ? (xn ? -1 : 1) : string.CompareOrdinal(x[i], y[i]);
            if (order != 0) return order;
        }
        return x.Length - y.Length;
    }

    private static string? Newest(IEnumerable<string> versions) =>
        versions.Aggregate((string?)null, (best, v) => best == null || Compare(v, best) > 0 ? v : best);

    public static async Task<Dictionary<string, ForgeResult>> RunAsync(IEnumerable<ModEntry> mods, string spt, CancellationToken cancel = default)
    {
        var results = new Dictionary<string, ForgeResult>();
        var lists = new Dictionary<long, List<string>?>();
        var all = mods.ToList();
        // the version of the file alone is a guess, unless another part of the mod names the same one
        var guessed = all.Where(m => m.VersionOfFile).Select(Key).Except(all.Where(m => !m.VersionOfFile).Select(Key)).OfType<string>().ToHashSet();
        var asked = all.Select(Key).OfType<string>().Distinct().Select(k => (Key: k, Id: k[..k.IndexOf(':')], Version: k[(k.IndexOf(':') + 1)..])).ToList();

        foreach (var part in Parts(asked.Where(a => a.Version.Length > 0).Select(a => a.Key)))
        {
            var answer = await Get<Updates>($"mods/updates?mods={Uri.EscapeDataString(string.Join(',', part))}&spt_version={Uri.EscapeDataString(spt)}", cancel, spt);
            foreach (var u in (answer.updates ?? []).OfType<UpdateInfo>()) // a list may hold null
                Add(u.current_version, Result(ForgeState.Update, Shown(u.recommended_version?.version), u.current_version));
            foreach (var b in (answer.blocked_updates ?? []).OfType<BlockedInfo>())
                Add(b.current_version, Result(ForgeState.Blocked, Shown(b.latest_version?.version), b.current_version,
                    string.Join(", ", (b.blocking_mods ?? []).Select(m => Shown(m?.mod_name)).OfType<string>().Distinct().Take(5))));
            foreach (var c in answer.up_to_date ?? []) Add(c, Result(ForgeState.Current, null, c));
            // the Forge names no older version that fits, although there often is one
            foreach (var n in answer.incompatible_with_spt ?? [])
                if (KeyOf(n) is { } key && !results.ContainsKey(key))
                    Add(n, Judge(Normal(n!.version)!, n, await Fitting(n.mod_id), ForgeState.NoVersion));
        }

        // no answer: the Forge does not know the mod or not this version of it
        var open = asked.Where(a => !results.ContainsKey(a.Key)).ToList();
        var found = new Dictionary<string, ModInfo>();
        foreach (var part in Parts(open.Select(o => o.Id).Distinct(), 50))
            foreach (var mod in await Get<List<ModInfo>>($"mods?filter[guid]={Uri.EscapeDataString(string.Join(',', part))}&filter[include_legacy]=true&fields=id,guid,slug,name&per_page=50", cancel))
                if (mod?.guid != null) found[mod.guid.ToLowerInvariant()] = mod;
        foreach (var parts in open.GroupBy(o => o.Id))
        {
            if (!found.TryGetValue(parts.Key, out var mod))
            {
                foreach (var o in parts) results[o.Key] = new(ForgeState.Absent);
                continue;
            }
            // server part and plugin of one mod share the id; often only one of them carries the real version
            bool named = Named(parts.Key) != null; // then a guess decides nothing
            var known = Newest(asked.Where(a => a.Id == parts.Key && results.ContainsKey(a.Key) && !(named && guessed.Contains(a.Key))).Select(a => a.Version));
            if (known != null)
            {
                var answer = results[parts.Key + ":" + known];
                foreach (var o in parts)
                    results[o.Key] = AsNew(o.Version, answer) && answer.State != ForgeState.NoVersion ? await Unlisted(o.Version, mod)
                        : answer.State == ForgeState.Blocked ? answer // its detail names the blocking mods
                        : answer with { Detail = known };
                continue;
            }
            var newest = Newest(parts.Where(o => o.Version.Length > 0 && !(named && guessed.Contains(o.Key))).Select(o => o.Version)) ?? "";
            var judged = await Unlisted(newest, mod);
            foreach (var o in parts)
                results[o.Key] = o.Version == newest ? judged
                    : judged.State == ForgeState.Update && AsNew(o.Version, judged) ? await Unlisted(o.Version, mod)
                    : judged with { Detail = newest };
        }
        // the version of a file or none at all must not claim that there is something newer, only another part that names its version can
        foreach (var g in asked.Where(a => (a.Version.Length > 0 ? guessed.Contains(a.Key) : Named(a.Id) == null) && results[a.Key].State is ForgeState.Update or ForgeState.Blocked))
        {
            var version = Named(g.Id);
            var answer = results[version == null ? g.Key : g.Id + ":" + version];
            results[g.Key] = version == null || answer.State is ForgeState.Update or ForgeState.Blocked && AsNew(g.Version, answer) ? answer with { State = ForgeState.NoVersionNumber, Detail = null }
                : answer.State == ForgeState.Blocked ? answer : answer with { Detail = version };
        }
        return results;

        // never an "update" to what this part already is
        static bool AsNew(string version, ForgeResult answer) => version.Length > 0 && Normal(answer.Latest) is { } latest && Compare(version, latest) >= 0;

        // newest version that a part of this mod names itself
        string? Named(string id) => Newest(asked.Where(a => a.Id == id && a.Version.Length > 0 && !guessed.Contains(a.Key)).Select(a => a.Version));

        // only what was asked for: the texts are shown in the window
        string? KeyOf(ModInfo? mod) =>
            mod?.guid != null && Normal(mod.version) is { } version && mod.guid.ToLowerInvariant() + ":" + version is var key && asked.Any(a => a.Key == key) ? key : null;

        void Add(ModInfo? mod, ForgeResult result)
        {
            if (KeyOf(mod) is { } key) results.TryAdd(key, result);
        }

        // the mod is on the Forge, the installed version is not
        async Task<ForgeResult> Unlisted(string installed, ModInfo mod) =>
            installed.Length == 0 ? Result(ForgeState.NoVersionNumber, null, mod) : Judge(installed, mod, await Fitting(mod.id), ForgeState.Unlisted);

        // all versions of the mod for this SPT, asked for once; null without a usable answer
        async Task<List<string>?> Fitting(long? mod)
        {
            if (mod is not { } id) return null;
            if (lists.TryGetValue(id, out var known)) return known;
            try
            {
                var versions = await Get<List<ModInfo>>($"mod/{id}/versions?filter[spt_version]={Uri.EscapeDataString(spt)}&sort=-version&per_page=50&fields=version", cancel);
                return lists[id] = versions.Select(v => Normal(v?.version)).OfType<string>().ToList();
            }
            // trouble with this one mod must not cost the answers for all others
            catch (ForgeException ex) when (ex.Problem == ForgeProblem.Answer) { return lists[id] = null; }
        }
    }

    /// <summary>Compares a version the Forge did not judge with the newest one for this SPT.</summary>
    /// <param name="newer">State when the installed version is newer than all that fit.</param>
    private static ForgeResult Judge(string installed, ModInfo mod, List<string>? fitting, ForgeState newer)
    {
        if (fitting == null) return Result(ForgeState.Unanswered, null, mod);
        var newest = Newest(fitting.Where(v => installed.Contains('-') || !v.Contains('-')));
        // only unfinished ones: nothing to recommend, but they are there
        if (newest == null) return Result(ForgeState.NoVersion, Newest(fitting), mod);
        int order = Compare(newest, installed);
        return Result(order > 0 ? ForgeState.Update : order == 0 ? ForgeState.Current : newer, newest, mod);
    }

    private static ForgeResult Result(ForgeState state, string? latest, ModInfo? mod, string? detail = null) =>
        new(state, latest, Page(mod), detail) { Name = Shown(mod?.name) };

    private static IEnumerable<List<string>> Parts(IEnumerable<string> items, int count = 200)
    {
        var part = new List<string>();
        int length = 0;
        foreach (var item in items)
        {
            if (part.Count > 0 && (part.Count == count || length + item.Length > MaxQuery))
            {
                yield return part;
                (part, length) = ([], 0);
            }
            part.Add(item);
            length += item.Length + 5; // comma and colon are escaped
        }
        if (part.Count > 0) yield return part;
    }

    /// <summary>Always a page of the Forge; the address is never taken from the answer. A wrong last part is corrected by the site.</summary>
    private static string? Page(ModInfo? mod) =>
        (mod?.mod_id ?? mod?.id) is > 0 and var id ? $"{Site}mod/{id}/{(mod!.slug is { } slug && SlugPattern().IsMatch(slug) ? slug : "mod")}" : null;

    /// <summary>A text from the Forge as one short line.</summary>
    private static string? Shown(string? text)
    {
        if (text == null) return null;
        var line = new string(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
        return line.Length == 0 ? null : line.Length > 60 ? line[..60] + "…" : line;
    }

    private static async Task<T> Get<T>(string path, CancellationToken cancel, string? spt = null) where T : class
    {
        try
        {
            using var response = await Http.GetAsync(Site + "api/v0/" + path, cancel);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ForgeException(ForgeProblem.Busy, "");
            var body = await response.Content.ReadAsStringAsync(cancel);
            if (response.StatusCode == HttpStatusCode.BadRequest && spt != null && body.Contains("SPT version", StringComparison.Ordinal))
                throw new ForgeException(ForgeProblem.UnknownSpt, spt);
            if (response.StatusCode != HttpStatusCode.OK) throw new ForgeException(ForgeProblem.Answer, "HTTP " + (int)response.StatusCode);
            return JsonSerializer.Deserialize<Reply<T>>(body) is { success: true, data: { } data } ? data : throw new ForgeException(ForgeProblem.Answer, "success: false");
        }
        catch (JsonException ex) { throw new ForgeException(ForgeProblem.Answer, "JSON", ex); }
        catch (HttpRequestException ex) { throw new ForgeException(ForgeProblem.Network, ex.Message, ex); }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested) { throw new ForgeException(ForgeProblem.Network, "20 s", ex); }
    }

    // names as in the JSON of the Forge
    private sealed record Reply<T>(bool success, T? data);
    private sealed record Updates(List<UpdateInfo>? updates, List<BlockedInfo>? blocked_updates, List<ModInfo>? up_to_date, List<ModInfo>? incompatible_with_spt);
    private sealed record UpdateInfo(ModInfo? current_version, ModInfo? recommended_version);
    private sealed record BlockedInfo(ModInfo? current_version, ModInfo? latest_version, List<BlockingInfo>? blocking_mods);
    private sealed record BlockingInfo(string? mod_name);
    /// <summary>In lists of mods id is the mod, in lists of versions mod_id is.</summary>
    private sealed record ModInfo(long? id, long? mod_id, string? guid, string? slug, string? version, string? name);
}
