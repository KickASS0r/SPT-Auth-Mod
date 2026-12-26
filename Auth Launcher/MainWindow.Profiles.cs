using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SptAuth.Services;

namespace SptAuth;

public partial class MainWindow
{
    Backups Vault=>new(_settings.Runtime);
    bool Local=>_settings.SelectedRemote==null && Net.Loopback(_settings.CurrentAddress);
    bool LocalReady=>Local && _ready && _serverState==ServerState.Online;
    bool _editing, _starting, _refreshing, _ending;
    bool Locked=>_busy||_editing||_starting||_ending||_refreshing;
    static IBrush Ink(string color)=>Brush.Parse(color);
    void DrawProfiles()
    {
        SideCount.Text=_profiles.Count.ToString("D2");
        SideRows.Children.Clear();
        foreach(var p in _profiles)
        {
            var badge=new Border{Width=38, Height=38, CornerRadius=new(2), ClipToBounds=true,
                Background=AppTheme.Brush("Badge"),Child=(p.Avatar??Art("avatar.jpg")) is {} bitmap
                ? new Image{Source=bitmap,Stretch=Stretch.UniformToFill}
                :new TextBlock{Text=p.Initial,Foreground=Brushes.White,FontSize=20,FontWeight=FontWeight.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            var portrait=badge.Child!;
            badge.Child=null;
            var shade=new Border{Background=Brushes.Black,IsHitTestVisible=false};
            shade.Classes.Add("avatarShade");
            badge.Child=new Panel{Children={portrait,shade}};
            RenderOptions.SetRequiresFullOpacityHandling(badge,true);
            var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Spacing=3};
            bool protectedRow=_access.Get(p.ProfileId)!=null;
            var titleRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
            titleRow.Children.Add(new TextBlock{Text=p.DisplayName,FontSize=16,Foreground=AppTheme.Brush("Text"),
                TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=protectedRow?138:156,FontWeight=FontWeight.SemiBold});
            if(protectedRow)
            {
                var padlock=new PathIcon{Width=10,Height=13,VerticalAlignment=VerticalAlignment.Center,
                    Foreground=AppTheme.Brush("Muted"),Data=Geometry.Parse(
                    "M2,8 V5 A5,5 0 0 1 12,5 V8 H14 V18 H0 V8 Z M4,8 H10 V5 A3,3 0 0 0 4,5 Z M6,13 V16 H8 V13 A1.65,1.65 0 1 0 6,13 Z")};
                titleRow.Children.Add(padlock);
            }
            text.Children.Add(titleRow);
            text.Children.Add(new TextBlock{Text=p.Invalid?R("Ошибка","Invalid"):p.Subtitle,FontSize=12,Foreground=AppTheme.Brush("Muted"),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=156});
            var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=11,Children={badge,text}};
            var select=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,
                Padding=new(18,10,4,10),Cursor=new Cursor(StandardCursorType.Hand)};
            int shadeEpoch=0;
            shade.Opacity=p==_current ? .24 : 0;
            async void UpdateShade(bool animate)
            {
                int epoch=++shadeEpoch;
                double target=p==_current || select.IsPointerOver ? .24 : 0;
                if(!animate || !AnimateInterface || !CanDraw){shade.Opacity=target;return;}
                await Fade(shade,target,()=>epoch==shadeEpoch,160);
            }
            select.Tag=(Action<bool>)UpdateShade;
            select.PointerEntered+=(_,_)=>UpdateShade(true);
            select.PointerExited+=(_,_)=>UpdateShade(true);
            select.Classes.Add("profileRow");
            select.Click+=(_,_)=>{if(!Locked && _ready && !ModalBackdrop.IsVisible) ChooseProfile(p);};
            var frame=new Border{Height=58,Padding=new(3,0,0,0),Child=select};
            var commands=new StackPanel { Width=277, Margin=new(0,5) };
            void Option(string title,string image,string symbol,Action fn,bool enabled=true,bool danger=false)
            {
                var action=new Button { IsEnabled=enabled };
                action.Classes.Add("menu");
                Tool(action,image,title,symbol,danger);
                action.Click+=(_,_)=>
                {
                    if(!ProfileOverlay.IsHitTestVisible)return;
                    CloseProfileMenu();
                    if(!Locked && _profiles.Contains(p) && !ModalBackdrop.IsVisible)
                    {
                        if(!CanEnter(p.ProfileId))ChooseProfile(p,fn);
                        else fn();
                    }
                };
                commands.Children.Add(action);
            }
            Option(R("Доступ и запуск","Access and startup"),"icon_key","◇",()=>EditAccess(p),!p.Invalid);
            Option(Loc.T("menuAvatar"),"icon_profile","◉",()=>OnMenuAvatar(p,new()));
            if(p.Avatar!=null)Option(Loc.T("menuAvatarRemove"),"icon_reset","×",()=>OnMenuAvatarRemove(p,new()));
            commands.Children.Add(new Border{Height=1,Background=AppTheme.Brush("Line"),Margin=new(16,5)});
            if(OffersTransfer(p))
            {
                Option(FetchLabel,"icon_filecheck","↓",()=>Fetch(p));
                Option(SendLabel,"icon_filecheck","↑",()=>Send(p));
            }
            bool allow=LocalReady&&!p.Invalid;
            Option(R("Создать копию","Back up"),"icon_filecheck","+",()=>_=ChangeProfile(p,"manual"),allow);
            Option(R("Сбросить прогресс…","Reset progress…"),"icon_reset","↶",()=>_=ChangeProfile(p,"wipe"),allow&&!p.Wipe);
            Option(R("Удалить профиль…","Delete profile…"),"icon_exit","×",()=>_=ChangeProfile(p,"delete"),allow,true);
            frame.ContextRequested+=(_,e)=>{
                e.Handled=true;
                if(Locked||!_ready||ModalBackdrop.IsVisible||!_profiles.Contains(p))return;
                var pos=e.TryGetPosition(Stage,out var at)?at:frame.TranslatePoint(new Point(52,24),Stage)??new Point(50,160);
                OpenProfileMenu(commands,pos);
            };
            SideRows.Children.Add(frame);
        }
        UpdateProfileMarker(false);
    }

    private TaskCompletionSource<bool>? _confirmation;
    private TaskCompletionSource<Snapshot?>? _backupChoice;
    private string? _requiredLogin;
    private bool _confirmPassword;
    private bool _savingBackup;

    private void SetupBackups()
    {
        ConfirmLogin.TextChanged+=(_,_)=>ConfirmYes.IsEnabled=_confirmPassword ? !string.IsNullOrEmpty(ConfirmLogin.Text) : _requiredLogin==null || ConfirmLogin.Text==_requiredLogin;
        ConfirmNo.Click+=(_,_)=>CloseConfirmation(false);
        ConfirmYes.Click+=(_,_)=>{if(ConfirmYes.IsEnabled)CloseConfirmation(true);};
        BackupClose.Click+=(_,_)=>CloseBackupPicker(null);
        BackupRestore.Click+=(_,_)=>{if(BackupsList.SelectedItem is Snapshot item)CloseBackupPicker(item);};
        BackupsList.SelectionChanged+=(_,_)=>BackupDelete.IsEnabled=BackupRestore.IsEnabled=!_savingBackup && BackupsList.SelectedItem is Snapshot;
        BackupDelete.Click+=async (_,_)=>await DeleteSelectedBackup();
        BackupFolder.Click+=(_,_)=>{
            try{Directory.CreateDirectory(Vault.Root);OpenPath(Vault.Root);}
            catch(Exception ex){BackupsHint.Text=R("Не удалось открыть папку. ","Could not open folder. ")+ex.Message;}
        };
        BackupCreate.Click+=async (_,_)=>await SaveBackupHere();
        KeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape || _isDismissing)return;
            if(ConfirmPanel.IsVisible){e.Handled=true;CloseConfirmation(false);}
            else if(BackupsPanel.IsVisible && !_savingBackup){e.Handled=true;CloseBackupPicker(null);}
        };
        Closed+=(_,_)=>{_confirmation?.TrySetResult(false);_backupChoice?.TrySetResult(null);};
    }

    private bool _keepConfirmationOnAccept;
    private void CloseConfirmation(bool result)
    {
        if(_isDismissing || _confirmation==null)return;
        if(result && _keepConfirmationOnAccept)
        {
            var pending=_confirmation;
            _confirmation=null;
            ConfirmYes.IsEnabled=ConfirmNo.IsEnabled=ConfirmLogin.IsEnabled=false;
            pending.TrySetResult(true);
            return;
        }
        Dismiss(()=>{
            var pending=_confirmation;_confirmation=null;
            ShowMain();
            pending?.TrySetResult(result);
        });
    }

    private Task<bool> Confirm(string title,string body,string action,string? required=null,bool danger=false,bool keepOnAccept=false,bool password=false)
    {
        _confirmation=new(TaskCreationOptions.RunContinuationsAsynchronously);
        _requiredLogin=required;
        _confirmPassword=password && required!=null;
        ConfirmLogin.PasswordChar=_confirmPassword?'*':'\0';
        _keepConfirmationOnAccept=keepOnAccept;
        ConfirmNo.IsEnabled=ConfirmLogin.IsEnabled=true;
        ConfirmTitle.Text=title;ConfirmBody.Text=body;ConfirmYes.Content=action;
        ConfirmPrompt.Text=_confirmPassword
            ?R("Введи пароль от сервера для подтверждения","Enter your server password to confirm")+"  ·  "+required
            :R("Введи логин для подтверждения","Type the login to confirm")+"  ·  "+required;
        ConfirmPrompt.IsVisible=ConfirmLogin.IsVisible=required!=null;
        ConfirmLogin.Text="";
        ConfirmYes.IsEnabled=required==null;
        ConfirmYes.Background=danger?Ink("#EC9B73"):AppTheme.Brush("Accent");
        ShowModal(ConfirmPanel);
        if(required!=null)ConfirmLogin.Focus();
        return _confirmation.Task;
    }

    private async Task SaveBackupHere()
    {
        if(_savingBackup || _current is not {} profile || !LocalReady || IsGameRunning())return;
        _savingBackup=true;
        BackupCreate.IsEnabled=BackupClose.IsEnabled=BackupDelete.IsEnabled=BackupRestore.IsEnabled=false;
        try
        {
            var vault=Vault;
            var path=await Task.Run(()=>vault.Save(profile.ProfileId,profile.Username,"manual"));
            await RefreshBackupList(path);
            BackupsHint.Text=R("Копия сохранена. Выбери её в списке, чтобы восстановить.","Backup saved. Select it in the list to restore.");
        }
        catch(Exception ex){BackupsHint.Text=R("Не удалось сохранить копию. ","Backup failed. ")+ex.Message;}
        finally
        {
            _savingBackup=false;
            BackupCreate.IsEnabled=LocalReady && _current is {Invalid:false};
            BackupClose.IsEnabled=true;
            BackupDelete.IsEnabled=BackupRestore.IsEnabled=BackupsList.SelectedItem is Snapshot;
        }
    }

    private async Task DeleteSelectedBackup()
    {
        if(_savingBackup || BackupsList.SelectedItem is not Snapshot item)return;
        _savingBackup=true;
        BackupDelete.IsEnabled=BackupCreate.IsEnabled=BackupClose.IsEnabled=BackupRestore.IsEnabled=false;
        try
        {
            if(!await ShowAcknowledgement(Loc.T("deleteBackup"),Loc.F("deleteBackupPrompt",item.User,item.TimeLabel),ask:true))return;
            var vault=Vault;
            await Task.Run(()=>vault.Delete(item));
            await RefreshBackupList();
        }
        catch(Exception ex){await ShowAcknowledgement(Loc.T("errTitle"),ex.Message);}
        finally
        {
            _savingBackup=false;
            BackupCreate.IsEnabled=LocalReady && _current is {Invalid:false};
            BackupClose.IsEnabled=true;
            BackupDelete.IsEnabled=BackupRestore.IsEnabled=BackupsList.SelectedItem is Snapshot;
        }
    }

    private async Task RefreshBackupList(string? selectPath=null)
    {
        var snapshots=await Task.Run(Vault.List);
        BackupsList.ItemsSource=snapshots;
        BackupsEmpty.IsVisible=snapshots.Count==0;
        BackupsEmpty.Text=R("Копий пока нет.\nСоздай первую кнопкой внизу или запусти игру через SPT AUTH.","No backups yet.\nCreate one below or launch the game using SPT AUTH.");
        if(selectPath!=null)BackupsList.SelectedItem=snapshots.FirstOrDefault(s=>s.Path==selectPath);
    }

    private async Task<Snapshot?> PickBackup()
    {
        _backupChoice=new(TaskCreationOptions.RunContinuationsAsynchronously);
        BackupsTitle.Text=R("РЕЗЕРВНЫЕ КОПИИ","PROFILE BACKUPS");
        BackupsHint.Text=R("Для отката выбери дату и нажми «Восстановить». Игра должна быть закрыта. Моды и настройки игры в копию не входят.",
            "Select a date and press Restore. Close the game first. Mods and game settings are excluded.");
        BackupCreate.Content=R("Создать копию","Create backup");
        BackupFolder.Content=R("Открыть папку","Open folder");
        BackupRestore.Content=R("Восстановить…","Restore…");
        BackupCreate.IsEnabled=LocalReady && _current is {Invalid:false};
        ToolTip.SetTip(BackupCreate,_current==null?R("Сначала выбери профиль","Select a profile first"):_current.DisplayName);
        BackupDelete.IsEnabled=BackupRestore.IsEnabled=false;
        await RefreshBackupList();
        ShowModal(BackupsPanel);
        return await _backupChoice.Task;
    }

    private void CloseBackupPicker(Snapshot? selected)
    {
        if(_savingBackup||_isDismissing)return;
        Dismiss(()=>{
            var pending=_backupChoice;_backupChoice=null;
            ShowMain();
            pending?.TrySetResult(selected);
        });
    }

    async Task ChangeProfile(MiniProfile p,string reason)
    {
        if(!LocalReady||Locked||_api==null||!_profiles.Contains(p)||!CanEnter(p.ProfileId))return;
        if(IsGameRunning()){SetStatus(Loc.T("exitGameRunning"));return;}
        _editing=true; UpdatePlayButton();
        bool request=false;
        try
        {
            var wipe=reason=="wipe";
            var title=wipe?R("Сбросить прогресс","Reset progress"):R("Удалить профиль","Delete profile");
            if(reason!="manual"&&!await Confirm(title,
                $"{p.DisplayName}   ·   {p.Subtitle}\n{p.Username}   /   {p.Edition}\n{_settings.CurrentAddress}\n\n"+
                (wipe?R("При следующем входе персонаж начнёт заново.","The next login starts a new character."):R("Профиль будет удалён с локального сервера.","This profile will be removed from the local server."))+
                "\n"+R("Сначала сохранится резервная копия.","A backup will be saved first."),title,p.Username,true,keepOnAccept:true,password:_authServer))return;
            var serverPassword=_authServer?ConfirmLogin.Text??"":null;
            ConfirmLogin.Text="";
            var vault=Vault;
            await Task.Run(()=>vault.Save(p.ProfileId,p.Username,reason));
            if(reason=="manual"){SetStatus(R("Копия сохранена","Backup saved"));return;}
            if(IsGameRunning()||!LocalReady||_api==null)throw new InvalidOperationException(Loc.T("exitGameRunning"));
            request=true;
            bool accepted;
            List<MiniProfile> profiles;
            string rejected=R("Сервер отклонил запрос","Server rejected request");
            if(serverPassword!=null)
            {
                // Authenticator: launcher wipe/remove routes are closed; the server checks the password again
                var reply=wipe?await _api.AuthWipeAsync(serverPassword,p.Edition):await _api.AuthRemoveAsync(serverPassword);
                accepted=reply.Ok;
                if(!accepted)rejected=AuthMessage(reply);
                else if(!wipe){_authTokens.Remove(_api.Address);await _passwords.ForgetAsync(_api.Address);}
                if(accepted && !wipe)await _api.AuthLogoutAsync();
                profiles=await _api.GetProfilesAsync();
            }
            else
            {
                var result=await _api.ChangeProfileAsync(p,wipe);
                accepted=result.Response;
                profiles=result.Profiles??await _api.GetProfilesAsync();
            }
            if(!accepted || (!wipe && profiles.Any(x=>x.ProfileId==p.ProfileId)))
            {
                ApplyProfiles(profiles);
                await DismissAsync(ShowMain);
                SetStatus(rejected);
                return;
            }
            if(!wipe)
            {
                if(_settings.LastProfiles.GetValueOrDefault(_settings.CurrentAddress)==p.Username)_settings.LastProfiles.Remove(_settings.CurrentAddress);
                if(_settings.LastProfile==p.Username)_settings.LastProfile=null;
                if(_settings.StartupProfiles.GetValueOrDefault(_settings.CurrentAddress)==p.ProfileId)_settings.StartupProfiles.Remove(_settings.CurrentAddress);
                if(_current==p){_activeId=null;_current=null;}
                _settings.Save();
            }
            SetStatus(null);
            await ShowAcknowledgement(Loc.T("success"),Loc.T("profileBackupSaved"),keepForDismiss:true);
            await DismissAsync(()=>{
                ApplyProfiles(profiles);
                ShowMain();
                if(_profiles.Count==0)ShowEntryPanel();
            });
        }
        catch(Exception ex)
        {
            if(request)await RefreshSafeAsync();
            if(ConfirmPanel.IsVisible)await DismissAsync(ShowMain);
            SetStatus(ex.Message);
        }
        finally{_editing=false;UpdatePlayButton();DrawProfiles();PromptPending();}
    }

    async Task ShowBackups()
    {
        if(Locked||!Local||IsGameRunning())return;
        _editing=true; UpdatePlayButton();
        try
        {
            var v=Vault;
            if(await PickBackup() is not {} selected)return;
            if(!CanEnter(selected.Id) && !await RequestAccess(selected.Id,selected.User,false))return;
            if(!await Confirm(R("Восстановить профиль","Restore profile"),selected+"\n\n"+
                R("Профиль целиком вернётся к состоянию этой копии. Изменения после её создания откатятся. Перед заменой сохранится текущая версия. Сервер, запущенный через SPT AUTH, перезапустится. Внешний сервер нужно закрыть самостоятельно.","The whole profile will return to this backup. Later changes will be rolled back. Your current profile will be backed up first. SPT AUTH will restart its own server. Close an externally started server yourself."),
                R("Восстановить","Restore"),selected.User,true))return;
            bool Offline()=>!IsGameRunning()&&!_modManager.LocalServerRunning();
            if(!_server.StartedByUs && !Offline())throw new InvalidOperationException(R("Закрой игру и внешний сервер SPT перед восстановлением профиля.","Close the game and externally started SPT server before restoring."));
            if(_server.StartedByUs)await StopOwned();
            try { await Task.Run(()=>v.Restore(selected,Offline)); _current=null;_activeId=selected.Id;
                _settings.LastProfiles[_settings.CurrentAddress]=selected.User; _settings.Save(); }
            finally {await InitAsync();}
        }
        catch(Exception e){SetStatus(e.Message);if(ModalBackdrop.IsVisible)ShowError(e.Message);}
        finally{_editing=false;UpdatePlayButton();DrawProfiles();PromptPending();}
    }

    /// <summary>Saves and stops our own server. When it does not react at all, the user may end it by force.</summary>
    async Task StopServerOrAsk()
    {
        var game=_settings.ResolveGamePath();
        try{await _server.StopAsync(game);}
        catch(ServerSilentException silent)
        {
            // after the game or from the tray the window is hidden, and the notice would lie above the question
            if(!IsVisible || WindowState==WindowState.Minimized)ShowFromTray();
            ShutdownNotice.IsVisible=ShutdownBlocker.IsVisible=false;
            if(!await Confirm(silent.Saved?R("Сервер не завершается","The server does not end"):R("Сервер не отвечает","The server does not answer"),
                silent.Saved?silent.Message+"\n\n"+R("Завершить его принудительно? Профили уже сохранены.","End it by force? The profiles are already saved."):
                R("Сервер не ответил на запрос о сохранении и завершении. Так бывает, когда серверные моды отключены или отсутствуют. Завершить его принудительно? Прогресс, который ещё не сохранён, будет потерян.",
                  "The server did not react to the request to save and stop. This happens when the server mods are switched off or missing. End it by force? Progress that is not saved yet will be lost."),
                R("Завершить принудительно","End by force"),danger:true))throw;
            await _server.KillAsync(game);
        }
    }

    async Task StopOwned()
    {
        if(_busy||IsGameRunning())throw new InvalidOperationException(Loc.T("exitGameRunning"));
        await StopServerOrAsk();
        _ready=false;SetServerState(ServerState.Offline);UpdatePlayButton();
    }
}
