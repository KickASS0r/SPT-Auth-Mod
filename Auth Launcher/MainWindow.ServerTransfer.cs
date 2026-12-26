using System.Net.Http;
using Avalonia.Input;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// On the own server ("Local"): send a profile to one of the saved servers, or fetch the profile from there, without
/// switching servers. One state replaces the other, nothing is merged; the rules of the server stay the same
/// (own profile only, approval by the owner).
/// </summary>
public partial class MainWindow
{
    /// <summary>A server the player is signed in at for one transfer.</summary>
    sealed record TransferTarget(string Name,SptApi Api,AuthReply State,MiniProfile Profile):IDisposable
    {
        public void Dispose()=>Api.Dispose();
    }

    TaskCompletionSource<TransferTarget?>? _transferReply;
    bool _transferBusy,_transferSend;
    MiniProfile? _transferProfile;

    void SetupServerTransfer()
    {
        TransferCancel.Click+=(_,_)=>FinishTransfer(null);
        TransferAccept.Click+=async (_,_)=>await SubmitTransfer();
        TransferOther.Click+=(_,_)=>{
            // only forgets the session in this launcher; the next sign-in may be another account
            if(_transferBusy||TransferServers.SelectedItem is not ServerChoice server)return;
            _authTokens.Remove(server.Address);
            UpdateTransferLogin(fill:false);
            TransferUser.Focus();
        };
        TransferServers.SelectionChanged+=(_,_)=>UpdateTransferLogin();
        KeyDown+=async (_,e)=>{
            if(!TransferPanel.IsVisible||e.Handled||_transferBusy||_isDismissing)return;
            if(e.Key==Key.Escape){e.Handled=true;FinishTransfer(null);}
            else if(e.Key==Key.Enter){e.Handled=true;await SubmitTransfer();}
        };
        Closed+=(_,_)=>_transferReply?.TrySetResult(null);
    }

    Task<TransferTarget?> PickTransferServer(MiniProfile p,bool send,string title)
    {
        _transferReply=new(TaskCreationOptions.RunContinuationsAsynchronously);
        _transferSend=send;_transferProfile=p;
        var servers=_settings.Servers.Select(s=>new ServerChoice{Title=s.Name,Address=s.Address}).ToList();
        TransferTitle.Text=title;
        TransferInfo.Text=send
            ?R("На какой сервер перенести профиль?","Which server should get the profile?")+"  "+p.DisplayName+"  ·  "+p.Subtitle
            :R("С какого сервера забрать твой профиль?","Which server do you want to fetch your profile from?");
        TransferUser.Watermark=R("Логин на этом сервере","Login on that server");
        TransferPassword.Watermark=R("Пароль на этом сервере","Password on that server");
        TransferAccept.Content=R("Дальше","Continue");
        TransferServers.ItemsSource=servers;
        TransferServers.SelectedItem=servers[0];
        UpdateTransferLogin();
        ShowModal(TransferPanel);
        TransferServers.Focus();
        return _transferReply.Task;
    }

    void UpdateTransferLogin(bool fill=true)
    {
        if(TransferServers.SelectedItem is not ServerChoice server)return;
        TransferError.IsVisible=false;
        TransferPassword.Text="";
        TransferUser.Text=_settings.LastProfiles.GetValueOrDefault(server.Address)??_transferProfile?.Username??"";
        bool known=_authTokens.ContainsKey(server.Address);
        TransferUser.IsVisible=TransferPassword.IsVisible=!known;
        TransferOther.IsVisible=known;
        TransferOther.Content=R("Вход выполнен:","Signed in as")+" "+TransferUser.Text+"  ·  "+R("другой аккаунт","other account");
        if(!known && fill)_=FillTransferPasswordAsync(server);
    }

    async Task FillTransferPasswordAsync(ServerChoice server)
    {
        if(_passwords.UserFor(server.Address) is not {} user||!user.Equals(TransferUser.Text,StringComparison.OrdinalIgnoreCase))return;
        if(await _passwords.LoadAsync(server.Address) is {} saved && TransferServers.SelectedItem==server && TransferPassword.IsVisible
            && string.IsNullOrEmpty(TransferPassword.Text) && user.Equals(TransferUser.Text,StringComparison.OrdinalIgnoreCase))TransferPassword.Text=saved;
    }

    async Task SubmitTransfer()
    {
        if(_transferBusy||_transferReply==null||_isDismissing||TransferServers.SelectedItem is not ServerChoice server)return;
        void Error(string text){TransferError.Text=text;TransferError.IsVisible=true;}
        string user=(TransferUser.Text??"").Trim(),password=TransferPassword.Text??"";
        if(TransferUser.IsVisible && user==""){Error(R("Введи логин","Enter your login"));return;}
        if(TransferPassword.IsVisible && password==""){Error(R("Введи пароль","Enter your password"));return;}
        _transferBusy=true;TransferPanel.IsEnabled=false;TransferError.IsVisible=false;
        var accept=TransferAccept.Content;
        TransferAccept.Content=R("Подключение…","Connecting…");
        SptApi? api=null;
        TransferTarget? target=null;
        try
        {
            api=new SptApi(server.Address,_settings);
            var (found,problem)=await OpenTransferTarget(api,server,user,password);
            if(found==null){Error(problem!);return;}
            target=found;
        }
        catch(Exception ex){Error(ex.Message);} // called from a click: anything not caught here would end the launcher
        finally
        {
            if(target==null)api?.Dispose();
            _transferBusy=false;TransferPanel.IsEnabled=true;TransferAccept.Content=accept;
        }
        if(target!=null)FinishTransfer(target);
    }

    async Task<(TransferTarget? Target,string? Problem)> OpenTransferTarget(SptApi api,ServerChoice server,string user,string password)
    {
        if(!await api.PingAsync())
            return (null,api.PendingFingerprint!=null
                ?R("Этот сервер ещё не проверен. Один раз выбери его справа внизу в пункте «Сервер» и подтверди сертификат.",
                   "This server is not verified yet. Choose it once at the bottom right under \"Server\" and confirm the certificate.")
                :R("Сервер недоступен.","The server cannot be reached.")+(api.LastPingError is {} reason?"\n"+reason:""));
        if(!await api.DetectAuthenticatorAsync())
            return (null,R("На этом сервере нет защиты паролем SPT AUTH. Для скачивания и загрузки профиля нужен SPT AUTH 1.10.0 или новее с включённой защитой.",
                "This server does not use the password protection of SPT AUTH. Downloading and uploading a profile needs SPT AUTH 1.10.0 or newer with the protection switched on."));
        if(_authTokens.TryGetValue(api.Address,out var token))
        {
            api.SetSession(token);
            var session=await api.AuthSessionAsync();
            if(!session.Ok)
            {
                _authTokens.Remove(api.Address);
                UpdateTransferLogin();
                return (null,AuthMessage(session));
            }
        }
        else
        {
            var login=await api.AuthLoginAsync(user,password);
            if(!login.Ok)return (null,AuthMessage(login));
            if(api.SessionToken is {} fresh)_authTokens[api.Address]=fresh;
            _settings.LastProfiles[api.Address]=login.Username??user;
            _settings.Save();
            UpdateTransferLogin();
        }
        var state=await api.UploadStateAsync();
        if(!state.Ok)return (null,TransferMessage(state));
        if(!state.TransferEnabled)return (null,TransferMessage(new AuthReply{Error="transfer_disabled"}));
        if(_transferSend && !state.UploadEnabled)return (null,TransferMessage(new AuthReply{Error="upload_disabled"}));
        if(!SameLine(_serverVersion,await api.GetVersionAsync()))return (null,R("На этом сервере другая версия SPT, профиль туда не подходит.","This server runs another SPT version, so the profile does not fit."));
        // the server lists only the signed-in player's profile
        if((await api.GetProfilesAsync()).FirstOrDefault() is not {} profile)return (null,TransferMessage(new AuthReply{Error="no_character"}));
        if(_transferSend && !string.Equals(profile.ProfileId,_transferProfile!.ProfileId,StringComparison.OrdinalIgnoreCase))
            return (null,R("На этом сервере у тебя другой профиль:","You have a different profile on this server:")+" "+profile.DisplayName+"  ·  "+profile.Subtitle+"\n"+
                R("Перенести можно только тот же самый профиль. Забери профиль с сервера или попроси владельца один раз импортировать твой.",
                  "Only the very same profile can be sent. Fetch the profile from the server, or ask the owner to import yours once."));
        return (new(server.Title,api,state,profile),null);
    }

    /// <summary>5.0 profiles do not fit into 4.1 and the other way round.</summary>
    static bool SameLine(string? one,string? two)
    {
        static string? Line(string? version)=>version?.Split('-','+',' ')[0].Split('.') is {Length:>=2} parts?parts[0]+"."+parts[1]:null;
        return Line(one) is not {} a || Line(two) is not {} b || a==b;
    }

    void FinishTransfer(TransferTarget? target)
    {
        if(_transferBusy||_isDismissing||_transferReply==null)return;
        Dismiss(()=>{
            TransferPassword.Text="";
            var pending=_transferReply;_transferReply=null;
            ShowMain();
            if(pending==null||!pending.TrySetResult(target))target?.Dispose();
        });
    }

    /// <summary>Another dialog took over: the request ends as cancelled.</summary>
    void ResetTransfer()
    {
        bool open=TransferPanel.IsVisible;
        TransferPanel.IsVisible=false;
        if(!open||_transferReply is not {} pending)return; // not open yet: it is just about to be shown
        _transferReply=null;TransferPassword.Text="";
        pending.TrySetResult(null);
    }

    /// <summary>
    /// A server that another program started: the SPT AUTH Host stops it for us and starts it again afterwards. Without
    /// such a host the player closes it while this dialog waits; the launcher then starts the server itself, unless
    /// another server is selected (restarts: false).
    /// </summary>
    async Task<(HostLink? Host,string? Problem)> StopForeignServer(string title,bool restarts=true)
    {
        SetStatus(R("Локальный сервер останавливается…","Stopping the local server…"));
        if(await HostLink.ConnectAsync(_settings.ResolveServerExe()) is {} host)
        {
            var answer=await host.AskAsync("stop",TimeSpan.FromSeconds(120));
            if(answer=="stopped")return (host,null);
            host.Dispose();
            if(answer!="foreign")return (null,answer=="raid"
                ?R("На локальном сервере сейчас идёт рейд. Попробуй снова после него.","Somebody is in a raid on your local server. Try again afterwards.")
                :R("SPT AUTH Host сейчас не может остановить сервер. Посмотри в его окно.","SPT AUTH Host cannot stop the server right now. Have a look at its window."));
        }
        while(_modManager.LocalServerRunning())
            if(!await ShowAcknowledgement(title,restarts?R("Локальный сервер запущен другой программой, и SPT AUTH не может его остановить. Останови его там, оставь это окно открытым и нажми «Дальше». Потом лаунчер запустит сервер сам.",
                "Your local server was started by another program that SPT AUTH cannot stop. Stop it there, keep this window open and press \"Continue\". The launcher starts the server afterwards.")
                :R("Локальный сервер запущен другой программой, и SPT AUTH не может его остановить. Останови его там, оставь это окно открытым и нажми «Дальше».",
                "Your local server was started by another program that SPT AUTH cannot stop. Stop it there, keep this window open and press \"Continue\"."),
                ask:true,acceptText:R("Дальше","Continue")))break;
        return (null,null);
    }

    static bool Ahead(MiniProfile one,MiniProfile two)=>one.CurrentLevel!=two.CurrentLevel?one.CurrentLevel>two.CurrentLevel:one.CurrentExp>two.CurrentExp;

    async Task TransferWithServer(MiniProfile p,bool send)
    {
        if(Locked||!LocalReady||_api==null||p.Invalid||!_profiles.Contains(p))return;
        if(IsGameRunning()){SetStatus(Loc.T("exitGameRunning"));return;}
        string title=send?R("Перенести на сервер","Send to server"):R("Забрать с сервера","Fetch from server");
        string? message=null;
        _editing=true;UpdatePlayButton();
        try
        {
            if(_settings.Servers.Count==0)
            {
                await ShowAcknowledgement(title,R("В лаунчере ещё нет других серверов. Добавь сервер справа внизу в пункте «Сервер».",
                    "The launcher has no other servers yet. Add one at the bottom right under \"Server\"."));
                return;
            }
            using var target=await PickTransferServer(p,send,title);
            if(target==null)return;
            var remote=target.Profile;
            string own=ProfilePath(remote.ProfileId);
            if(!send && NameClash(remote.ProfileId,remote.Username) is {} clash){await ShowAcknowledgement(title,NameClashText(clash));return;}
            var local=_profiles.FirstOrDefault(x=>x.ProfileId==remote.ProfileId);
            string Row(string where,string state)=>where+":  "+state;
            // not listed while another account is signed in at the own server
            var stored=local==null && File.Exists(own)?ReadProfileFile(own):null;
            string here=Row(R("Твой ПК","Your PC"),local?.Subtitle??(stored!=null?Describe(stored):File.Exists(own)?own:R("ещё нет","not there yet")));
            string there=Row(target.Name,remote.Subtitle);
            var (from,to)=send?(here,there):(there,here);
            var body=remote.DisplayName+"\n\n"+from+"\n        ↓\n"+to+"\n\n";
            if(local!=null?send?Ahead(remote,local):Ahead(local,remote):stored?.Level>remote.CurrentLevel)
                body+=R("Внимание: заменяемый прогресс больше!","Careful: the state that gets replaced is further ahead!")+"\n\n";
            body+=send
                ?R("Он заменит твой профиль на этом сервере. Прогресс не объединяется. Сервер сохранит текущую версию.","It replaces your profile on this server. Progress is not merged. The server keeps a copy of the current state.")
                    +"\n\n"+(target.State.Approval
                        ?R("Владелец сервера должен одобрить загрузку.","The server owner has to approve the upload.")
                        :R("Профиль заменяется сам, как только игра на этом сервере будет закрыта.","The profile is replaced by itself once your game on this server is closed."))
                    +"\n\n"+ModsNote
                    +(target.State.UploadState!=null?"\n\n"+R("Последняя загрузка","Last upload")+": "+UploadStateText(target.State):"")
                :R("Профиль на твоём ПК будет заменён. Прогресс не объединяется. Текущая версия сохранится в резервной копии.","The profile on your PC gets replaced. Progress is not merged. The current state is backed up first.");
            // sending needs no stop where the own server hands out its current state itself
            bool direct=send && SignedIn && (await _api.UploadStateAsync()) is {Ok:true,TransferEnabled:true};
            if(!direct)
            {
                body+="\n\n"+R("Локальный сервер для этого ненадолго перезапустится.","Your local server restarts briefly for this.");
                if(!_server.StartedByUs)body+=" "+R("Кто сейчас на нём играет, будет отключён.","Anyone playing on it gets disconnected.");
            }
            if(await Choose(title,body,send?R("Перенести","Send"):R("Забрать","Fetch"),null)!=true)return;

            if(IsGameRunning())throw new InvalidOperationException(Loc.T("exitGameRunning"));
            bool restart=false;
            HostLink? host=null;
            try
            {
                SetStatus(send?R("Профиль загружается…","Uploading profile…"):R("Профиль скачивается…","Downloading profile…"));
                byte[]? data=null;
                if(!send)
                {
                    // download first: a failure then leaves the local server alone
                    (data,var refusal)=await target.Api.DownloadProfileAsync();
                    if(data==null){message=TransferMessage(refusal!);return;}
                }
                if(direct)
                {
                    (data,var refusal)=await _api.DownloadProfileAsync();
                    if(data==null){message=TransferMessage(refusal!);return;}
                }
                else
                {
                    // the stopped server has saved, so the file holds the newest state
                    if(_server.StartedByUs){await StopOwned();restart=true;}
                    else if(_modManager.LocalServerRunning())
                    {
                        (host,var problem)=await StopForeignServer(title);
                        if(problem!=null){message=problem;return;}
                        restart=!_modManager.LocalServerRunning();
                        if(!restart)return; // cancelled
                        OfflineState();
                    }
                    else restart=true;
                    if(_modManager.LocalServerRunning()){message=LocalServerText;return;}
                }
                if(send)
                {
                    var bytes=data??await File.ReadAllBytesAsync(own);
                    var reply=bytes.Length>target.State.MaxBytes?new AuthReply{Error="file_too_large"}:await target.Api.UploadProfileAsync(bytes);
                    if(reply.Ok)await NameMods(target.Api,bytes);
                    message=reply.Ok?target.Name+":  "+UploadStateText(reply)+"\n\n"+R("Пока не играй дальше дома: новый прогресс надо переносить ещё раз.","Whatever you play at home from now on has to be sent again."):TransferMessage(reply);
                }
                else
                {
                    await InstallProfile(data!,remote.ProfileId);
                    _current=null;_activeId=remote.ProfileId;
                    _settings.LastProfiles[_settings.CurrentAddress]=remote.Username;
                    _settings.Save();
                    message=R("Профиль теперь на твоём ПК:","The profile is now on your PC:")+"\n"+(ReadProfileFile(own) is {} file2?Describe(file2):remote.DisplayName)
                        +"\n\n"+R("Пока играешь дома, не играй на этом сервере: прогресс не объединяется.","Do not play on this server meanwhile: progress is not merged.")
                        +(_authServer && local==null?"\n\n"+R("Твой локальный сервер защищён паролем. Войди там логином этого профиля; если он новый, нужен код настройки.",
                            "Your local server is password protected. Sign in with this profile's login; a new one needs a setup code first."):"");
                }
            }
            finally
            {
                SetStatus(null);
                if(host!=null)
                {
                    // the server belongs to the host again; InitAsync then waits until it answers
                    if(restart)await host.AskAsync("start",TimeSpan.FromSeconds(20));
                    host.Dispose();
                }
                if(restart)await InitAsync();
            }
        }
        catch(Exception ex){message=ex.Message;}
        finally
        {
            // also after a failed restart: the player has to know whether the profile was transferred
            if(message!=null)await ShowAcknowledgement(title,message);
            _editing=false;UpdatePlayButton();DrawProfiles();PromptPending();
        }
    }
}
