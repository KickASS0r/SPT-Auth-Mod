using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Выбор сервера (локальный или сервер кента для Fika), добавление серверов и окно «Хостинг для кентов».
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<ServerChoice> _serverChoices = [];
    private readonly ObservableCollection<HostAddress> _hostAddresses = [];
    private bool _suppressServerSelect;

    private void SetupServers()
    {
        ServerList.ItemsSource = _serverChoices;
        ServerList.SelectionChanged += async (_, _) => await OnServerSelectedAsync();
        HostAddressList.ItemsSource = _hostAddresses;

        SetupInvitation();
        CancelAddServerButton.Click += (_, _) => Dismiss(LeaveModal);
        ConfirmAddServerButton.Click += async (_, _) => await AddServerAsync();
        CloseHostButton.Click += (_, _) => Dismiss(LeaveModal);
        OpenHostButton.Click += (_, _) => OpenForFriends();
        RestartServerButton.Click += async (_, _) =>
        {
            if(Locked||IsGameRunning()||!_server.StartedByUs)return;
            _editing=true; HostPanel.IsEnabled=false;
            try{await StopOwned();await InitAsync();}
            catch(Exception ex){ShowError(ex.Message);}
            finally{_editing=false;HostPanel.IsEnabled=true;UpdatePlayButton();DrawProfiles();}
        };
        PublicIpButton.Click += async (_, _) => await ShowPublicIpAsync();
        FikaGuideButton.Click += (_, _) => OpenUrl(Links.FikaHosting);

        RebuildServerChoices();
        UpdateServerLabel();
    }

    private void RebuildServerChoices()
    {
        _suppressServerSelect = true;
        _serverChoices.Clear();
        _serverChoices.Add(new ServerChoice { Title = Loc.T("local"), Address = _settings.ServerAddress, IsLocal = true });
        foreach (var s in _settings.Servers)
            _serverChoices.Add(new ServerChoice { Title = s.Name, Address = s.Address });

        ServerList.SelectedItem = _settings.SelectedRemote is { } r
            ? _serverChoices.FirstOrDefault(c => !c.IsLocal && c.Address == r.Address)
            : _serverChoices[0];
        _suppressServerSelect = false;
    }

    private void UpdateServerLabel()
    {
        var remote = _settings.SelectedRemote;
        ServerStatusText.Text = remote?.Name ?? Loc.T("local");
        ToolTip.SetTip(ServerStatusText,_settings.CurrentAddress);
        RenderForgeBadge();
    }

    private async Task OnServerSelectedAsync()
    {
        if (Locked || _suppressServerSelect || ServerList.SelectedItem is not ServerChoice choice) return;
        var newSelection = choice.IsLocal ? null : choice.Address;
        if (newSelection == _settings.SelectedServer) return;

        ServerButton.Flyout?.Hide();
        _settings.SelectedServer = newSelection;
        _settings.Save();
        UpdateServerLabel();

        // профили у каждого сервера свои
        _current = null;
        _profiles.Clear();
        UpdateAccount();
        await InitAsync();
    }

    /// <summary>Подключение к чужому серверу: свой не поднимаем, просто стучимся несколько раз.</summary>
    private async Task ConnectRemoteAsync()
    {
        var remote = _settings.SelectedRemote;
        LoadingTitle.Text = Loc.F("connectingRemote", remote?.Name ?? _settings.CurrentAddress);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (await _api!.PingAsync()) return;
            if(_api.PendingFingerprint!=null)break;
            await Task.Delay(2000);
        }

        var reason = _api!.LastPingError is null ? "" : "\n\n" + Loc.F("lastPingError", _api.LastPingError);
        throw new InvalidOperationException(
            Loc.F("errRemoteUnreachable", remote?.Name ?? "?", _settings.CurrentAddress) + reason);
    }

    // ------------------------------------------------------------ меню серверов

    private void OnAddServer(object? sender, RoutedEventArgs e)
    {
        ServerButton.Flyout?.Hide();
        ServerNameBox.Text = "";
        ServerAddrBox.Text = "";
        ResetInviteFields();
        AddServerError.IsVisible = false;
        ShowModal(AddServerPanel);
        ServerInviteBox.Focus();
    }

    private async void OnDeleteServer(object? sender, RoutedEventArgs e)
    {
        if (Locked || sender is not Button { Tag: string address }) return;
        _settings.Servers.RemoveAll(s => s.Address == address);
        _ = _passwords.ForgetAsync(address);
        _authTokens.Remove(address);
        if (_joining?.Address == address) UndoJoining();
        if (_invitation?.Address == address) _invitation = null;
        var wasSelected = _settings.SelectedServer == address;
        if (wasSelected) _settings.SelectedServer = null;
        _settings.LastProfiles.Remove(address);
        _settings.Save();
        RebuildServerChoices();
        UpdateServerLabel();
        if (wasSelected)
        {
            ServerButton.Flyout?.Hide();
            _current = null;
            await InitAsync();
        }
    }

    /// <summary>Из окна ошибки: открыть меню серверов прямо над кнопкой (нижняя панель закрыта затемнением).</summary>
    private void OnErrorChangeServer(object? sender, RoutedEventArgs e)
    {
        RebuildServerChoices();
        ServerButton.Flyout?.ShowAt(ErrorChangeServerButton);
    }

    private void OnHosting(object? sender, RoutedEventArgs e)
    {
        ServerButton.Flyout?.Hide();
        RefreshHostingPanel();
        ShowModal(HostPanel);
    }

    private async Task AddServerAsync()
    {
        if(Locked||!AddServerPanel.IsVisible||_isDismissing)return;
        // also when it was pasted into the address field
        var invitation = string.IsNullOrWhiteSpace(ServerInviteBox.Text) && LooksLikeInvitation(ServerAddrBox.Text) ? ServerAddrBox.Text : ServerInviteBox.Text;
        if (!string.IsNullOrWhiteSpace(invitation)) { await JoinAsync(invitation); return; }
        var raw = ServerAddrBox.Text?.Trim() ?? "";
        if (raw.Length == 0) { ShowAddServerError(Loc.T("errAddrEmpty")); return; }

        var address = Settings.NormalizeAddress(raw);
        if(!Settings.GoodAddress(address)){ShowAddServerError(R("Проверь адрес и порт","Check address and port"));return;}
        if (address == _settings.ServerAddress || _settings.Servers.Any(s => s.Address == address))
        {
            ShowAddServerError(Loc.T("errServerExists"));
            return;
        }

        var name = string.IsNullOrWhiteSpace(ServerNameBox.Text) ? Net.HostOf(address) : ServerNameBox.Text.Trim();
        _settings.Servers.Add(new ServerEntry { Name = name, Address = address });
        _settings.SelectedServer = address;
        _settings.Save();
        await ServerChangedAsync();
    }

    /// <summary>Another server was selected by the launcher itself: connect to it.</summary>
    private async Task ServerChangedAsync()
    {
        RebuildServerChoices();
        UpdateServerLabel();
        _current = null;
        _profiles.Clear();
        UpdateAccount();
        await InitAsync();
    }

    private void ShowAddServerError(string text)
    {
        AddServerError.Text = text;
        AddServerError.IsVisible = true;
    }

    /// <summary>Закрыть модальное окно: вернуться на главный экран или к ошибке, если лаунчер ещё не готов.</summary>
    private void LeaveModal()
    {
        if (_ready) ShowMain();
        else ShowError(_lastError ?? "");
    }

    // ------------------------------------------------------------ хостинг

    private void RefreshHostingPanel()
    {
        var info = Hosting.Read(_settings);
        var ok = new SolidColorBrush(Color.Parse("#7CCB6A"));
        var bad = new SolidColorBrush(Color.Parse("#E2652B"));

        FikaStatusText.Text = info.FikaInstalled ? Loc.T("fikaFound") : Loc.T("fikaMissing");
        FikaStatusText.Foreground = info.FikaInstalled ? ok : bad;

        var file = info.ConfigPath is null ? "" : Path.GetFileName(info.ConfigPath);
        HostConfigText.Text = info.ConfigPath is null ? Loc.T("hostConfigMissing")
            : info.IsOpen ? Loc.F("hostConfigOpen", file)
            : Loc.F("hostConfigClosed", file, info.Ip ?? "?");
        HostConfigText.Foreground = info.IsOpen ? ok : bad;
        if (info.FikaConfigMissing) HostConfigText.Text += "\n" + Loc.T("hostNoFikaConfig");

        OpenHostButton.IsVisible = Local && info.FikaInstalled && info.ConfigPath!=null && info.Ip!=null;
        OpenHostButton.Content=info.IsOpen?R("Вернуть локальный режим","Local only"):R("Открыть для друзей…","Enable hosting…");
        if(info.IsOpen)HostConfigText.Text=R("В конфиге выбраны все IPv4-интерфейсы. Нужен перезапуск.","Configured for all IPv4 interfaces. Restart required.");
        HostOpenedText.IsVisible = false;
        RestartServerButton.IsVisible = false;

        var port = Net.PortOf(_settings.ServerAddress);
        _hostAddresses.Clear();
        foreach (var (nic, ip) in Net.LocalAddresses())
            _hostAddresses.Add(new HostAddress { Label = nic, Value = $"{ip}:{port}" });
    }

    private async void OpenForFriends()
    {
        var info = Hosting.Read(_settings);
        if (!Local||Locked||IsGameRunning()||!info.FikaInstalled||info.ConfigPath is null||info.Ip==null)return;
        try
        {
            if(!info.IsOpen)
            {
            bool yes=await Confirm(R("Открыть сервер Fika?","Enable Fika hosting?"),
               R("После перезапуска сервер будет слушать все IPv4-интерфейсы. Подключаться смогут другие устройства, которым доступен сервер. Проверь права доступа.","After restart the server will listen on all IPv4 interfaces. Review network access first.")+
               "\n\nfika.jsonc · ip / backendIp → 0.0.0.0",R("Открыть","Enable"),null,true);
            if(Locked||IsGameRunning())return;
            // the question took the place of this panel: whatever the answer, its result is shown here
            RefreshHostingPanel();
            ShowModal(HostPanel);
            if(!yes)return;
            }
            Hosting.Change(info.ConfigPath,!info.IsOpen);
            RefreshHostingPanel();
            HostOpenedText.Text = Loc.T("hostOpened");
            HostOpenedText.IsVisible = true;
            RestartServerButton.IsVisible = _server.StartedByUs;
        }
        catch (Exception ex)
        {
            HostOpenedText.Text = ex.Message;
            HostOpenedText.IsVisible = true;
        }
    }

    private async Task ShowPublicIpAsync()
    {
        PublicIpButton.IsEnabled = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var ip = (await http.GetStringAsync(Links.PublicIpService)).Trim();
            var port = Net.PortOf(_settings.ServerAddress);
            _hostAddresses.Insert(0, new HostAddress { Label = Loc.T("publicIpLabel"), Value = $"{ip}:{port}" });
        }
        catch (Exception ex)
        {
            HostOpenedText.Text = Loc.F("publicIpFailed", ex.Message);
            HostOpenedText.IsVisible = true;
        }
        finally
        {
            PublicIpButton.IsEnabled = true;
        }
    }

    private async void OnCopyAddress(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value } button || Clipboard is null) return;
        try { await Clipboard.SetTextAsync(value); }
        catch(Exception ex){HostOpenedText.Text=ex.Message;HostOpenedText.IsVisible=true;return;}
        var old = button.Content;
        button.Content = Loc.T("copied");
        await Task.Delay(1200);
        button.Content = old;
    }
}
