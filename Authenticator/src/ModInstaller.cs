using System.Text.Json;
using System.Text.RegularExpressions;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;
using SptAuth.Services;
using SptAuth.Shared;

namespace Authenticator;

/// <summary>A server mod of the player's own SPT, as the launcher names it. Written by the player: only a hint.</summary>
/// <param name="Items">Item templates of the uploaded profile that this mod mentions in its files</param>
public sealed record SentMod(string Guid, string Name, string? Version, List<string> Items);

/// <param name="Unknown">How many of the items this server does not know are mentioned by the mod</param>
public sealed record MissingMod(string Guid, string Name, string? Version, int Unknown);

public sealed record InstallItem(ForgeMod Mod, ForgeVersion Version, PackageContent Content, bool Needed);

/// <summary>What the server owner is asked about before anything is loaded.</summary>
/// <param name="OtherVersions">Mods the chosen ones need and that are here in another version than the Forge names</param>
public sealed record InstallPlan(List<InstallItem> Items, List<ForgeMod> OnlyClient, bool ClientLeftOut, List<string> OtherVersions)
{
    public long Size => Items.Sum(i => i.Version.Size);
}

/// <param name="Key">Text of the SIC page: "mstat-" + Key, or "merr-" + Key when Failed</param>
public sealed record InstallStatus(string Key, string Detail = "", bool Failed = false, bool Busy = false);

/// <summary>
/// Mods a player has at home and this server has not: the SIC lists them after a profile upload, and the server owner
/// can install them from the Forge. This class checks and stages the packages; the program that started the server
/// restarts it with them (<see cref="ModInstall"/>). Without such a program the list has only links.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed partial class ModInstaller(AuthSettings settings, AuthStore store, HistoryStore data, ProfileUploads uploads, ForgeStore forge,
    SicGuard sic, SicPassword password, SaveServer saves, PlayerStateProvider states, ItemHelper items, ISptLogger<ModInstaller> logger) : IOnLoad
{
    public const int MaxListBytes = 256 * 1024;
    private const int MaxMods = 300, MaxItems = 500, MaxPackages = 12;
    private static readonly TimeSpan ListTime = TimeSpan.FromMinutes(10);

    private static readonly string Runtime = Path.GetFullPath(".");
    private static readonly bool HasInstaller = Environment.GetEnvironmentVariable(ModInstall.Variable) == "1" && Console.IsOutputRedirected;
    private int _running;

    public InstallStatus? Status { get; private set; }

    [GeneratedRegex(@"\A\d+\.\d+\.\d+")]
    private static partial Regex SptPattern();
    private static readonly string Spt = SptPattern().Match(ProfileUploads.ServerVersion).Value;

    /// <summary>Why nothing can be installed from here: off, sic, host or null.</summary>
    public string? Blocked => !settings.Options.AllowModInstall ? "off" : sic.Problem is not null ? "sic" : !HasInstaller ? "host" : null;

    /// <summary>The game lies next to the server: then the plugins of a mod belong there too, and the mod sync hands them out.</summary>
    private static bool HasGame => Directory.Exists(ModInstall.Target(Runtime, "BepInEx"));

    public int PlayersOnline => saves.GetProfiles().Keys.Count(id => states.Playing(id.ToString()));

    // ---------- the list of the player ----------

    /// <summary>Takes the list for the newest upload of the profile, once and only right after it.</summary>
    public bool Take(string profileId, JsonElement json)
    {
        if (uploads.Latest(profileId) is not { } upload || DateTime.UtcNow - upload.TimeUtc > ListTime
            || !json.TryGetProperty("mods", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        var mods = new List<SentMod>();
        foreach (var mod in list.EnumerateArray().Take(MaxMods).Where(m => m.ValueKind == JsonValueKind.Object))
        {
            if (Http.Str(mod, "guid") is not { } guid || !ForgeStore.IsGuid(guid) || IsOwn(guid) || mods.Any(m => Same(m.Guid, guid)))
            {
                continue;
            }
            var found = mod.TryGetProperty("items", out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.EnumerateArray().Take(MaxItems).Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).Where(ProfileUploads.IsId).Distinct().ToList()
                : [];
            mods.Add(new SentMod(guid, Http.ForLog(Http.Str(mod, "name"), 80), Http.ForLog(Http.Str(mod, "version"), 40), found));
        }
        return data.AddUploadMods(upload.Id, JsonSerializer.Serialize(mods));
    }

    /// <summary>What is installed, both sides apart: the plugin of a mod alone is not the mod for the server.</summary>
    private sealed record Installed(List<ModEntry> OnServer, List<ModEntry> InGame, DateTime Read)
    {
        public ModEntry? Server(string guid) => OnServer.FirstOrDefault(m => Same(m.Guid!, guid));
        public ModEntry? Client(string guid) => InGame.FirstOrDefault(m => Same(m.Guid!, guid));
    }

    private Installed? _installed;

    /// <summary>Null: the launcher sent no list. Mods whose items this server does not know come first.</summary>
    public List<MissingMod>? Missing(long uploadId)
    {
        List<SentMod>? mods;
        Installed installed;
        try
        {
            // mods load at the start only, so a minute is short enough
            if (_installed is not { } known || DateTime.UtcNow - known.Read > TimeSpan.FromMinutes(1))
            {
                _installed = known = Scan();
            }
            installed = known;
            mods = data.UploadMods(uploadId) is { } json ? JsonSerializer.Deserialize<List<SentMod>>(json) : null;
        }
        catch (Exception ex) when (ex is JsonException || ProfileHistory.Unreadable(ex))
        {
            return null; // only a hint: a damaged database or a folder without rights must not take the page down
        }
        if (mods is null)
        {
            return null;
        }
        return mods.Where(m => installed.Server(m.Guid) is null)
            .Select(m => new MissingMod(m.Guid, m.Name, m.Version, m.Items.Count(i => !items.IsItemInDb(new MongoId(i)))))
            .OrderByDescending(m => m.Unknown).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Installed Scan()
    {
        var game = HasGame ? ModScanner.Scan(ModSide.Client, ModInstall.Target(Runtime, "BepInEx/plugins"), null) : [];
        return new Installed(ModScanner.Scan(ModSide.Server, Path.Combine(Runtime, "user", "mods"), null).Where(m => m.Guid is not null).ToList(),
            game.Where(m => m.Guid is not null).ToList(), DateTime.UtcNow);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsOwn(string guid) => guid.StartsWith("com.kickass0r.sptauth", StringComparison.OrdinalIgnoreCase) || Same(guid, "com.kickass0r.authenticator");

    // ---------- Forge ----------

    public Task<List<ForgeMod>> FindAsync(IEnumerable<string> guids, CancellationToken cancel) => forge.FindAsync(guids, cancel);

    /// <summary>Everything that would be installed, with the mods the chosen ones need. Loads no package.</summary>
    public async Task<InstallPlan> PlanAsync(IReadOnlyCollection<string> guids, CancellationToken cancel)
    {
        Check();
        var installed = _installed = Scan();
        bool hasGame = HasGame;
        var chosen = guids.Distinct(StringComparer.OrdinalIgnoreCase).Where(g => installed.Server(g) is null).ToList();
        if (chosen.Count > MaxPackages)
        {
            throw new PackageException("too-many");
        }
        var all = new List<(ForgeMod Mod, ForgeVersion Version, bool Needed)>();
        foreach (var mod in await Find(chosen, "not-found"))
        {
            if (await Version(mod, null) is { } version)
            {
                all.Add((mod, version, false));
            }
        }
        if (all.Count == 0)
        {
            throw new PackageException("nothing");
        }
        var needs = await Settle();
        var changed = new List<string>();
        var missing = new List<ForgeNeed>();
        foreach (var need in needs.Where(n => !all.Any(a => Same(a.Mod.Guid, n.Guid))))
        {
            if (installed.Server(need.Guid) is { } there)
            {
                // the server decides whether it fits; a version of the file says nothing, authors leave it at 1.0.0
                if (need.Version is { } wanted && !there.VersionOfFile && there.Version is { } own && !SameVersion(own, wanted))
                {
                    changed.Add($"{need.Name} {own} → {wanted}");
                }
                continue;
            }
            if (need.Version is null && installed.Client(need.Guid) is null)
            {
                throw new PackageException("dependency", need.Name);
            }
            missing.Add(need);
        }
        // the ones that are there only as a plugin may turn out to be complete, so these do not count yet
        if (all.Count + missing.Count(n => installed.Client(n.Guid) is null) > MaxPackages || missing.Count > 5 * MaxPackages)
        {
            throw new PackageException("too-many");
        }
        foreach (var mod in await Find([.. missing.Select(n => n.Guid)], "dependency"))
        {
            if (await Version(mod, missing.First(n => Same(n.Guid, mod.Guid)).Version) is { } version)
            {
                all.Add((mod, version, true));
            }
        }
        if (all.Count > MaxPackages)
        {
            throw new PackageException("too-many");
        }
        var plan = new InstallPlan([], [], false, changed);
        foreach (var (mod, version, needed) in all)
        {
            var content = Named(mod, () => PackageContent.Read(version.Files, Runtime, hasGame));
            plan = plan with { ClientLeftOut = plan.ClientLeftOut || content.ClientLeftOut };
            if (content.Units.Count == 0)
            {
                // nothing of it belongs on a server without the game
                plan.OnlyClient.Add(mod);
                continue;
            }
            plan.Items.Add(new InstallItem(mod, version, content, needed));
        }
        if (plan.Items.Count == 0)
        {
            throw new PackageException("nothing");
        }
        var units = plan.Items.SelectMany(i => i.Content.Units.Select(u => (Unit: u, i.Mod.Name))).ToList();
        if (units.GroupBy(u => u.Unit, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new PackageException("overlap", $"{string.Join(", ", twice.Select(t => t.Name))}: {twice.Key}");
        }
        if (units.Count > 200)
        {
            throw new PackageException("too-large");
        }
        return plan;

        async Task<List<ForgeMod>> Find(List<string> ids, string problem)
        {
            if (ids.FirstOrDefault(IsOwn) is { } own)
            {
                throw new PackageException(problem, own);
            }
            var found = ids.Count == 0 ? [] : await forge.FindAsync(ids, cancel);
            return ids.FirstOrDefault(i => !found.Any(f => Same(f.Guid, i))) is { } unknown ? throw new PackageException(problem, unknown) : found;
        }

        // null: only a plugin for the game, and that is there already
        async Task<ForgeVersion?> Version(ForgeMod mod, string? wanted)
        {
            var version = await NamedAsync(mod, () => forge.VersionAsync(mod, Spt, wanted, cancel));
            return installed.Client(mod.Guid) is not null && !version.Files.Any(IsServerFile) ? null : version;
        }

        // one chosen mod may need another chosen one in an older version than the newest
        async Task<List<ForgeNeed>> Settle()
        {
            for (int round = 0; round < 5; round++)
            {
                var needs = await forge.NeedsAsync([.. all.Select(a => (a.Mod.Guid, a.Version.Version))], Spt, g => installed.Server(g) is not null, cancel);
                bool settled = true;
                for (int i = 0; i < all.Count; i++)
                {
                    var (mod, version, needed) = all[i];
                    if (needs.FirstOrDefault(n => Same(n.Guid, mod.Guid)) is not { } need || need.Version is { } same && SameVersion(same, version.Version))
                    {
                        continue;
                    }
                    if (need.Version is null)
                    {
                        throw new PackageException("conflict", mod.Name);
                    }
                    all[i] = (mod, await NamedAsync(mod, () => forge.VersionAsync(mod, Spt, need.Version, cancel)), needed);
                    settled = false;
                }
                if (settled)
                {
                    return needs;
                }
            }
            throw new PackageException("conflict");
        }
    }

    private static bool IsServerFile(string path)
    {
        string file = path.Replace('\\', '/');
        return file.StartsWith("SPT_Runtime/user/mods/", StringComparison.OrdinalIgnoreCase) || file.StartsWith("user/mods/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameVersion(string a, string b) => Same(a.TrimStart('v', 'V').Split('+')[0], b.TrimStart('v', 'V').Split('+')[0]);

    /// <summary>Says in the message which mod it is about.</summary>
    private static PackageException Named(ForgeMod mod, PackageException ex) => ex.Key is "network" or "busy" or "forge" ? ex
        : new PackageException(ex.Key, ex.Detail.Length == 0 ? mod.Name : $"{mod.Name}: {ex.Detail}", ex);

    private static T Named<T>(ForgeMod mod, Func<T> action)
    {
        try { return action(); }
        catch (PackageException ex) { throw Named(mod, ex); }
    }

    private static async Task<T> NamedAsync<T>(ForgeMod mod, Func<Task<T>> action)
    {
        try { return await action(); }
        catch (PackageException ex) { throw Named(mod, ex); }
    }

    private void Check(bool running = false)
    {
        if (Blocked is { } blocked)
        {
            throw new PackageException("blocked-" + blocked);
        }
        if (!running && _running != 0)
        {
            throw new PackageException("running");
        }
        try
        {
            if (ModInstall.Read(Runtime) is not null)
            {
                throw new PackageException("waiting");
            }
        }
        catch (ModInstall.DamagedException ex)
        {
            throw new PackageException("damaged", "", ex);
        }
        catch (IOException ex)
        {
            throw new PackageException("files", ex.Message, ex);
        }
    }

    // ---------- installation ----------

    /// <summary>An installation the end of the server has cut off left files behind, possibly gigabytes.</summary>
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        string work = WorkFolder;
        try
        {
            bool cut = Directory.Exists(work);
            ModInstall.Delete(work);
            if (ModInstall.Read(Runtime) is null)
            {
                ModInstall.Delete(ModInstall.Staged(Runtime));
                if (cut)
                {
                    Status = new InstallStatus("interrupted", Failed: true);
                    logger.Warning("[Authenticator] The server ended while mods were being loaded; nothing was installed.");
                }
            }
        }
        catch (IOException ex)
        {
            logger.Warning($"[Authenticator] {ModInstall.PlanFile(Runtime)}: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    private static string WorkFolder => Path.Combine(ModInstall.Folder(Runtime), "work");

    /// <summary>What waits for the restart, or is being tried out.</summary>
    internal ModInstall.Plan? Waiting
    {
        get
        {
            try { return ModInstall.Read(Runtime); }
            catch (IOException) { return null; }
        }
    }

    /// <summary>The note of an installation that cannot be used; as long as it is there nothing can be installed.</summary>
    public string? Damaged
    {
        get
        {
            try { ModInstall.Read(Runtime); }
            catch (ModInstall.DamagedException) { return ModInstall.PlanFile(Runtime); }
            catch (IOException) { }
            return null;
        }
    }

    public void Discard(string by)
    {
        try
        {
            if (ModInstall.Discard(Runtime))
            {
                Audit("mods_install_cancelled", $"plan.json ({by})");
            }
        }
        catch (IOException ex)
        {
            logger.Warning($"[Authenticator] {ModInstall.PlanFile(Runtime)}: {ex.Message}");
        }
    }

    internal ModInstall.Outcome? Last => ModInstall.Last(Runtime);

    /// <summary>
    /// Loads and stages the plan the owner has confirmed; the page can be closed meanwhile. A mod runs with all rights of
    /// the server, so the password is asked for even where the console lets its visitor in without one.
    /// </summary>
    public async Task StartAsync(InstallPlan plan, string user, string pass)
    {
        Check();
        await password.CheckAsync(user, pass);
        string by = "SIC: " + Http.ForLog(user, 60);
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            throw new PackageException("running");
        }
        try
        {
            Check(running: true); // it took a moment
        }
        catch
        {
            Interlocked.Exchange(ref _running, 0);
            throw;
        }
        Status = new InstallStatus("load", Busy: true);
        Audit("mods_install_started", $"{Names(plan)} ({by})");
        _ = Task.Run(() => RunAsync(plan, by));
    }

    /// <summary>The log of the accounts is worth having, but a full disk must not leave an installation half done.</summary>
    private void Audit(string name, string detail)
    {
        try
        {
            store.Audit(name, null, null, null, detail);
        }
        catch (Exception ex)
        {
            logger.Warning($"[Authenticator] Not written to the account log ({name}, {detail}): {Http.ForLog(ex.Message)}");
        }
    }

    private static string Names(InstallPlan plan) => string.Join(", ", plan.Items.Select(i => $"{i.Mod.Name} {i.Version.Version} [{i.Mod.Guid}]"));

    private async Task RunAsync(InstallPlan plan, string by)
    {
        string work = WorkFolder, staged = ModInstall.Staged(Runtime);
        bool announced = false;
        try
        {
            ModInstall.Delete(work);
            ModInstall.Delete(staged);
            if (Directory.Exists(work) || Directory.Exists(staged))
            {
                throw new PackageException("files", staged);
            }
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(staged);
            if (new DriveInfo(work).AvailableFreeSpace < plan.Size + ModPackage.MaxUnpacked)
            {
                throw new PackageException("space");
            }
            bool hasGame = HasGame;
            foreach (var item in plan.Items)
            {
                string archive = Path.Combine(work, "package");
                long shown = -1;
                try
                {
                    await forge.LoadAsync(item.Version, archive, done =>
                    {
                        long percent = done * 100 / item.Version.Size;
                        if (percent != shown)
                        {
                            shown = percent;
                            Status = new InstallStatus("load", $"{item.Mod.Name} {percent} %", Busy: true);
                        }
                    }, CancellationToken.None);
                    Status = new InstallStatus("unpack", item.Mod.Name, Busy: true);
                    await ModPackage.UnpackAsync(archive, work, staged, item.Content, Runtime, hasGame, CancellationToken.None);
                }
                catch (PackageException ex)
                {
                    throw new PackageException(ex.Key, ex.Detail.Length == 0 ? item.Mod.Name : $"{item.Mod.Name}: {ex.Detail}", ex);
                }
                File.Delete(archive);
            }
            var ready = new ModInstall.Plan(Guid.NewGuid().ToString("N"), by, DateTime.UtcNow, ModInstall.Ready,
                plan.Items.Select(i => new ModInstall.Package(i.Mod.Guid, i.Mod.Name, i.Version.Version, i.Content.Units)).ToList());
            ModInstall.Announce(Runtime, ready);
            announced = true;
            Audit("mods_install_ready", $"{ready.Mods} ({by})");
            logger.Warning($"[Authenticator] New mods are ready ({ready.Mods}, by {by}); the server restarts with them.");
            Status = null; // from here on the page shows the plan itself
            ConsoleChannel.WriteLine(ModInstall.Message + JsonSerializer.Serialize(new { id = ready.Id }));
        }
        catch (Exception ex)
        {
            var problem = ex as PackageException ?? new PackageException("files", Http.ForLog(ex.Message), ex);
            if (announced)
            {
                // nobody was told, so it must not wait for some later start
                Withdraw();
            }
            else
            {
                ModInstall.Delete(staged);
            }
            Status = new InstallStatus(problem.Key, problem.Detail, Failed: true);
            Audit("mods_install_failed", $"{problem.Message} ({by})");
            logger.Error($"[Authenticator] The mods were not installed ({problem.Message}); nothing was changed.");
        }
        finally
        {
            ModInstall.Delete(work);
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private void Withdraw()
    {
        try
        {
            ModInstall.Cancel(Runtime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warning($"[Authenticator] {ModInstall.PlanFile(Runtime)}: {ex.Message}");
        }
    }

    /// <summary>Takes back a plan before the restart.</summary>
    public bool Cancel(string by)
    {
        try
        {
            string mods = Waiting?.Mods ?? "";
            if (!ModInstall.Cancel(Runtime))
            {
                return false;
            }
            Audit("mods_install_cancelled", $"{mods} ({by})");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Forget() => Status = Status is { Busy: true } ? Status : null;
}
