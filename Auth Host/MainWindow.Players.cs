using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SptAuth.Host;

/// <summary>
/// Players view: the profiles of the running server (SptAuth.Server "players --json") with level and state, and per
/// player: system message, profile history with rollback and the Authenticator actions (setup code, end sessions,
/// block). History and accounts need Authenticator 0.6.0 or newer ("history --json", "accounts --json").
/// Everything goes through the same console commands a user can type; machine-readable replies ("[Console] @json …")
/// are not shown in the console view.
/// </summary>
public partial class MainWindow
{
    private sealed record Player(string Id, string Nickname, string Account, int? Level, string Side, string State);
    private sealed record Account(bool Password, bool Blocked, int Sessions, string? CodeUntil, string? LastSignIn, bool? Playing);

    private static readonly Version AuthenticatorNeeded = new(0, 6, 0);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _queries = new();
    private TaskCompletionSource<string>? _nextReply;
    private List<Player> _players = [];
    private Dictionary<string, Account> _accounts = [];
    private string? _selected;
    private int _playersEpoch;
    private int _playersAge;
    private bool _playersPolling;

    private void WirePlayers()
    {
        WireAccess();
        PlayersButton.Click += async (_, _) => await ShowPlayers();
        ClosePlayersButton.Click += (_, _) => HideModal();
        PlayersRefreshButton.Click += async (_, _) => await LoadPlayers();
        PlayersImportButton.Click += async (_, _) => await ImportProfile();
        PlayersSearchBox.TextChanged += (_, _) => RenderPlayers();
        SecretCopy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard && SecretText.Text is { } secret) await clipboard.SetTextAsync(secret);
            SecretHint.Text = Text.T("secretCopied");
        };
        SecretClose.Click += (_, _) => CloseSecret();
    }

    private void LocalizePlayers()
    {
        LocalizeAccess();
        PlayersTitle.Text = Text.T("players");
        PlayersSearchBox.Watermark = Text.T("search");
        PlayersRefreshButton.Content = Text.T("refresh");
        PlayersImportButton.Content = Text.T("plImport");
        ToolTip.SetTip(PlayersImportButton, Text.T("plImportHint"));
        ClosePlayersButton.Content = Text.T("close");
        SecretTitle.Text = Text.T("secretTitle");
        SecretCopy.Content = Text.T("copy");
        SecretClose.Content = Text.T("close");
        ToolTip.SetTip(PlayersButton, Text.T("playersHint"));
    }

    // ---------- replies from the server ----------

    /// <summary>
    /// Reader thread: true when the line is a machine-readable reply or a secret and must not be shown as it is.
    /// </summary>
    private bool TakeReply(string clean)
    {
        if (clean.StartsWith(ServerProcess.JsonPrefix, StringComparison.Ordinal))
        {
            var rest = clean[ServerProcess.JsonPrefix.Length..];
            int space = rest.IndexOf(' ');
            // unsolicited live view of the mod sync
            if (space > 0 && rest[..space] == "sync")
            {
                try
                {
                    using var document = JsonDocument.Parse(rest[(space + 1)..]);
                    var e = document.RootElement.Clone();
                    Dispatcher.UIThread.Post(() => OnSyncEvent(e));
                }
                catch (JsonException) { }
                return true;
            }
            // unsolicited: the owner chose mods in the SIC, they are checked and wait for a restart
            if (space > 0 && rest[..space] == "modinstall")
            {
                Dispatcher.UIThread.Post(OnInstallWanted);
                return true;
            }
            // unsolicited: a player uploaded a profile and waits for an answer
            if (space > 0 && rest[..space] == "upload")
            {
                try
                {
                    using var document = JsonDocument.Parse(rest[(space + 1)..]);
                    var user = Str(document.RootElement, "user");
                    Dispatcher.UIThread.Post(() => OnUploadWaiting(user));
                }
                catch (JsonException) { }
                return true;
            }
            // unsolicited: lockout, new account, password reset, sign-in from a new address
            if (space > 0 && rest[..space] == "security")
            {
                try
                {
                    using var document = JsonDocument.Parse(rest[(space + 1)..]);
                    var e = document.RootElement.Clone();
                    Dispatcher.UIThread.Post(() => OnSecurity(e));
                }
                catch (JsonException) { }
                return true;
            }
            if (space > 0 && _queries.TryRemove(rest[..space], out var waiting))
            {
                try
                {
                    using var document = JsonDocument.Parse(rest[(space + 1)..]);
                    waiting.TrySetResult(document.RootElement.Clone());
                }
                catch (Exception ex)
                {
                    waiting.TrySetException(ex);
                }
            }
            return true;
        }
        if (clean.StartsWith(ServerProcess.SecretPrefix, StringComparison.Ordinal))
        {
            var secret = clean[ServerProcess.SecretPrefix.Length..];
            // a secret that is also machine-readable (new service token): goes to the waiting query, never on screen
            if (secret.StartsWith("@json ", StringComparison.Ordinal)) return TakeReply(ServerProcess.JsonPrefix + secret["@json ".Length..]);
            Interlocked.Exchange(ref _nextReply, null)?.TrySetResult(Text.T("secretShown"));
            Dispatcher.UIThread.Post(() => ShowSecret(secret));
            _incoming.Enqueue(("[Console] " + Text.T("secretShown"), LineKind.Reply, null, DateTime.Now));
            return true;
        }
        if (clean.StartsWith("[Console] ", StringComparison.Ordinal) && !clean.StartsWith("[Console] Server ready", StringComparison.Ordinal))
            Interlocked.Exchange(ref _nextReply, null)?.TrySetResult(clean["[Console] ".Length..]);
        return false;
    }

    /// <summary>The question under way for each kind of answer (UI thread only).</summary>
    private readonly Dictionary<string, (string Command, Task<JsonElement?> Answer)> _asked = [];

    /// <summary>
    /// Sends a command whose answer is one "@json &lt;kind&gt;" line; null when none came in time. The answer does not say
    /// which question it belongs to: the same question is asked once for all who wait, another one of its kind comes after it.
    /// </summary>
    private async Task<JsonElement?> Query(string command, string kind, int seconds = 8)
    {
        while (_asked.TryGetValue(kind, out var other))
        {
            var theirs = await other.Answer;
            if (other.Command == command) return theirs;
        }
        var answer = SendQuery(command, kind, seconds);
        if (!answer.IsCompleted) _asked[kind] = (command, answer);
        return await answer;
    }

    private async Task<JsonElement?> SendQuery(string command, string kind, int seconds)
    {
        try
        {
        var waiting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queries[kind] = waiting;
        if (!_server.Send(command))
        {
            _queries.TryRemove(kind, out _);
            return null;
        }
        var first = await Task.WhenAny(waiting.Task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        _queries.TryRemove(new KeyValuePair<string, TaskCompletionSource<JsonElement>>(kind, waiting));
        return first == waiting.Task && waiting.Task.IsCompletedSuccessfully ? waiting.Task.Result : null;
        }
        finally { _asked.Remove(kind); } // before the task counts as done, so that nobody waits for it again
    }

    /// <summary>Sends a command shown in the console and returns the first line of its reply (commands run one after another).</summary>
    private async Task<string?> Ask(string command, int seconds = 15)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _nextReply, reply)?.TrySetResult("");
        HostLine("> " + command, LineKind.Command);
        if (!_server.Send(command))
        {
            Interlocked.CompareExchange(ref _nextReply, null, reply);
            HostLine(Text.T("notRunning"), LineKind.Error);
            return null;
        }
        var first = await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        Interlocked.CompareExchange(ref _nextReply, null, reply);
        return first == reply.Task ? reply.Task.Result : null;
    }

    /// <summary>Authenticator version next to the server, or null when it is not installed.</summary>
    private Version? AuthenticatorVersion()
    {
        try
        {
            var dll = Path.Combine(RuntimeFolder, "user", "mods", "Authenticator", "Authenticator.dll");
            return File.Exists(dll) ? AssemblyName.GetAssemblyName(dll).Version : null;
        }
        catch
        {
            return null;
        }
    }

    private bool HasAuthenticator => AuthenticatorVersion() is { } v && v >= AuthenticatorNeeded;

    // ---------- list ----------

    private async Task ShowPlayers()
    {
        if (DialogOpen) return;
        PlayersSearchBox.Text = "";
        PlayersEmptyText.Text = "";
        if (_unseen > 0) _selected = null;
        _markNewAfter = long.MaxValue;
        ShowPanel(PlayersPanel);
        await LoadPlayers();
    }

    /// <summary>Called every second: keeps the open view current, so a player who left does not stay "online" on screen.</summary>
    private async void PollPlayers()
    {
        if (!PlayersPanel.IsVisible || !IsVisible || WindowState == WindowState.Minimized)
        {
            _playersAge = 0;
            return;
        }
        // not while something is loading, being asked or waiting for an answer
        if (++_playersAge < 10 || _playersPolling || DialogOpen || _nextReply != null || !PlayersRefreshButton.IsEnabled) return;
        _playersAge = 0;
        _playersPolling = true;
        try { await LoadPlayers(quiet: true); }
        finally { _playersPolling = false; }
    }

    /// <summary>Visible requests on their way; the refresh button comes back with the last of them.</summary>
    private int _playersLoading;

    private async Task LoadPlayers(bool quiet = false, bool redraw = false)
    {
        // takes over from a visible request, so it also has to replace "loading" on the screen
        if (_playersLoading > 0) quiet = false;
        int epoch = ++_playersEpoch;
        if (quiet)
        {
            var before = Shown();
            if (!await FetchPlayers(epoch) || epoch != _playersEpoch || !redraw && (DialogOpen || _nextReply != null) || Shown() == before) return;
            // only a changed view is drawn again; a message being typed and the last answer stay
            string draft = _messageBox.Text ?? "", answer = _detailStatus.Text ?? "";
            int caret = _messageBox.CaretIndex;
            bool typing = _messageBox.IsFocused;
            ShowPlayerCount();
            RenderPlayers();
            _messageBox.Text = draft;
            _messageBox.CaretIndex = caret;
            if (typing) _messageBox.Focus();
            _detailStatus.Text = answer;
            return;
        }
        PlayersStatus.Text = Text.T("playersLoading");
        PlayersRefreshButton.IsEnabled = false;
        _playersLoading++;
        try
        {
            bool answered = await FetchPlayers(epoch);
            if (epoch != _playersEpoch) return;
            if (answered) ShowPlayerCount();
            else
            {
                _players = [];
                PlayersStatus.Text = Text.T("playersNoAnswer");
            }
            RenderPlayers();
        }
        finally
        {
            if (--_playersLoading == 0) PlayersRefreshButton.IsEnabled = true;
        }
    }

    private void ShowPlayerCount() =>
        PlayersStatus.Text = Text.F("playersCount", _players.Count, _players.Count(p => p.State != "offline"))
            + (HasAuthenticator ? "" : "  ·  " + Text.T("playersNoAuth"));

    /// <summary>Everything the view shows, to tell whether it changed.</summary>
    private string Shown() => string.Join("\n", _players.Select(p => p.ToString()))
        + string.Join("\n", _accounts.OrderBy(a => a.Key).Select(a => a.Key + a.Value))
        + string.Join("\n", _uploads.OrderBy(u => u.Key).Select(u => u.Value.GetRawText())) + ShownAccess();

    /// <summary>Players, accounts and uploads from the server; false when it did not answer or a newer request took over.</summary>
    private async Task<bool> FetchPlayers(int epoch)
    {
        if (await Query("players --json", "players") is not { ValueKind: JsonValueKind.Array } list || epoch != _playersEpoch) return false;
        var players = list.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && IsId(Str(p, "id"))).Select(p => new Player(
            Str(p, "id"), Str(p, "nickname"), Str(p, "account"),
            p.TryGetProperty("level", out var level) && level.ValueKind == JsonValueKind.Number && level.TryGetInt32(out var n) ? n : null,
            Str(p, "side"), Str(p, "state"))).ToList();

        Dictionary<string, Account> known = [];
        if (HasAuthenticator && await Query("accounts --json", "accounts") is { } accounts
            && accounts.ValueKind == JsonValueKind.Object && accounts.TryGetProperty("accounts", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in rows.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object))
                known[Str(a, "id")] = new Account(Bool(a, "password"), Bool(a, "blocked"),
                    a.TryGetProperty("sessions", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var c) ? c : 0,
                    Opt(a, "setupCodeUntil"), Opt(a, "lastSignIn"),
                    a.TryGetProperty("playing", out var g) && g.ValueKind is JsonValueKind.True or JsonValueKind.False ? g.GetBoolean() : null);
        }
        var uploads = await FetchUploads();
        if (epoch != _playersEpoch) return false;
        await FetchAccess();
        if (epoch != _playersEpoch) return false;
        (_players, _accounts, _uploads) = (players, known, uploads);
        return true;
    }

    private static bool IsId(string id) => id.Length == 24 && id.All(char.IsAsciiHexDigit);
    private static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string? Opt(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private string StateLabel(string state) => state switch
    {
        "online" => Text.T("plOnline"),
        "raid" => Text.T("plRaid"),
        _ => Text.T("plOffline"),
    };

    private static IBrush StateBrush(string state) => state switch
    {
        "online" => new SolidColorBrush(Color.Parse("#57AB5A")),
        "raid" => new SolidColorBrush(Color.Parse("#C69026")),
        _ => AppTheme.Brush("Muted"),
    };

    private void RenderPlayers()
    {
        PlayersListPanel.Children.Clear();
        if (_access != null) PlayersListPanel.Children.Add(AccessRow());
        var search = PlayersSearchBox.Text?.Trim() ?? "";
        var shown = _players.Where(p => search.Length == 0
            || p.Nickname.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Account.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Id.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var player in shown)
        {
            var row = new Button
            {
                Classes = { "flat" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(14, 8),
                Background = player.Id == _selected ? AppTheme.Brush("Active") : Avalonia.Media.Brushes.Transparent,
                Content = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    Children =
                    {
                        new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = StateBrush(player.State), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
                        new StackPanel
                        {
                            [Grid.ColumnProperty] = 1,
                            Children =
                            {
                                new TextBlock { Text = player.Nickname, FontSize = 15, Foreground = AppTheme.Brush("Heading"), TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock
                                {
                                    Text = player.Account + "  ·  " + StateLabel(player.State) + (_uploads.ContainsKey(player.Id) ? "  ·  " + Text.T("plUploadMark") : ""),
                                    FontSize = 12, Foreground = AppTheme.Brush(_uploads.ContainsKey(player.Id) ? "Highlight" : "Muted"), TextTrimming = TextTrimming.CharacterEllipsis,
                                },
                            },
                        },
                        new TextBlock { [Grid.ColumnProperty] = 2, Text = player.Level is { } l ? "Lv " + l : "–", FontSize = 13, Foreground = AppTheme.Brush("Accent"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            row.Click += (_, _) =>
            {
                _selected = player.Id;
                RenderPlayers();
            };
            PlayersListPanel.Children.Add(row);
        }
        PlayersEmptyText.Text = _players.Count == 0 ? Text.T("playersNone") : shown.Count == 0 ? Text.T("modsNoMatch") : "";
        PlayersEmptyText.IsVisible = shown.Count == 0;
        if (_selected != null && _players.All(p => p.Id != _selected)) _selected = null;
        RenderDetail();
    }

    // ---------- one player ----------

    private TextBlock _detailStatus = new();
    private TextBox _messageBox = new();
    private StackPanel _historyRows = new();

    private void RenderDetail()
    {
        PlayerDetail.Children.Clear();
        var player = _players.FirstOrDefault(p => p.Id == _selected);
        if (player is null)
        {
            if (_access != null)
            {
                RenderAccess();
                return;
            }
            PlayerDetail.Children.Add(new TextBlock { Text = Text.T("playersPick"), Foreground = AppTheme.Brush("Muted"), FontSize = 14, TextWrapping = TextWrapping.Wrap });
            return;
        }
        _accounts.TryGetValue(player.Id, out var account);
        PlayerDetail.Children.Add(new TextBlock { Text = player.Nickname, FontSize = 22, FontWeight = FontWeight.Bold, Foreground = AppTheme.Brush("Heading") });
        PlayerDetail.Children.Add(new SelectableTextBlock
        {
            Text = string.Join("  ·  ", new[] { player.Account, player.Level is { } l ? "Level " + l : null, player.Side.Length > 0 ? player.Side : null, StateLabel(player.State) }.Where(x => x != null))
                + "\n" + player.Id,
            FontSize = 13, Foreground = AppTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap,
        });
        _detailStatus = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush("Highlight") };

        if (_uploads.TryGetValue(player.Id, out var upload)) RenderUpload(player, upload);

        // message
        PlayerDetail.Children.Add(Heading(Text.T("plMessage")));
        var message = new TextBox { Watermark = Text.T("plMessageHint"), FontSize = 13, Padding = new Thickness(8, 6), MaxLength = 1000 };
        _messageBox = message;
        var send = SideButton(Text.T("send"), primary: true);
        async Task SendMessage()
        {
            var text = message.Text?.Trim().Replace('\n', ' ').Replace('\r', ' ') ?? "";
            if (text.Length == 0) return;
            send.IsEnabled = false;
            var reply = await Ask($"msg {player.Id} {text}");
            send.IsEnabled = true;
            if (reply != null) message.Text = "";
            _detailStatus.Text = reply ?? Text.T("playersNoAnswer");
        }
        send.Click += async (_, _) => await SendMessage();
        message.KeyDown += async (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            await SendMessage();
        };
        PlayerDetail.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children = { message, Column(send, 1) },
        });

        if (HasAuthenticator)
        {
            // account
            PlayerDetail.Children.Add(Heading(Text.T("plAccount")));
            if (account is null)
            {
                PlayerDetail.Children.Add(Muted(Text.T("plNoAccount")));
            }
            else
            {
                string state = account.Blocked ? Text.T("plBlocked") : account.Password ? Text.T("plPassword") : Text.T("plWaiting");
                var facts = new List<string> { state, Text.F("plSessions", account.Sessions) };
                if (account.LastSignIn != null) facts.Add(Text.F("plLastSignIn", account.LastSignIn));
                if (account.CodeUntil != null) facts.Add(Text.F("plCodeUntil", account.CodeUntil));
                PlayerDetail.Children.Add(Muted(string.Join("  ·  ", facts)));
                var code = SideButton(Text.T("plSetupCode"));
                code.IsEnabled = !account.Blocked;
                code.Click += async (_, _) =>
                {
                    if (!await Confirm(Text.T("plSetupCode"), Text.F("plSetupCodeText", player.Account), Text.T("plSetupCodeYes"))) return;
                    _detailStatus.Text = await Ask($"setupcode {player.Id}") ?? Text.T("playersNoAnswer");
                    await LoadPlayers();
                };
                var logout = SideButton(Text.T("plLogout"));
                logout.IsEnabled = account.Sessions > 0;
                logout.Click += async (_, _) =>
                {
                    if (!await Confirm(Text.T("plLogout"), Text.F("plLogoutText", player.Account), Text.T("plLogout"))) return;
                    _detailStatus.Text = await Ask($"logout {player.Id}") ?? Text.T("playersNoAnswer");
                    await LoadPlayers();
                };
                var block = SideButton(Text.T(account.Blocked ? "plUnblock" : "plBlock"));
                block.Click += async (_, _) =>
                {
                    if (!account.Blocked && !await Confirm(Text.T("plBlock"), Text.F("plBlockText", player.Account), Text.T("plBlock"))) return;
                    _detailStatus.Text = await Ask($"{(account.Blocked ? "unblock" : "block")} {player.Id}") ?? Text.T("playersNoAnswer");
                    await LoadPlayers();
                };
                var actions = new WrapPanel { Children = { Spaced(code), Spaced(logout), Spaced(block) } };
                if (_access is { Enabled: true })
                {
                    // the setup code together with address and certificate of the server, as one line of text
                    var invite = SideButton(Text.T("inButton"));
                    invite.IsEnabled = !account.Blocked;
                    invite.Click += (_, _) => ShowInvite(player);
                    actions.Children.Insert(1, Spaced(invite));
                }
                PlayerDetail.Children.Add(actions);
            }

            // history
            PlayerDetail.Children.Add(Heading(Text.T("plHistory")));
            var snapshot = SideButton(Text.T("plSnapshot"));
            snapshot.Click += async (_, _) =>
            {
                _detailStatus.Text = await Ask($"snapshot {player.Id}") ?? Text.T("playersNoAnswer");
                await LoadHistory(player);
            };
            PlayerDetail.Children.Add(new WrapPanel { Children = { Spaced(snapshot) } });
            _historyRows = new StackPanel { Spacing = 2 };
            PlayerDetail.Children.Add(_historyRows);
            _ = LoadHistory(player);
        }
        else
        {
            PlayerDetail.Children.Add(Muted(Text.T("playersNoAuth")));
        }
        PlayerDetail.Children.Add(_detailStatus);
    }

    private async Task LoadHistory(Player player)
    {
        bool OfAnother(JsonElement? answer) => answer is { ValueKind: JsonValueKind.Object } a && Opt(a, "profile") is { } id
            && !id.Equals(player.Id, StringComparison.OrdinalIgnoreCase);
        var rows = _historyRows;
        rows.Children.Clear();
        rows.Children.Add(Muted(Text.T("playersLoading")));
        var history = await Query($"history {player.Id} --json", "history");
        // an answer that came too late for the player shown before: ask again, never offer the copies of somebody else
        if (OfAnother(history) && rows == _historyRows) history = await Query($"history {player.Id} --json", "history");
        if (rows != _historyRows) return;
        if (OfAnother(history)) history = null;
        rows.Children.Clear();
        if (history is not { } h || !h.TryGetProperty("copies", out var copies) || copies.ValueKind != JsonValueKind.Array)
        {
            rows.Children.Add(Muted(Text.T("playersNoAnswer")));
            return;
        }
        if (h.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            rows.Children.Add(Muted(Text.T("plHistoryOff")));
        if (copies.GetArrayLength() == 0)
        {
            rows.Children.Add(Muted(Text.T("plHistoryNone")));
            return;
        }
        // the server refuses a rollback while the player plays; the button says so beforehand
        // (only a running game counts, not an open launcher; an older Authenticator does not tell them apart)
        bool locked = _accounts.GetValueOrDefault(player.Id)?.Playing ?? player.State != "offline";
        if (locked) rows.Children.Add(Muted(Text.T("plRollbackLocked")));
        foreach (var copy in copies.EnumerateArray())
        {
            long id = copy.TryGetProperty("id", out var i) ? i.GetInt64() : 0;
            string level = copy.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? "Lv " + l.GetInt32() : "–";
            string roubles = copy.TryGetProperty("roubles", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt64().ToString("N0") + " ₽" : "";
            string by = Opt(copy, "by") is { } who ? "  ·  " + who : "";
            var back = SideButton(Text.T("plRollback"));
            back.Padding = new Thickness(12, 5);
            back.MinWidth = 0;
            back.FontSize = 13;
            back.IsEnabled = !locked;
            string label = $"#{id}  ·  {Str(copy, "time")}";
            back.Click += async (_, _) =>
            {
                if (!await Confirm(Text.T("plRollback"), Text.F("plRollbackText", player.Nickname, label), Text.T("plRollback"))) return;
                _detailStatus.Text = await Ask($"rollback {player.Id} {id}") ?? Text.T("playersNoAnswer");
                await LoadHistory(player);
            };
            rows.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Margin = new Thickness(0, 2),
                Children =
                {
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = label, FontSize = 14, Foreground = AppTheme.Brush("Heading") },
                            new TextBlock { Text = $"{Str(copy, "reason")}  ·  {level}  ·  {roubles}{by}", FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                    Column(back, 1),
                },
            });
        }
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, LetterSpacing = 1, Margin = new Thickness(0, 10, 0, 0), Foreground = AppTheme.Brush("Accent"),
    };

    private static TextBlock Muted(string text) => new() { Text = text, FontSize = 13, Foreground = AppTheme.Brush("Muted"), TextWrapping = TextWrapping.Wrap };

    private static Button SideButton(string text, bool primary = false)
    {
        var button = new Button { Content = text, Classes = { "side" } };
        if (primary) button.Classes.Add("primary");
        return button;
    }

    private static Control Column(Control control, int column)
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private static Control Spaced(Control control)
    {
        control.Margin = new Thickness(0, 0, 8, 8);
        return control;
    }

    // ---------- secret dialog ----------

    /// <summary>Secrets that came while another one was still shown: each is shown only once, so none may be written over.</summary>
    private readonly Queue<(string Text, string? Title, string? Hint)> _moreSecrets = new();

    private void ShowSecret(string text, string? title = null, string? hint = null)
    {
        if (SecretPanel.IsVisible || _covered.Contains(SecretPanel))
        {
            _moreSecrets.Enqueue((text, title, hint));
            return;
        }
        FillSecret(text, title, hint);
        OpenDialog(SecretPanel);
        SecretClose.Focus();
    }

    private void FillSecret(string text, string? title, string? hint)
    {
        SecretText.Text = text;
        SecretTitle.Text = title ?? Text.T("secretTitle");
        SecretHint.Text = hint ?? Text.T("secretHint");
    }

    private long _nextSecretUntil;

    private void CloseSecret()
    {
        if (Environment.TickCount64 < _nextSecretUntil) return; // the second click of a double click, the next one is still unread
        if (_moreSecrets.TryDequeue(out var next))
        {
            _nextSecretUntil = Environment.TickCount64 + 700;
            FillSecret(next.Text, next.Title, next.Hint);
        }
        else
        {
            SecretText.Text = "";
            CloseDialog();
        }
    }
}
