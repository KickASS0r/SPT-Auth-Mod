using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace SptAuth.Host;

/// <summary>
/// Headless view (only when fika-server is installed): one card per Fika headless profile with
/// its game folder, Fika's state (ready / in raid / not connected), memory and CPU, start / stop / restart, folder
/// choice, a new hard-linked game folder (from the player's game for the first client), "Set up" (missing headless parts,
/// service token from the Authenticator into HeadlessConfig.json) and delete.
/// Options: start with the server, restart when a client ends, Fika's restartAfterAmountOfRaids.
/// </summary>
public partial class MainWindow
{
    private sealed class HeadlessCard
    {
        public required Border Dot;
        public required TextBlock State;
        public required TextBlock Usage;
        public required TextBlock Folder;
        public required Button Start, Stop, Restart, Setup, Clone, Log, Delete;
    }

    private static readonly Version AuthenticatorTokens = new(0, 7, 0);
    private readonly Dictionary<string, HeadlessRun> _headless = [];
    private readonly Dictionary<string, HeadlessCard> _headlessCards = [];
    private Dictionary<string, Headless.Online>? _online;
    private List<Headless.Profile> _headlessProfiles = [];
    private DateTime _onlineAt;
    private bool _onlineBusy;
    private bool _headlessBusy;

    private bool HasFika => Headless.HasFika(RuntimeFolder);

    private void WireHeadless()
    {
        HeadlessButton.Click += (_, _) => ShowHeadless();
        CloseHeadlessButton.Click += (_, _) => HideModal();
        HeadlessRefreshButton.Click += async (_, _) => { RenderHeadless(); await RefreshOnline(force: true); };
        HeadlessAddButton.Click += async (_, _) => await AddHeadlessProfile();
        HeadlessPluginButton.Click += async (_, _) => await MovePluginOut();
        HeadlessWithServerBox.IsCheckedChanged += (_, _) =>
        {
            _settings.HeadlessWithServer = HeadlessWithServerBox.IsChecked == true;
            _settings.Save();
        };
        HeadlessRestartBox.IsCheckedChanged += (_, _) =>
        {
            _settings.HeadlessRestart = HeadlessRestartBox.IsChecked == true;
            _settings.Save();
        };
        HeadlessRaidsSave.Click += (_, _) =>
        {
            if (!int.TryParse(HeadlessRaidsBox.Text?.Trim(), out var raids) || raids < 0 || raids > 100)
            {
                HeadlessStatus.Text = Text.T("hlRaidsBad");
                return;
            }
            var error = Headless.SetFikaNumber(RuntimeFolder, "restartAfterAmountOfRaids", raids);
            HeadlessStatus.Text = error is null ? Text.F("hlRaidsSaved", raids) : error;
        };
        Closed += (_, _) => { foreach (var run in _headless.Values) run.Stop(); };
    }

    private void LocalizeHeadless()
    {
        HeadlessButton.Content = Text.T("headless");
        HeadlessTitle.Text = Text.T("headless");
        HeadlessWithServerBox.Content = Text.T("hlWithServer");
        HeadlessRestartBox.Content = Text.T("hlRestart");
        HeadlessRaidsLabel.Text = Text.T("hlRaids");
        HeadlessRaidsSave.Content = Text.T("hlSave");
        HeadlessAddButton.Content = Text.T("hlAdd");
        HeadlessRefreshButton.Content = Text.T("refresh");
        HeadlessPluginText.Text = Text.T("hlPluginInGame");
        HeadlessPluginButton.Content = Text.T("hlPluginMove");
        CloseHeadlessButton.Content = Text.T("close");
        ToolTip.SetTip(HeadlessButton, Text.T("hlHint"));
        ToolTip.SetTip(HeadlessAddButton, Text.T("hlAddHint"));
        ToolTip.SetTip(HeadlessRaidsBox, Text.T("hlRaidsHint"));
    }

    private void UpdateHeadlessButton()
    {
        HeadlessButton.IsVisible = HasFika;
    }

    // ---------- panel ----------

    private void ShowHeadless()
    {
        if (DialogOpen) return;
        HeadlessWithServerBox.IsChecked = _settings.HeadlessWithServer;
        HeadlessRestartBox.IsChecked = _settings.HeadlessRestart;
        HeadlessRaidsBox.Text = Headless.FikaNumber(RuntimeFolder, "restartAfterAmountOfRaids")?.ToString() ?? "";
        HeadlessStatus.Text = "";
        RenderHeadless();
        ShowPanel(HeadlessPanel);
        _ = RefreshOnline(force: true);
    }

    private HeadlessSetting SettingFor(string profileId)
    {
        var setting = _settings.Headless.FirstOrDefault(h => h.ProfileId == profileId);
        if (setting != null) return setting;
        setting = new HeadlessSetting { ProfileId = profileId };
        _settings.Headless.Add(setting);
        return setting;
    }

    private void RenderHeadless()
    {
        _headlessProfiles = Headless.Profiles(RuntimeFolder);
        HeadlessList.Children.Clear();
        _headlessCards.Clear();
        int cpus = Environment.ProcessorCount;
        long ramGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1L << 30);
        HeadlessMachine.Text = Text.F("hlMachine", ramGb, cpus);
        if (_headlessProfiles.Count == 0)
        {
            HeadlessList.Children.Add(Muted(Text.T("hlNone")));
            UpdateHeadlessCards();
            return;
        }
        foreach (var profile in _headlessProfiles) HeadlessList.Children.Add(HeadlessCardFor(profile));
        UpdateHeadlessCards();
    }

    private Control HeadlessCardFor(Headless.Profile profile)
    {
        var setting = SettingFor(profile.Id);
        var card = new HeadlessCard
        {
            Dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
            State = new TextBlock { FontSize = 13, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
            Usage = new TextBlock { FontSize = 13, Foreground = AppTheme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center },
            Folder = new TextBlock { FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
            Start = SmallButton(Text.T("start"), primary: true),
            Stop = SmallButton(Text.T("stop")),
            Restart = SmallButton(Text.T("restart")),
            Setup = SmallButton(Text.T("hlSetup")),
            Clone = SmallButton(Text.T("hlClone")),
            Log = SmallButton(Text.T("hlLog")),
            Delete = SmallButton(Text.T("hlDelete")),
        };
        _headlessCards[profile.Id] = card;
        var choose = SmallButton(Text.T("hlFolder"));
        var rename = SmallButton(Text.T("hlRename"));
        rename.Click += async (_, _) => await RenameHeadless(profile);
        ToolTip.SetTip(rename, Text.T("hlRenameHint"));
        var auto = new CheckBox { Content = Text.T("hlAuto"), IsChecked = setting.AutoStart, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        auto.IsCheckedChanged += (_, _) => { setting.AutoStart = auto.IsChecked == true; _settings.Save(); };

        card.Start.Click += async (_, _) => await StartHeadless(setting);
        card.Stop.Click += async (_, _) => await StopHeadless(setting, ask: true);
        card.Restart.Click += async (_, _) =>
        {
            if (await StopHeadless(setting, ask: true)) await StartHeadless(setting);
        };
        choose.Click += async (_, _) => await ChooseHeadlessFolder(setting);
        card.Setup.Click += async (_, _) => await SetUpHeadless(setting, profile);
        card.Clone.Click += async (_, _) => await CloneHeadlessFolder(setting);
        card.Log.Click += (_, _) =>
        {
            var log = Path.Combine(setting.Folder, "BepInEx", "LogOutput.log");
            Open(File.Exists(log) ? log : setting.Folder);
        };
        card.Delete.Click += async (_, _) => await DeleteHeadless(setting, profile);
        ToolTip.SetTip(card.Delete, Text.T("hlDeleteHint"));
        ToolTip.SetTip(card.Setup, Text.T("hlSetupHint"));
        ToolTip.SetTip(card.Clone, Text.T("hlCloneHint"));
        ToolTip.SetTip(auto, Text.T("hlAutoHint"));

        return new Border
        {
            Background = AppTheme.Brush("Raised"),
            BorderBrush = AppTheme.Brush("Line"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                        Children =
                        {
                            card.Dot,
                            new StackPanel
                            {
                                [Grid.ColumnProperty] = 1,
                                Children =
                                {
                                    new SelectableTextBlock { Text = profile.Name + "   " + profile.Id, FontSize = 15, Foreground = AppTheme.Brush("Heading") },
                                    card.State,
                                },
                            },
                            Column(card.Usage, 2),
                        },
                    },
                    card.Folder,
                    new WrapPanel
                    {
                        Children = { Spaced(card.Start), Spaced(card.Stop), Spaced(card.Restart), Spaced(choose), Spaced(card.Clone), Spaced(card.Setup), Spaced(card.Log), Spaced(rename), Spaced(card.Delete), Spaced(auto) },
                    },
                },
            },
        };
    }

    private static Button SmallButton(string text, bool primary = false)
    {
        var button = SideButton(text, primary);
        button.Padding = new Thickness(12, 6);
        button.MinWidth = 0;
        button.FontSize = 13;
        return button;
    }

    /// <summary>Card texts and buttons from the processes and Fika's answer; called every second while the panel is open.</summary>
    private void UpdateHeadlessCards()
    {
        bool serverUp = _server.Running && _state == State.Running;
        HeadlessPluginNotice.IsVisible = PluginInGame;
        HeadlessPluginButton.IsEnabled = !_headlessBusy;
        foreach (var profile in _headlessProfiles)
        {
            if (!_headlessCards.TryGetValue(profile.Id, out var card)) continue;
            var setting = SettingFor(profile.Id);
            _headless.TryGetValue(profile.Id, out var run);
            bool hasFolder = setting.Folder.Length > 0 && Directory.Exists(setting.Folder);
            var info = hasFolder ? Headless.Inspect(setting.Folder) : null;
            bool ours = run?.Running == true;
            int foreign = !ours && hasFolder ? CountForeign(setting.Folder) : 0;
            Headless.Online? online = null;
            _online?.TryGetValue(profile.Id, out online);

            string state;
            string colour;
            if (run?.Preparing == true) { state = Text.T("hlPreparing"); colour = "#C69026"; }
            else if (online is { Players: > 0 }) { state = Text.F("hlInRaid", online.Players); colour = "#C69026"; }
            else if (online is { Ready: true }) { state = Text.T("hlReady"); colour = "#57AB5A"; }
            else if (ours) { state = Text.T("hlLoading"); colour = "#539BF5"; }
            else if (foreign > 0) { state = Text.T("hlForeign"); colour = "#539BF5"; }
            else { state = Text.T("hlOff"); colour = "#6E7681"; }
            if (!serverUp && !ours) state += "  ·  " + Text.T("hlServerOff");
            card.State.Text = state;
            card.Dot.Background = new SolidColorBrush(Color.Parse(colour));
            card.Usage.Text = run?.Usage() is { } u ? $"RAM {u.Bytes / 1048576.0 / 1024:0.00} GB  ·  CPU {u.Cpu:0} %" : "";

            string folderText = !hasFolder ? Text.T("hlNoFolder")
                : info is { HasGame: false } ? setting.Folder + "  ·  " + Text.T("hlNoGame")
                : info is { HasManager: false } ? setting.Folder + "  ·  " + Text.T("hlNoManager")
                : info is { HasPlugin: false } ? setting.Folder + "  ·  " + Text.T("hlNoPlugin")
                : setting.Folder + "  ·  " + (info?.ProfileId is null ? Text.T("hlNotSetUp") : Text.T("hlSetUpDone"));
            card.Folder.Text = folderText;

            bool ready = hasFolder && info is { HasGame: true, HasManager: true, HasPlugin: true, ProfileId: not null };
            card.Start.IsEnabled = serverUp && ready && !ours && foreign == 0 && !_headlessBusy;
            card.Stop.IsEnabled = ours;
            card.Restart.IsEnabled = ours && run?.Preparing != true;
            card.Setup.IsEnabled = serverUp && info is { HasGame: true } && !ours && !_headlessBusy;
            // a card without a folder of its own copies another client's folder or the game folder
            card.Clone.IsEnabled = !_headlessBusy && CloneSourceFor(setting) != null;
            card.Delete.IsEnabled = !_headlessBusy;
            card.Log.IsEnabled = hasFolder;
        }
    }

    private static int CountForeign(string folder)
    {
        var list = Headless.GameProcesses(folder);
        foreach (var p in list) p.Dispose();
        return list.Count;
    }

    /// <summary>Asks Fika which headless clients are connected (every few seconds while needed).</summary>
    private async Task RefreshOnline(bool force = false)
    {
        if (_onlineBusy || !HasFika) return;
        if (!force && DateTime.Now - _onlineAt < TimeSpan.FromSeconds(4)) return;
        _onlineBusy = true;
        try
        {
            _online = _server.Running && _state == State.Running ? await Headless.OnlineAsync(RuntimeFolder) : null;
            _onlineAt = DateTime.Now;
            if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
        }
        finally
        {
            _onlineBusy = false;
        }
    }

    /// <summary>Every second from Tick: headless part of the status line, card refresh.</summary>
    private string HeadlessTick()
    {
        if (_headless.Count == 0 && !HeadlessPanel.IsVisible) return "";
        if (HeadlessPanel.IsVisible || _headless.Values.Any(r => r.Running)) _ = RefreshOnline();
        if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
        int running = _headless.Values.Count(r => r.Running);
        if (running == 0) return "";
        long bytes = _headless.Values.Sum(r => r.Game is { HasExited: false } g ? SafeMemory(g) : 0);
        return "  ·  " + Text.F("hlStatus", running, bytes / 1048576.0 / 1024);
    }

    private static long SafeMemory(System.Diagnostics.Process process)
    {
        try { process.Refresh(); return process.WorkingSet64; } catch { return 0; }
    }

    // ---------- start and stop ----------

    private void HeadlessLine(HeadlessSetting setting, string text, LineKind kind = LineKind.Host)
    {
        string name = _headlessProfiles.FirstOrDefault(p => p.Id == setting.ProfileId)?.Name ?? setting.ProfileId;
        _incoming.Enqueue(($"[Headless {name}] {text}", kind, null, DateTime.Now));
    }

    private async Task StartHeadless(HeadlessSetting setting)
    {
        if (!_server.Running || _state != State.Running) return;
        if (_headless.TryGetValue(setting.ProfileId, out var old) && old.Running)
        {
            if (!old.UserStop) return;
            // stopped (server restart), but its mod sync still copies: start as soon as that has ended
            int stops = old.Stops;
            while (old.Running && old.Stops == stops) await Task.Delay(200);
            if (old.Stops != stops || !_server.Running || _state != State.Running) return;
            // somebody else waited too and was faster
            if (_headless.TryGetValue(setting.ProfileId, out var current) && current != old && current.Running) return;
        }
        if (_headlessProfiles.Count == 0) _headlessProfiles = Headless.Profiles(RuntimeFolder);
        if (CountForeign(setting.Folder) > 0)
        {
            HeadlessLine(setting, Text.T("hlForeign"), LineKind.Warning);
            return;
        }
        var run = new HeadlessRun { Setting = setting, Preparing = true };
        if (old != null) run.QuickEnds.AddRange(old.QuickEnds);
        _headless[setting.ProfileId] = run;
        HeadlessLine(setting, Text.F("hlStarting", setting.Folder));
        if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
        try { await PrepareAndStart(run); }
        finally
        {
            run.Preparing = false;
            if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
        }
    }

    private async Task PrepareAndStart(HeadlessRun run)
    {
        var setting = run.Setting;
        EnsureHeadlessGameFiles(setting.Folder, setting);
        try { Headless.SkipSeasonIntro(setting.Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { HeadlessLine(setting, ex.Message, LineKind.Warning); }
        // same client mods as the server hands out (replaces NarcoNet inside the headless client)
        await SyncHeadlessFolder(setting);
        // stopped meanwhile, or the server is gone
        if (run.UserStop || !_server.Running || _state != State.Running) return;
        var error = await run.StartAsync(
            text => HeadlessLine(setting, text),
            code => Dispatcher.UIThread.Post(() => OnHeadlessExited(run, code)));
        if (error != null)
        {
            HeadlessLine(setting, error, LineKind.Error);
            Notify(Text.T("hlTitle"), error, problem: true);
        }
        else if (!run.UserStop)
        {
            HeadlessLine(setting, Text.F("hlStarted", run.Game?.Id));
        }
    }

    private async Task<bool> StopHeadless(HeadlessSetting setting, bool ask)
    {
        if (!_headless.TryGetValue(setting.ProfileId, out var run) || !run.Running) return true;
        if (ask && _online?.TryGetValue(setting.ProfileId, out var online) == true && online.Players > 0
            && !await Confirm(Text.T("hlStopRaid"), Text.F("hlStopRaidText", online.Players), Text.T("stop")))
            return false;
        run.Stop();
        HeadlessLine(setting, Text.T("hlStopped"));
        if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
        return true;
    }

    private void StopAllHeadless()
    {
        foreach (var run in _headless.Values.Where(r => r.Running).ToList())
        {
            run.Stop();
            HeadlessLine(run.Setting, Text.T("hlStopped"));
        }
    }

    private void OnHeadlessExited(HeadlessRun run, int code)
    {
        Flush();
        var setting = run.Setting;
        var lived = DateTime.Now - run.StartedAt;
        run.Release();
        if (run.UserStop || !_server.Running || _state != State.Running || _closeAllowed)
        {
            if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
            return;
        }
        // Fika ends a headless client on purpose after N raids; only quick ends in a row count as a crash loop
        if (lived < TimeSpan.FromSeconds(90)) run.QuickEnds.Add(DateTime.Now);
        else run.QuickEnds.Clear();
        run.QuickEnds.RemoveAll(t => DateTime.Now - t > TimeSpan.FromMinutes(10));
        HeadlessLine(setting, Text.F("hlExited", code), lived < TimeSpan.FromSeconds(90) ? LineKind.Warning : LineKind.Host);
        if (lived < TimeSpan.FromSeconds(90) && run.QuickEnds.Count == 1) _ = CheckHeadlessMods(setting);
        if (!_settings.HeadlessRestart)
        {
            if (lived < TimeSpan.FromSeconds(90)) Notify(Text.T("hlTitle"), Text.F("hlExited", code), problem: true);
            if (HeadlessPanel.IsVisible) UpdateHeadlessCards();
            return;
        }
        if (run.QuickEnds.Count > 3)
        {
            HeadlessLine(setting, Text.T("hlGiveUp"), LineKind.Error);
            Notify(Text.T("hlTitle"), Text.T("hlGiveUp"), problem: true);
            return;
        }
        DispatcherTimer.RunOnce(async () =>
        {
            if (_headless.TryGetValue(setting.ProfileId, out var current) && current == run && !run.UserStop) await StartHeadless(setting);
        }, TimeSpan.FromSeconds(5));
    }

    /// <summary>After "Server ready": the clients marked "with server" start one after another.</summary>
    private async Task StartHeadlessWithServer()
    {
        if (!HasFika || !_settings.HeadlessWithServer) return;
        var profiles = Headless.Profiles(RuntimeFolder).Select(p => p.Id).ToHashSet();
        foreach (var setting in _settings.Headless.Where(h => h.AutoStart && profiles.Contains(h.ProfileId) && h.Folder.Length > 0).ToList())
        {
            if (Headless.Inspect(setting.Folder) is not { HasGame: true, HasManager: true, HasPlugin: true, ProfileId: not null }) continue;
            await StartHeadless(setting);
        }
    }

    // ---------- folders and setup ----------

    private async Task ChooseHeadlessFolder(HeadlessSetting setting)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Text.T("hlFolder") });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        var info = Headless.Inspect(path);
        // the game folder itself: a headless client there would turn the player's own game into one, so make a copy
        if (SameFolder(path, GameRoot) && !(info.HasManager && info.HasPlugin))
        {
            await CloneHeadlessFolder(setting);
            return;
        }
        if (!info.HasGame)
        {
            // an empty folder: offer to put a copy of a game folder there
            if (Headless.IsEmptyFolder(path) && CloneSourceFor(setting) != null)
            {
                await CloneHeadlessFolder(setting, path);
                return;
            }
            HeadlessStatus.Text = Text.F("hlNoGameChosen", path);
            return;
        }
        if (_settings.Headless.Any(h => h != setting && SameFolder(h.Folder, path)))
        {
            HeadlessStatus.Text = Text.T("hlFolderUsed");
            return;
        }
        setting.Folder = path;
        _settings.Save();
        HeadlessStatus.Text = Text.T("hlFolderSet");
        UpdateHeadlessCards();
    }

    /// <summary>"Set up": fetches missing headless parts and writes HeadlessConfig.json, after one question for both.</summary>
    private async Task SetUpHeadless(HeadlessSetting setting, Headless.Profile profile)
    {
        if (_headlessBusy) return;
        SetHeadlessBusy(true);
        try
        {
            List<HeadlessParts.Part> parts;
            try
            {
                parts = await HeadlessParts.MissingAsync(setting.Folder, PartSources(setting));
            }
            catch (Exception ex)
            {
                HeadlessStatus.Text = ex.Message;
                return;
            }
            bool token = AuthenticatorVersion() is { } auth && auth >= AuthenticatorTokens;
            if ((token || parts.Count > 0) && !await Confirm(Text.T("hlSetup"),
                    (Text.F(token ? "hlSetupText" : "hlSetupParts", profile.Name, setting.Folder) + PartsText(parts)), Text.T("hlSetup")))
                return;
            try
            {
                await HeadlessParts.InstallAsync(parts, setting.Folder);
            }
            catch (Exception ex)
            {
                HeadlessStatus.Text = ex.Message;
                return;
            }
            await WriteHeadlessSetup(setting, profile);
        }
        finally
        {
            SetHeadlessBusy(false);
        }
    }

    /// <summary>
    /// Writes HeadlessConfig.json: with the Authenticator a new service token for 127.0.0.1 (the client runs on this PC),
    /// without it the profile id. The token goes only into that file, never into the console or the log. The result is in
    /// the status line; true when the file is written.
    /// </summary>
    private async Task<bool> WriteHeadlessSetup(HeadlessSetting setting, Headless.Profile profile)
    {
        var url = SicUrl(RuntimeFolder, out var error)?.TrimEnd('/');
        if (url is null)
        {
            HeadlessStatus.Text = error ?? "?";
            return false;
        }
        // the client runs on this PC: connect through the loopback address even when the server listens everywhere
        url = System.Text.RegularExpressions.Regex.Replace(url, "^https://[^/]+:", "https://127.0.0.1:");
        string value = profile.Id;
        var auth = AuthenticatorVersion();
        if (auth != null)
        {
            if (auth < AuthenticatorTokens)
            {
                HeadlessStatus.Text = Text.T("hlAuthOld");
                return false;
            }
            var reply = await Query($"servicetoken {profile.Id} 127.0.0.1 SPT AUTH Host --json", "servicetoken");
            if (reply is not { } r)
            {
                HeadlessStatus.Text = Text.T("playersNoAnswer");
                return false;
            }
            if (r.TryGetProperty("error", out var failed))
            {
                // "disabled": the Authenticator is off, the plain profile id works
                if (failed.GetString() != "disabled")
                {
                    HeadlessStatus.Text = Text.F("hlSetupFailed", failed.GetString());
                    return false;
                }
            }
            else if (r.TryGetProperty("token", out var token) && token.GetString() is { Length: > 0 } t)
            {
                value = t;
            }
        }
        var written = Headless.WriteConfig(setting.Folder, value, url);
        HeadlessStatus.Text = written ?? (value == profile.Id ? Text.T("hlSetupPlain") : Text.T("hlSetupToken"));
        HeadlessLine(setting, HeadlessStatus.Text, written is null ? LineKind.Host : LineKind.Error);
        UpdateHeadlessCards();
        return written is null;
    }

    private static bool SameFolder(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static bool HasGameFolder(HeadlessSetting setting) =>
        setting.Folder.Length > 0 && File.Exists(Path.Combine(setting.Folder, Headless.Game));

    /// <summary>
    /// The folder "New folder" copies for this card: its own folder, else another client's (one with Fika.Headless first),
    /// else the player's game folder next to SPT_Runtime. Null only when there is no game at all.
    /// </summary>
    private string? CloneSourceFor(HeadlessSetting setting)
    {
        if (HasGameFolder(setting)) return setting.Folder;
        var other = _settings.Headless.Where(h => h != setting && HasGameFolder(h))
            .OrderByDescending(h => File.Exists(Path.Combine(h.Folder, Headless.Manager)) && File.Exists(Path.Combine(h.Folder, HeadlessParts.Plugin)))
            .FirstOrDefault();
        return other?.Folder ?? (File.Exists(Path.Combine(GameRoot, Headless.Game)) ? GameRoot : null);
    }

    /// <summary>Folders on this PC that may already hold the headless parts.</summary>
    private List<string> PartSources(HeadlessSetting? except) =>
        _settings.Headless.Where(h => h != except && HasGameFolder(h)).Select(h => h.Folder).Append(GameRoot).ToList();

    /// <summary>Fika.Headless.dll lies in the folder the player plays from, and that folder is not a headless client's.</summary>
    private bool PluginInGame => File.Exists(Path.Combine(GameRoot, HeadlessParts.Plugin)) && !_settings.Headless.Any(h => SameFolder(h.Folder, GameRoot));

    private static string PartsText(IEnumerable<HeadlessParts.Part> parts) => string.Concat(parts.Select(p => "\n\n" + (p.Download
        ? Text.F("hlPartDownload", p.Name, p.Size / 1024, new Uri(p.Url).Host + string.Join('/', new Uri(p.Url).AbsolutePath.Split('/')[..3]))
        : Text.F("hlPartLocal", p.Name, p.From))));

    /// <summary>
    /// "New folder" on <paramref name="card"/>: copies a game folder (see <see cref="CloneSourceFor"/>) next to it, or into
    /// <paramref name="target"/> when the user picked an empty folder, adds missing headless parts and sets the client up.
    /// One question for all of it. A card without a usable folder gets the new one; otherwise the first profile without one.
    /// </summary>
    private async Task CloneHeadlessFolder(HeadlessSetting card, string? target = null)
    {
        if (_headlessBusy) return;
        var source = CloneSourceFor(card);
        if (source is null)
        {
            HeadlessStatus.Text = Text.F("hlCloneNoSource", GameRoot);
            return;
        }
        var owner = !HasGameFolder(card) ? card : _headlessProfiles.Select(p => SettingFor(p.Id)).FirstOrDefault(s => !HasGameFolder(s));
        SetHeadlessBusy(true);
        try
        {
            HeadlessStatus.Text = Text.T("hlCloneCounting");
            // the game folder also holds the server: only the game's own parts are taken from there
            bool ownGame = SameFolder(source, GameRoot);
            Headless.ClonePlan plan;
            List<HeadlessParts.Part> parts;
            try
            {
                plan = await Task.Run(() => Headless.PlanClone(source, target, ownGame));
                parts = await HeadlessParts.MissingAsync(source, PartSources(null));
            }
            catch (Exception ex)
            {
                HeadlessStatus.Text = Text.F("hlCloneFailed", ex.Message);
                return;
            }
            HeadlessStatus.Text = "";
            bool move = ownGame && PluginInGame;
            bool setUp = owner != null && _server.Running && _state == State.Running;
            if (!await Confirm(Text.T("hlClone"), Text.F("hlCloneText", plan.Source, plan.Target, plan.Copies, plan.CopyBytes / 1048576.0 / 1024,
                    plan.Links, plan.LinkBytes / 1048576.0 / 1024) + PartsText(parts) + (move ? "\n\n" + Text.T("hlCloneMoves") : "")
                    + (setUp ? "\n\n" + Text.T("hlCloneSetsUp") : ""), Text.T("hlClone")))
                return;
            var backend = SicUrl(RuntimeFolder, out _)?.TrimEnd('/') ?? "";
            var progress = new Progress<int>(p => HeadlessStatus.Text = Text.F("hlCloneProgress", p));
            var error = await Headless.CloneAsync(plan, backend, progress);
            if (error != null)
            {
                HeadlessStatus.Text = Text.F("hlCloneFailed", error);
                return;
            }
            EnsureHeadlessGameFiles(plan.Target, null);
            // the new folder goes to the card it was made for, else to the first headless profile without a folder
            if (owner != null) owner.Folder = plan.Target;
            _settings.Save();
            try
            {
                await HeadlessParts.InstallAsync(parts, plan.Target);
                if (move) await Task.Run(() => HeadlessParts.MovePlugin(GameRoot, [plan.Target]));
            }
            catch (Exception ex)
            {
                RenderHeadless();
                HeadlessStatus.Text = Text.F("hlCloneParts", plan.Target, ex.Message);
                return;
            }
            RenderHeadless();
            if (setUp && _headlessProfiles.FirstOrDefault(p => p.Id == owner!.ProfileId) is { } profile
                && await WriteHeadlessSetup(owner!, profile))
                HeadlessStatus.Text = Text.F("hlCloneReady", plan.Target);
            else if (!setUp)
                HeadlessStatus.Text = Text.F("hlCloneDone", plan.Target) + (owner == null ? "  " + Text.T("hlCloneNoProfile") : "");
        }
        finally
        {
            SetHeadlessBusy(false);
        }
    }

    /// <summary>Copying, downloading, deleting: one at a time, the buttons for it are off meanwhile.</summary>
    private void SetHeadlessBusy(bool busy)
    {
        _headlessBusy = busy;
        UpdateHeadlessCards();
    }

    private async Task MovePluginOut()
    {
        if (_headlessBusy || !PluginInGame) return;
        var folders = _settings.Headless.Where(HasGameFolder).Select(h => h.Folder).ToList();
        if (folders.Count == 0)
        {
            HeadlessStatus.Text = Text.T("hlPluginNoFolder");
            return;
        }
        if (Headless.GameProcesses(GameRoot) is { Count: > 0 } running)
        {
            foreach (var p in running) p.Dispose();
            HeadlessStatus.Text = Text.T("hlPluginGameRuns");
            return;
        }
        if (!await Confirm(Text.T("hlPluginMove"), Text.F("hlPluginMoveText", GameRoot, string.Join("\n", folders)), Text.T("hlPluginMove"))) return;
        SetHeadlessBusy(true);
        try
        {
            await Task.Run(() => HeadlessParts.MovePlugin(GameRoot, folders));
            HeadlessStatus.Text = Text.T("hlPluginMoved");
        }
        catch (Exception ex)
        {
            HeadlessStatus.Text = ex.Message;
        }
        finally
        {
            SetHeadlessBusy(false);
        }
    }

    /// <summary>
    /// Deletes a headless profile. The server keeps profiles in memory and would write the file again, so a running server
    /// is stopped for it and started afterwards. The file goes to the backup folder, the game folder stays.
    /// </summary>
    private async Task DeleteHeadless(HeadlessSetting setting, Headless.Profile profile)
    {
        if (_headlessBusy) return;
        bool wasRunning = _server.Running && _state == State.Running;
        if (!wasRunning && (_server.Running || _state == State.Foreign))
        {
            HeadlessStatus.Text = Text.T("hlDeleteState");
            return;
        }
        if (setting.Folder.Length > 0 && !(_headless.TryGetValue(setting.ProfileId, out var run) && run.Running) && CountForeign(setting.Folder) > 0)
        {
            HeadlessStatus.Text = Text.T("hlForeign");
            return;
        }
        var keepIn = Path.Combine(BackupFolder, "headless");
        if (!await Confirm(Text.T("hlDelete"), Text.F("hlDeleteText", profile.Name, keepIn)
                + (setting.Folder.Length > 0 ? "\n\n" + Text.F(SameFolder(setting.Folder, GameRoot) ? "hlDeleteOwnGame" : "hlDeleteFolder", setting.Folder) : "")
                + (wasRunning ? "\n\n" + Text.T("hlDeleteRestart") : ""), Text.T("hlDelete")))
            return;
        SetHeadlessBusy(true);
        try
        {
            await StopHeadless(setting, ask: false);
            if (wasRunning)
            {
                if (AuthenticatorVersion() is { } auth && auth >= AuthenticatorTokens) _server.Send("revoketokens " + profile.Id);
                if (!await StopServer())
                {
                    HeadlessStatus.Text = Text.F("hlDeleteFailed", Text.T("schedRestartFailed"));
                    return;
                }
            }
            var error = _server.Running ? Text.T("hlDeleteState") : Headless.RemoveProfile(RuntimeFolder, profile.Id, keepIn);
            if (error is null)
            {
                _settings.Headless.Remove(setting);
                _settings.Save();
                _headless.Remove(profile.Id);
            }
            var message = error is null ? Text.F("hlDeleted", profile.Name) : Text.F("hlDeleteFailed", error);
            HostLine(message, error is null ? LineKind.Host : LineKind.Error);
            if (wasRunning) StartServer();
            RenderHeadless();
            HeadlessStatus.Text = message;
        }
        finally
        {
            SetHeadlessBusy(false);
        }
    }

    /// <summary>Alias for a headless profile in fika.jsonc; an empty name goes back to Fika's "headless_…".</summary>
    private async Task RenameHeadless(Headless.Profile profile)
    {
        var current = profile.Name.StartsWith("headless_", StringComparison.Ordinal) ? "" : profile.Name;
        var name = await Prompt(Text.T("hlRename"), Text.F("hlRenameText", profile.Id), current, Text.T("hlRenameSave"));
        if (name is null || name == current) return;
        if (name.Any(char.IsControl) || name.Contains('"'))
        {
            HeadlessStatus.Text = Text.T("hlRenameBad");
            return;
        }
        var error = Headless.SetAlias(RuntimeFolder, profile.Id, name);
        HeadlessStatus.Text = error ?? Text.F(name.Length == 0 ? "hlRenameCleared" : "hlRenameDone", name)
            + (error is null && _server.Running ? "  " + Text.T("hlRenameRestart") : "");
        if (error is null) RenderHeadless();
    }

    private async Task AddHeadlessProfile()
    {
        if (!_server.Running || _state != State.Running)
        {
            HeadlessStatus.Text = Text.T("hlServerOff");
            return;
        }
        if (!await Confirm(Text.T("hlAdd"), Text.T("hlAddText"), Text.T("hlAdd"))) return;
        HeadlessAddButton.IsEnabled = false;
        try
        {
            var (id, error) = await Headless.CreateProfileAsync(RuntimeFolder);
            if (id is null)
            {
                HeadlessStatus.Text = Text.F("hlAddFailed", error);
                return;
            }
            // keep Fika's minimum in step, so a deleted profile file comes back on the next start
            int count = Headless.Profiles(RuntimeFolder).Count;
            if ((Headless.FikaNumber(RuntimeFolder, "amount") ?? 0) < count) Headless.SetFikaNumber(RuntimeFolder, "amount", count);
            HeadlessStatus.Text = Text.F("hlAdded", id);
            HostLine(Text.F("hlAdded", id), LineKind.Host);
            RenderHeadless();
        }
        finally
        {
            HeadlessAddButton.IsEnabled = true;
        }
    }
}
