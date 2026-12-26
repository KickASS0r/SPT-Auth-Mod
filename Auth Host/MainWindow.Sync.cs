using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SptAuth.Shared;
using SptAuth.Sync;

namespace SptAuth.Host;

/// <summary>
/// Mod sync of SPT AUTH (replaces NarcoNet), host side:
/// - live view: SptAuth.Server reports every client sync as "[Console] @json sync {...}"; the card bottom right shows itself.
/// - rules: sync.json of SptAuth.Server, per mod for players and headless clients; the server reads it on the next sync.
/// - headless folders: synced locally from the game folder before a headless starts (hard links where possible).
/// </summary>
public partial class MainWindow
{
    private string SyncConfigFile => Path.Combine(ServerModsFolder, "SptAuth.Server", "sync.json");
    private string GameRoot => Directory.GetParent(RuntimeFolder.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? RuntimeFolder;
    private static readonly HashCache SyncHashes = new();

    // ---------- live view ----------

    private sealed class SyncView
    {
        public string Name = "", Ip = "", Profile = "", File = "", State = "start";
        public int Files, SentFiles;
        public long Bytes, SentBytes;
        public double Rate, Seconds;
        public DateTime? Ended;
        public DateTime Reported;
        public required TextBlock Head, Current, Stats;
        public required ProgressBar Bar;
        public required Border Card;
    }

    private readonly Dictionary<string, SyncView> _syncViews = new();
    private DispatcherTimer? _syncTimer;

    private void WireSync()
    {
        SyncButton.Click += (_, _) => ShowSync();
        SyncOverlayClose.Click += (_, _) => SyncOverlay.IsVisible = false;
        SyncSaveButton.Click += (_, _) => SaveSync();
        SyncRefreshButton.Click += (_, _) => LoadSync();
        CloseSyncButton.Click += (_, _) => HideModal();
        SyncSearchBox.TextChanged += (_, _) => RenderSyncList();
    }

    private void LocalizeSync()
    {
        SyncButton.Content = Text.T("syncButton");
        SyncTitle.Text = Text.T("syncButton");
        SyncSearchBox.Watermark = Text.T("search");
        SyncEnabledBox.Content = Text.T("syncEnabled");
        SyncRequiredBox.Content = Text.T("syncRequired");
        SyncDeleteBox.Content = Text.T("syncDelete");
        SyncNameTitle.Text = Text.T("syncName");
        SyncSizeTitle.Text = Text.T("syncSize");
        SyncPlayerTitle.Text = Text.T("syncPlayer");
        SyncHeadlessTitle.Text = Text.T("syncHeadlessCol");
        SyncIgnoreExpander.Header = Text.T("syncIgnore");
        SyncRefreshButton.Content = Text.T("refresh");
        SyncSaveButton.Content = Text.T("save");
        CloseSyncButton.Content = Text.T("close");
        SyncOverlayTitle.Text = Text.T("syncLive");
    }

    private void OnSyncEvent(JsonElement e)
    {
        string Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        double Num(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetDouble(out var n) && double.IsFinite(n) ? Math.Clamp(n, 0, 1e15) : 0;
        if (e.ValueKind != JsonValueKind.Object) return;
        string id = Str("id");
        if (id.Length == 0) return;
        string state = Str("state");
        if (!_syncViews.TryGetValue(id, out var view))
        {
            if (state is "done" or "cancel" or "failed" && Num("sentFiles") == 0) return;
            view = NewSyncView();
            _syncViews[id] = view;
            SyncOverlayList.Children.Add(view.Card);
        }
        view.Name = Str("name"); view.Ip = Str("ip"); view.Profile = Str("profile"); view.File = Str("file"); view.State = state;
        view.Files = (int)Math.Min(int.MaxValue, Num("files")); view.Bytes = (long)Num("bytes");
        view.SentFiles = (int)Math.Min(int.MaxValue, Num("sentFiles")); view.SentBytes = (long)Num("sentBytes");
        view.Rate = Num("rate"); view.Seconds = Num("seconds");
        view.Reported = DateTime.Now;
        view.Ended = state is "done" or "cancel" or "failed" ? view.Reported : null;
        if (state == "start") SyncOverlay.IsVisible = true; // a new sync always shows the card, even after it was closed
        RenderSyncView(view);
        _syncTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => SweepSyncViews());
        _syncTimer.Start();
    }

    private SyncView NewSyncView()
    {
        var head = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Brush("Heading"), TextTrimming = TextTrimming.CharacterEllipsis };
        var current = new TextBlock { FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 8, MinHeight = 8, Foreground = AppTheme.Brush("Accent"), Background = AppTheme.Brush("Raised") };
        var stats = new TextBlock { FontSize = 12, Foreground = AppTheme.Brush("Text"), TextWrapping = TextWrapping.Wrap };
        var card = new Border { Child = new StackPanel { Spacing = 5, Children = { head, current, bar, stats } } };
        return new SyncView { Head = head, Current = current, Bar = bar, Stats = stats, Card = card };
    }

    private static void RenderSyncView(SyncView v)
    {
        v.Head.Text = $"{v.Name}  ·  {v.Ip}" + (v.Profile == "headless" ? "  ·  headless" : "");
        v.Current.Text = v.State switch
        {
            "done" => Text.F("syncDone", (int)v.Seconds),
            "cancel" => Text.T("syncCancelled"),
            "failed" => Text.T("syncFailed"),
            _ => v.File.Length > 0 ? v.File : Text.T("syncWaiting"),
        };
        v.Bar.Value = v.Bytes > 0 ? Math.Min(1, (double)v.SentBytes / v.Bytes) : v.State == "done" ? 1 : 0;
        string stats = SyncRules.FormatBytes(v.SentBytes) + " / " + SyncRules.FormatBytes(v.Bytes) + "  ·  " + Text.F("syncFiles", v.SentFiles, v.Files);
        if (v.Ended is null && v.Rate > 0)
        {
            stats += "  ·  " + SyncRules.FormatBytes((long)v.Rate) + "/s";
            if (SyncRules.TimeLeft(v.Bytes - v.SentBytes, v.Rate) is { } left) stats += "  ·  " + Text.F("syncLeft", left);
        }
        v.Stats.Text = stats;
    }

    private void SweepSyncViews()
    {
        // the server ends a sync it hears nothing of after a minute; a card without any news for longer lost that message
        foreach (var (id, view) in _syncViews.ToList())
            if (DateTime.Now - view.Reported > (view.Ended is null ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(8)))
            {
                _syncViews.Remove(id);
                SyncOverlayList.Children.Remove(view.Card);
            }
        if (_syncViews.Count == 0)
        {
            SyncOverlay.IsVisible = false;
            _syncTimer?.Stop();
        }
    }

    /// <summary>The server ended: nothing reports the end of its transfers any more.</summary>
    private void ClearSyncViews()
    {
        _syncViews.Clear();
        SyncOverlayList.Children.Clear();
        SyncOverlay.IsVisible = false;
        _syncTimer?.Stop();
    }

    // ---------- rules (sync.json) ----------

    private sealed class SyncEntry
    {
        public required string Path;
        public required bool Folder;
        public long Size;
        public bool Ignored;
        public required CheckBox Player, Headless;
    }

    private SyncConfig _syncConfig = SyncConfig.Default();
    private List<SyncEntry> _syncEntries = [];
    private int _syncLoad;
    private bool _syncBroken, _syncLocked;

    private void ShowSync()
    {
        if (DialogOpen) return;
        ShowPanel(SyncPanel);
        LoadSync();
    }

    private async void LoadSync()
    {
        int generation = ++_syncLoad;
        SyncStatus.Text = "";
        SyncStatus.Tag = null;
        _syncBroken = _syncLocked = false;
        try { _syncConfig = File.Exists(SyncConfigFile) ? SyncConfig.Load(SyncConfigFile) : SyncConfig.Default(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // damaged: "Save" writes a new one and keeps the old. In use or not readable: the rules in it may be fine
            _syncBroken = ex is JsonException;
            _syncLocked = !_syncBroken;
            SyncStatus.Text = Text.F(_syncBroken ? "syncBroken" : "syncLocked", ex.Message);
            _syncConfig = SyncConfig.Default();
        }
        var config = _syncConfig;
        SyncEnabledBox.IsChecked = config.Enabled;
        SyncRequiredBox.IsChecked = config.Required;
        SyncDeleteBox.IsChecked = config.DeleteRemoved;
        SyncIgnoreBox.Text = string.Join(Environment.NewLine, config.Ignore);
        var folders = SyncRules.SyncFolders(config.Paths);
        SyncInfo.Text = Text.F("syncInfo", GameRoot, string.Join(", ", folders));
        var rejected = SyncRules.RejectedFolders(config.Paths);
        SyncWarningBox.IsVisible = rejected.Count > 0;
        SyncWarningText.Text = rejected.Count > 0 ? Text.F("syncRejected", ShortList(rejected), string.Join(", ", SyncRules.AllowedRoots)) : "";
        bool modThere = Directory.Exists(Path.Combine(ServerModsFolder, "SptAuth.Server"));
        bool gameThere = Directory.Exists(Path.Combine(GameRoot, "BepInEx"));
        SyncSaveButton.IsEnabled = modThere && !_syncLocked;
        if (!modThere) SyncStatus.Text = Text.T("syncNoMod");
        else if (!gameThere) SyncStatus.Text = Text.T("syncNoGame");

        string root = GameRoot;
        var found = await Task.Run(() =>
        {
            var list = new List<(string Path, bool Folder, long Size)>();
            foreach (var folder in folders)
            {
                string dir = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(dir)) continue;
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    string relative = folder + "/" + entry.Name;
                    long size = entry is FileInfo f ? f.Length : SyncRules.Enumerate(root, relative).Sum(x => x.Info.Length);
                    list.Add((relative, entry is DirectoryInfo, size));
                }
            }
            return list.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
        });
        if (generation != _syncLoad) return;
        var player = config.Profile("player").Exclude;
        var headless = config.Profile("headless").Exclude;
        _syncEntries = found.Select(x => new SyncEntry
        {
            Path = x.Path,
            Folder = x.Folder,
            Size = x.Size,
            Ignored = SyncRules.Matches(x.Path, config.Ignore),
            Player = Box(x.Path, player),
            Headless = Box(x.Path, headless),
        }).ToList();
        RenderSyncList();
    }

    /// <summary>Checked = handed out. An entry excluded by a wildcard pattern (not its own exact path) stays as the pattern says.</summary>
    private static CheckBox Box(string path, List<string> exclude)
    {
        bool exact = exclude.Any(p => Same(p, path));
        bool excluded = SyncRules.Matches(path, exclude);
        var box = new CheckBox { IsChecked = !excluded, HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 0 };
        if (excluded && !exact)
        {
            box.IsEnabled = false;
            ToolTip.SetTip(box, Text.F("syncByPattern", exclude.First(p => SyncRules.Matches(path, [p]))));
        }
        return box;
    }

    private static bool Same(string pattern, string path) =>
        string.Equals(pattern.Replace('\\', '/').Trim().Trim('/'), path, StringComparison.OrdinalIgnoreCase);

    private void RenderSyncList()
    {
        string filter = SyncSearchBox.Text?.Trim() ?? "";
        SyncList.Children.Clear();
        foreach (var e in _syncEntries)
        {
            if (filter.Length > 0 && !e.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            (e.Player.Parent as Panel)?.Children.Remove(e.Player);
            (e.Headless.Parent as Panel)?.Children.Remove(e.Headless);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,110,110,110"), ColumnSpacing = 10, Margin = new Avalonia.Thickness(18, 3) };
            var name = new TextBlock
            {
                Text = e.Path[(e.Path.LastIndexOf('/') + 1)..] + (e.Folder ? "/" : ""),
                FontSize = 15,
                Foreground = AppTheme.Brush(e.Ignored ? "Muted" : "Heading"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(name, e.Path);
            var size = new TextBlock { Text = SyncRules.FormatBytes(e.Size), FontSize = 13, Foreground = AppTheme.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(size, 1);
            row.Children.Add(name);
            row.Children.Add(size);
            if (e.Ignored)
            {
                var label = new TextBlock { Text = Text.T("syncIgnored"), FontSize = 13, Foreground = AppTheme.Brush("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(label, 2);
                Grid.SetColumnSpan(label, 2);
                row.Children.Add(label);
            }
            else
            {
                Grid.SetColumn(e.Player, 2);
                Grid.SetColumn(e.Headless, 3);
                row.Children.Add(e.Player);
                row.Children.Add(e.Headless);
            }
            SyncList.Children.Add(row);
        }
        int player = _syncEntries.Count(e => !e.Ignored && e.Player.IsChecked == true);
        int headless = _syncEntries.Count(e => !e.Ignored && e.Headless.IsChecked == true);
        if (SyncStatus.Text is null or "" || SyncStatus.Tag as string == "summary")
        {
            SyncStatus.Text = Text.F("syncSummary", _syncEntries.Count, player, headless);
            SyncStatus.Tag = "summary";
        }
    }

    private void SaveSync()
    {
        var config = _syncConfig;
        config.Enabled = SyncEnabledBox.IsChecked == true;
        config.Required = SyncRequiredBox.IsChecked == true;
        config.DeleteRemoved = SyncDeleteBox.IsChecked == true;
        config.Ignore = (SyncIgnoreBox.Text ?? "").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (kind, pick) in new (string, Func<SyncEntry, CheckBox>)[] { ("player", e => e.Player), ("headless", e => e.Headless) })
        {
            var profile = config.Profile(kind);
            // keep the patterns that are not one of the entries with boxes (an ignored one has none), then add every unticked entry
            var keep = profile.Exclude.Where(p => !_syncEntries.Any(e => !e.Ignored && Same(p, e.Path))).ToList();
            keep.AddRange(_syncEntries.Where(e => !e.Ignored && pick(e).IsEnabled && pick(e).IsChecked != true).Select(e => e.Path));
            profile.Exclude = keep;
            config.Profiles[kind] = profile;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SyncConfigFile)!);
            if (_syncBroken && File.Exists(SyncConfigFile)) File.Copy(SyncConfigFile, SyncConfigFile + ".broken", overwrite: true);
            _syncBroken = false;
            config.Save(SyncConfigFile);
            SyncStatus.Tag = null;
            SyncStatus.Text = Text.T("syncSaved");
            _incoming.Enqueue(("[Host] sync.json: " + Text.T("syncSaved"), LineKind.Host, null, DateTime.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SyncStatus.Tag = null;
            SyncStatus.Text = Text.F("syncSaveFailed", ex.Message);
        }
    }

    // ---------- headless folders ----------

    /// <summary>Copies game files a headless folder lacks (NLog); a failure is only a warning, the start goes on.</summary>
    private void EnsureHeadlessGameFiles(string folder, HeadlessSetting? setting)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        try
        {
            int copied = Headless.EnsureGameFiles(GameRoot, folder);
            if (copied > 0 && setting != null) HeadlessLine(setting, Text.F("hlGameFiles", copied, string.Join(", ", Headless.GameFolders)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (setting != null) HeadlessLine(setting, Text.F("hlGameFilesFailed", ex.Message), LineKind.Warning);
        }
    }

    /// <summary>Brings a headless folder to the files the server hands out to headless clients. Never stops the start.</summary>
    private async Task SyncHeadlessFolder(HeadlessSetting setting)
    {
        if (!File.Exists(SyncConfigFile) || string.IsNullOrEmpty(setting.Folder) || !Directory.Exists(setting.Folder)) return;
        string root = GameRoot;
        if (string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.GetFullPath(setting.Folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var config = SyncConfig.Load(SyncConfigFile);
            if (!config.Enabled || !Directory.Exists(Path.Combine(root, "BepInEx"))) return;
            HeadlessLine(setting, Text.T("hlSyncing"));
            var (fetched, bytes, removed, skipped) = await Task.Run(() => LocalSync(root, setting.Folder, config));
            if (fetched + removed > 0) HeadlessLine(setting, Text.F("hlSynced", fetched, SyncRules.FormatBytes(bytes), removed));
            if (skipped.Count > 0) HeadlessLine(setting, Text.F("hlSyncSkipped", ShortList(skipped)), LineKind.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            HeadlessLine(setting, Text.F("hlSyncFailed", ex.Message), LineKind.Warning);
        }
    }

    /// <summary>Same rules as for players, profile "headless"; files come from the game folder as hard links (copies across drives).</summary>
    private static (int Fetched, long Bytes, int Removed, List<string> Skipped) LocalSync(string root, string folder, SyncConfig config)
    {
        var manifest = SyncRules.BuildManifest(root, config, "headless", SyncHashes);
        var plan = SyncRules.Plan(manifest, folder, SyncHashes);
        foreach (var file in plan.Download)
        {
            string source = SyncRules.SafeCombine(root, file.Path) ?? throw new InvalidDataException(file.Path);
            string target = SyncRules.SafeCombine(folder, file.Path) ?? throw new InvalidDataException(file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // never write into an existing file: it may be a hard link to the player's own game file
            if (File.Exists(target))
            {
                File.SetAttributes(target, FileAttributes.Normal);
                File.Delete(target);
            }
            if (!Headless.CreateHardLink(target, source, IntPtr.Zero))
            {
                string temporary = target + ".sptauth-tmp";
                File.Copy(source, temporary, overwrite: true);
                File.Move(temporary, target, overwrite: true);
            }
        }
        if (plan.Remove.Count > 0)
        {
            string backup = Path.Combine(folder, "SptAuth-sync", "backup", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            foreach (var relative in plan.Remove)
            {
                string? full = SyncRules.SafeCombine(folder, relative);
                if (full is null || !File.Exists(full)) continue;
                string target = Path.Combine(backup, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(full, target, overwrite: true);
            }
        }
        return (plan.Download.Count, plan.DownloadBytes, plan.Remove.Count, manifest.Skipped);
    }

    /// <summary>Free text of a file, made safe to show: one line, no control characters, not longer than the window.</summary>
    private static string ShortList(List<string> entries) =>
        string.Join(", ", entries.Take(8).Select(e => ConsoleChannel.Clean(e.Length > 60 ? e[..60] + "…" : e))) + (entries.Count > 8 ? " …" : "");
}
