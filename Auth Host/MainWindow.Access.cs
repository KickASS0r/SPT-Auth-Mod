using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SptAuth.Host;

/// <summary>
/// Who may join: invitations, the rule for new players, the lock of the web console's starting password and the security
/// notices of the Authenticator (1.11.0 or newer). Shown at the top of the players view; new notices also as a desktop
/// message and as a number on the players button.
/// </summary>
public partial class MainWindow
{
    private sealed record SecurityNotice(long Id, string Event, string Profile, string User, string Ip, string Time, string Detail);
    private sealed record Invite(long Id, string Note, string State, string Until, string User);
    private sealed record Access(bool Enabled, bool Registration, bool Invitation, bool Undecided, bool SicLocked, string SicProblem, int Hours);

    private static readonly Version AccessNeeded = new(1, 11, 0);
    private Access? _access;
    private List<Invite> _invites = [];
    private List<SecurityNotice> _notices = [];
    private bool _noticesRead;
    private int _unseen;
    private long _markNewAfter = long.MaxValue;
    private string? _inviteProfile;

    private bool HasAccess => AuthenticatorVersion() is { } v && v >= AccessNeeded;

    private void WireAccess()
    {
        InviteCancel.Click += (_, _) => CloseDialog();
        InviteCreate.Click += async (_, _) => await CreateInvite();
        InviteAddressBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            await CreateInvite();
        };
    }

    private void LocalizeAccess()
    {
        InviteAddressLabel.Text = Text.T("inAddress");
        InviteAddressHint.Text = Text.T("inAddressHint");
        InviteNoteLabel.Text = Text.T("inNote");
        InviteHoursLabel.Text = Text.T("inHours");
        InvitePinBox.Content = Text.T("inPin");
        InviteCreate.Content = Text.T("inCreate");
        InviteCancel.Content = Text.T("cancel");
        ShowUnseen();
    }

    private void ShowUnseen() => PlayersButton.Content = Text.T("players") + (_unseen > 0 ? $" ({_unseen})" : "");

    // ---------- notices ----------

    private static SecurityNotice? ReadNotice(JsonElement e) => e.ValueKind == JsonValueKind.Object && Whole(e, "id") is { } id
        ? new SecurityNotice(id, Str(e, "event"), Str(e, "profile"), Str(e, "user"), Str(e, "ip"), Str(e, "time"), Str(e, "detail")) : null;

    private static long? Whole(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// <summary>The server told about something right now.</summary>
    private async void OnSecurity(JsonElement e)
    {
        if (ReadNotice(e) is not { } notice) return;
        int count = notice.Event == "more" ? (int)Math.Clamp(Whole(e, "count") ?? 1, 1, 9999) : 1;
        string text = notice.Event == "more" ? Text.F("secMore", count) : Describe(notice);
        HostLine(Text.T("secTitle") + ": " + text, LineKind.Warning);
        bool watching = PlayersPanel.IsVisible && _selected is null && IsActive;
        if (!watching)
        {
            _unseen += count;
            ShowUnseen();
            Notify(Text.T("secTitle"), text, notice.Event is "lockout" or "new_address" or "more", OpenAccess);
        }
        if (PlayersPanel.IsVisible && !DialogOpen) await LoadPlayers(quiet: true);
    }

    private async void OpenAccess()
    {
        ShowFromTray();
        if (DialogOpen || !PlayersButton.IsEnabled) return;
        _selected = null;
        await ShowPlayers();
    }

    private static string Describe(SecurityNotice n)
    {
        string what = n.Event switch
        {
            "lockout" => Text.T("secLockout"),
            "register" => Text.T("secRegister"),
            "reset_requested" => Text.T("secResetRequested"),
            "password_reset" => Text.T("secPasswordReset"),
            "new_address" => Text.T("secNewAddress"),
            _ => n.Event,
        };
        string who = n.User.Length > 0 ? n.User : n.Event == "lockout" && n.Detail == "user" ? Text.T("secUnknownName") : "";
        return string.Join("  ·  ", new[] { what, who, n.Ip }.Where(p => p.Length > 0));
    }

    /// <summary>After "Server ready": what happened while this window was closed, and what the owner has to decide.</summary>
    private async Task CatchUpNotices()
    {
        if (!HasAccess) return;
        // the check of the web console's password runs a few seconds after the start
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (_state != State.Running) return;
        await FetchAccess();
        if (_access is { SicLocked: true }) HostLine(Text.T("acSicLocked"), LineKind.Warning);
        if (_access is { } now && SicProblem(now) is { } problem) HostLine(problem, LineKind.Warning);
        if (_access is { Enabled: true, Registration: true, Undecided: true } && !_settings.InvitationHintShown)
        {
            HostLine(Text.T("acUndecided"), LineKind.Warning);
            _settings.InvitationHintShown = true;
            _settings.Save();
        }

        if (await Query($"security --since {_settings.SecuritySeen ?? 0} --json", "securitylog") is not { } log || Whole(log, "newest") is not { } newest) return;
        // first start with this version, or the database was replaced: nothing to catch up on
        if (_settings.SecuritySeen is not { } seen || newest < seen)
        {
            _settings.SecuritySeen = newest;
            _settings.Save();
            return;
        }
        int missed = (int)Math.Min(Whole(log, "total") ?? 0, 9999);
        if (missed <= _unseen) return;
        _unseen = missed;
        ShowUnseen();
        HostLine(Text.F("secMissed", missed), LineKind.Warning);
        Notify(Text.T("secTitle"), Text.F("secMissed", missed), false, OpenAccess);
    }

    private async Task FetchAccess()
    {
        if (!HasAccess)
        {
            ForgetAccess();
            return;
        }
        if (await Query("authstatus --json", "authstatus") is not { ValueKind: JsonValueKind.Object } status)
        {
            // an old answer would look like the present state
            ForgetAccess();
            return;
        }
        var list = await Query("invites --json", "invites");
        var log = await Query("security --json", "securitylog");
        if (_state != State.Running)
        {
            // stopped meanwhile
            ForgetAccess();
            return;
        }
        _access = new Access(Bool(status, "enabled"), Bool(status, "registration"), Bool(status, "invitation"), Bool(status, "undecided"),
            Bool(status, "sicLocked"), Str(status, "sicProblem"), list is { } l ? (int)Math.Clamp(Whole(l, "defaultHours") ?? 72, 1, 720) : 72);
        (_invites, _notices, _noticesRead) = ([], [], false);
        if (list is { ValueKind: JsonValueKind.Object } i && i.TryGetProperty("invitations", out var rows) && rows.ValueKind == JsonValueKind.Array)
            _invites = [.. rows.EnumerateArray().Where(r => Whole(r, "id") != null).Select(r => new Invite(Whole(r, "id")!.Value, Str(r, "note"), Str(r, "state"), Str(r, "until"), Str(r, "user")))];
        _noteTexts.UnionWith(_invites.Select(n => n.Note).Where(n => n.Length > 0));
        if (log is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("notices", out var notices) && notices.ValueKind == JsonValueKind.Array)
        {
            _notices = [.. notices.EnumerateArray().Select(ReadNotice).OfType<SecurityNotice>().Reverse()];
            _noticesRead = true;
        }
    }

    /// <summary>Notes of all invitations seen since this window opened: the support package leaves them out.</summary>
    private readonly HashSet<string> _noteTexts = [];

    private void ForgetAccess() => (_access, _invites, _notices, _noticesRead) = (null, [], [], false);

    private static string? SicProblem(Access access) => access.SicProblem switch
    {
        "open" => Text.T("acSicOpen"),
        "starting" => Text.T("acSicStarting"),
        _ => null,
    };

    /// <summary>Part of <see cref="Shown"/>.</summary>
    private string ShownAccess() => _access + string.Join("\n", _invites) + string.Join("\n", _notices);

    // ---------- the overview: right side while no player is selected ----------

    private Button AccessRow()
    {
        int open = _invites.Count(i => i.State == "open");
        var row = new Button
        {
            Classes = { "flat" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 8),
            Background = _selected is null ? AppTheme.Brush("Active") : Avalonia.Media.Brushes.Transparent,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = Text.T("acTitle"), FontSize = 15, Foreground = AppTheme.Brush("Heading"), TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock
                    {
                        Text = Text.F("acRow", open) + (_unseen > 0 ? "  ·  " + Text.F("acRowNew", _unseen) : ""),
                        FontSize = 12, Foreground = AppTheme.Brush(_unseen > 0 ? "Highlight" : "Muted"), TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            },
        };
        row.Click += (_, _) =>
        {
            _selected = null;
            RenderPlayers();
        };
        return row;
    }

    private void RenderAccess()
    {
        if (_access is not { } access) return;
        PlayerDetail.Children.Add(new TextBlock { Text = Text.T("acTitle"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = AppTheme.Brush("Heading") });
        _detailStatus = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush("Highlight") };

        if (access.SicLocked)
        {
            var open = SideButton(Text.T("acOpenSic"));
            open.Click += (_, _) => OpenSic();
            PlayerDetail.Children.Add(HintBox(Text.T("acSicLocked"), open));
        }
        if (SicProblem(access) is { } problem)
        {
            var open = SideButton(Text.T("acOpenSic"));
            open.Click += (_, _) => OpenSic();
            PlayerDetail.Children.Add(HintBox(problem, access.SicProblem == "starting" ? open : null));
        }

        PlayerDetail.Children.Add(Heading(Text.T("acNewPlayers")));
        if (!access.Enabled)
        {
            PlayerDetail.Children.Add(Muted(Text.T("acProtectionOff")));
        }
        else
        {
            PlayerDetail.Children.Add(Muted(Text.T(!access.Registration ? "acClosed" : access.Invitation ? "acInvitation" : "acOpen")));
            var buttons = new WrapPanel();
            if (access.Registration)
            {
                var invite = SideButton(Text.T("inButton"), primary: true);
                invite.Click += (_, _) => ShowInvite(null);
                buttons.Children.Add(Spaced(invite));
                if (access.Undecided || !access.Invitation)
                {
                    var on = SideButton(Text.T("acRequire"));
                    on.Click += async (_, _) => await SwitchInvitation(true);
                    buttons.Children.Add(Spaced(on));
                }
                if (access.Undecided || access.Invitation)
                {
                    var off = SideButton(Text.T(access.Undecided ? "acKeepOpen" : "acLetIn"));
                    off.Click += async (_, _) => await SwitchInvitation(false);
                    buttons.Children.Add(Spaced(off));
                }
            }
            if (access.Undecided && access.Registration) PlayerDetail.Children.Add(HintBox(Text.T("acDecide"), null));
            PlayerDetail.Children.Add(buttons);
            foreach (var invite in _invites.Where(i => i.State == "open").Concat(_invites.Where(i => i.State != "open").Take(5))) PlayerDetail.Children.Add(InviteRow(invite));
        }

        PlayerDetail.Children.Add(Heading(Text.T("secHeading")));
        if (_notices.Count == 0) PlayerDetail.Children.Add(Muted(Text.T(_noticesRead ? "secNone" : "playersNoAnswer")));
        foreach (var notice in _notices) PlayerDetail.Children.Add(NoticeRow(notice));
        PlayerDetail.Children.Add(_detailStatus);
        MarkSeen();
    }

    private void MarkSeen()
    {
        if (!PlayersPanel.IsVisible || !IsVisible || WindowState == WindowState.Minimized) return;
        long newest = _notices.Count > 0 ? _notices.Max(n => n.Id) : 0;
        // the new ones stay marked until the view is opened again
        if (_markNewAfter == long.MaxValue) _markNewAfter = _settings.SecuritySeen ?? newest;
        if (newest > (_settings.SecuritySeen ?? -1))
        {
            _settings.SecuritySeen = newest;
            _settings.Save();
        }
        if (_unseen == 0) return;
        _unseen = 0;
        ShowUnseen();
    }

    private static Border HintBox(string text, Control? button)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 14,
            Children = { new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center } },
        };
        if (button != null) grid.Children.Add(Column(button, 1));
        return new Border { Background = AppTheme.Brush("Raised"), BorderBrush = new SolidColorBrush(Color.Parse("#C69026")), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10), Child = grid };
    }

    private static StackPanel TwoLines(string first, string second, bool marked) => new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new TextBlock { Text = first, FontSize = 14, Foreground = AppTheme.Brush(marked ? "Highlight" : "Heading"), TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = second, FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
        },
    };

    private Grid InviteRow(Invite invite)
    {
        string state = invite.State switch
        {
            "open" => Text.F("inOpen", invite.Until),
            "used" => invite.User.Length > 0 ? Text.F("inUsedBy", invite.User) : Text.T("inUsed"),
            "expired" => Text.F("inExpired", invite.Until),
            _ => Text.T("inRevoked"),
        };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2),
            Children = { TwoLines($"#{invite.Id}" + (invite.Note.Length > 0 ? "  ·  " + invite.Note : ""), state, false) },
        };
        if (invite.State != "open") return row;
        var revoke = SideButton(Text.T("inRevoke"));
        revoke.Padding = new Thickness(12, 5);
        revoke.MinWidth = 0;
        revoke.FontSize = 13;
        revoke.Click += async (_, _) =>
        {
            if (!await Confirm(Text.T("inRevoke"), Text.F("inRevokeText", "#" + invite.Id), Text.T("inRevoke"))) return;
            var reply = await Ask($"revokeinvite #{invite.Id}") ?? Text.T("playersNoAnswer");
            await LoadPlayers();
            _detailStatus.Text = reply;
        };
        row.Children.Add(Column(revoke, 1));
        return row;
    }

    private Control NoticeRow(SecurityNotice notice)
    {
        var lines = TwoLines(Describe(notice), notice.Time, notice.Id > _markNewAfter || _markNewAfter == long.MaxValue && notice.Id > (_settings.SecuritySeen ?? long.MaxValue));
        if (_players.All(p => p.Id != notice.Profile)) return lines;
        var row = new Button { Classes = { "flat" }, Padding = new Thickness(0, 2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Content = lines };
        ToolTip.SetTip(row, Text.T("secToPlayer"));
        row.Click += (_, _) =>
        {
            _selected = notice.Profile;
            RenderPlayers();
        };
        return row;
    }

    private async Task SwitchInvitation(bool on)
    {
        if (!on && _access is { Undecided: false } && !await Confirm(Text.T("acLetIn"), Text.T("acLetInText"), Text.T("acLetIn"))) return;
        var reply = await Ask("requireinvite " + (on ? "on" : "off")) ?? Text.T("playersNoAnswer");
        await LoadPlayers();
        _detailStatus.Text = reply;
    }

    // ---------- the invitation dialog ----------

    /// <param name="player">Null for a new player, else an existing profile that gets a new setup code.</param>
    private void ShowInvite(Player? player)
    {
        if (DialogOpen) return;
        _inviteProfile = player?.Id;
        InviteTitle.Text = player is null ? Text.T("inTitle") : Text.F("inTitleFor", player.Account);
        InviteText.Text = Text.T(player is null ? "inText" : "inTextFor");
        var (addresses, localOnly) = OwnAddresses();
        InviteLocalOnly.Text = Text.T("inLocalOnly");
        InviteLocalOnly.IsVisible = localOnly;
        InviteAddressBox.Text = _settings.InviteAddress ?? addresses.FirstOrDefault() ?? "";
        InviteSuggestions.Children.Clear();
        foreach (var address in addresses.Prepend(_settings.InviteAddress).OfType<string>().Distinct().Take(6))
        {
            var suggestion = new Button { Classes = { "flat" }, Content = address, FontSize = 13, Padding = new Thickness(8, 4) };
            suggestion.Click += (_, _) => InviteAddressBox.Text = address;
            InviteSuggestions.Children.Add(suggestion);
        }
        InviteNotePanel.IsVisible = player is null;
        InviteNoteBox.Text = "";
        InviteHoursBox.Text = (_access?.Hours ?? 72).ToString();
        InvitePinBox.IsChecked = true;
        InviteError.Text = "";
        InviteCreate.IsEnabled = true;
        OpenDialog(InvitePanel);
        InviteAddressBox.Focus();
        InviteAddressBox.SelectAll();
    }

    private async Task CreateInvite()
    {
        if (!InviteCreate.IsEnabled) return;
        string address = InviteAddressBox.Text?.Trim() ?? "";
        if (address.Length == 0 || address.Any(char.IsWhiteSpace) || address.StartsWith('-'))
        {
            InviteError.Text = Text.T("inErrAddress");
            return;
        }
        if (!int.TryParse(InviteHoursBox.Text?.Trim(), out int hours) || hours is < 1 or > 720)
        {
            InviteError.Text = Text.T("inErrHours");
            return;
        }
        // a word with two dashes in the note would be read as an option
        string note = _inviteProfile is null ? " " + (InviteNoteBox.Text ?? "").ReplaceLineEndings(" ").Replace("--", "–").Trim() : "";
        InviteError.Text = "";
        InviteCreate.IsEnabled = false;
        JsonElement? answer;
        try
        {
            answer = await Query($"invite {address}{(_inviteProfile is { } id ? " --profile " + id : "")} --hours {hours}{(InvitePinBox.IsChecked == true ? "" : " --nopin")} --json{note}".TrimEnd(), "invite");
        }
        finally
        {
            InviteCreate.IsEnabled = true;
        }
        if (answer is not { } made)
        {
            InviteError.Text = Text.T("playersNoAnswer");
            return;
        }
        if (Str(made, "text") is not { Length: > 0 } text)
        {
            InviteError.Text = Text.T(Str(made, "error") switch
            {
                "bad-address" => "inErrAddress",
                "bad-hours" => "inErrHours",
                "no-certificate" => "inErrCertificate",
                "registration-closed" => "acClosed",
                "disabled" => "acProtectionOff",
                "blocked" or "no-profile" => "inErrBlocked",
                "bad-username" => "inErrName",
                "too-many" => "inErrTooMany",
                _ => "inErrOther",
            });
            return;
        }
        _settings.InviteAddress = Str(made, "address");
        _settings.Save();
        HostLine(Text.F("inCreated", Str(made, "until")), LineKind.Host);
        // Esc closed the dialog meanwhile: the invitation exists, so it is shown all the same
        ShowSecret(text);
        SecretTitle.Text = InviteTitle.Text;
        SecretHint.Text = Text.F("inSecretHint", Str(made, "address"), Str(made, "until"));
        await LoadPlayers(quiet: true, redraw: true);
    }

    /// <summary>Addresses of this computer with the server's port, those with a gateway first. The public address is not looked up.</summary>
    private (List<string> Addresses, bool LocalOnly) OwnAddresses()
    {
        string? ip = null;
        int port = 0;
        try { ReadListen(RuntimeFolder, ref ip, ref port); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (port <= 0) port = 6969;
        if (IPAddress.TryParse(ip, out var listen))
        {
            if (IPAddress.IsLoopback(listen)) return ([], true);
            if (listen.AddressFamily == AddressFamily.InterNetwork && !listen.Equals(IPAddress.Any)) return ([$"{listen}:{port}"], false);
        }
        try
        {
            return (NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .SelectMany(p => p.UnicastAddresses.Select(a => a.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(a => $"{a}:{port}").Distinct().ToList(), false);
        }
        catch (NetworkInformationException)
        {
            return ([], false);
        }
    }
}
