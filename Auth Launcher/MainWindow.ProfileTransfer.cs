using System.Text.Json;
using Avalonia.Platform.Storage;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Take the own profile along from a server with the Authenticator mod and bring it back: download, play on the own
/// server, upload. The server owner decides about an upload (unless the approval is switched off there).
/// </summary>
public partial class MainWindow
{
    static readonly FilePickerFileType ProfileFiles=new("SPT profile"){Patterns=["*.json"]};

    /// <summary>The server owner has switched the function off: the launcher does not offer it then.</summary>
    bool _transfersOff;

    /// <summary>State of an upload that still waits ("pending" or "approved"), else null.</summary>
    string? _waitingUpload;

    async Task CheckTransfersAsync()
    {
        _waitingUpload=null;
        if(_api==null||!SignedIn||Local)return;
        try
        {
            var state=await _api.UploadStateAsync();
            _transfersOff=state is {Ok:true,TransferEnabled:false};
            RememberUpload(state);
        }
        catch(Exception){_transfersOff=false;} // an extra must not stop connecting
    }

    void RememberUpload(AuthReply state)=>_waitingUpload=state is {Ok:true,TransferEnabled:true,UploadState:"pending" or "approved"}?state.UploadState:null;

    /// <summary>Shown while an upload waits: the level on screen is still the one on the server.</summary>
    string? UploadHint()=>_waitingUpload switch
    {
        "pending"=>R("Загруженный профиль ждёт одобрения владельца сервера. До этого виден старый уровень.","Your uploaded profile waits for the server owner's approval. Until then the old level is shown."),
        "approved"=>R("Загруженный профиль одобрен и заменится, когда игра на этом сервере будет закрыта.","Your uploaded profile is approved and is put in place once your game on this server is closed."),
        _=>null,
    };

    /// <summary>Runs with the connection check: follows a waiting upload and reloads the profile when it is decided.</summary>
    async Task FollowUploadAsync(SptApi api)
    {
        if(_waitingUpload is not {} before||!SignedIn||Local)return;
        AuthReply state;
        try{state=await api.UploadStateAsync();}
        catch(Exception){return;} // the next check tries again
        if(!state.Ok||api!=_api||Locked||ModalBackdrop.IsVisible||AcknowledgeOverlay.IsVisible)return;
        RememberUpload(state);
        if(_waitingUpload==before)return;
        await RefreshSafeAsync();
        if(_waitingUpload==null && state.TransferEnabled)SetStatus(R("Загруженный профиль","Uploaded profile")+": "+UploadStateText(state));
    }

    bool OffersTransfer(MiniProfile? p)=>p is {Invalid:false} && !_transfersOff;

    /// <summary>Labels and actions: with a saved server from the own PC, or with the server the launcher is connected to.</summary>
    string FetchLabel=>Local?R("Забрать с сервера…","Fetch from server…"):R("Скачать профиль…","Download profile…");
    string SendLabel=>Local?R("Перенести на сервер…","Send to server…"):R("Загрузить профиль…","Upload profile…");
    void Fetch(MiniProfile p)=>_=Local?TransferWithServer(p,false):DownloadProfile(p);
    void Send(MiniProfile p)=>_=Local?TransferWithServer(p,true):UploadProfile(p);

    void UpdateTransferMenu()
    {
        AccountDownload.IsVisible=AccountUpload.IsVisible=OffersTransfer(_current);
        Tool(AccountDownload,"icon_filecheck",FetchLabel,"↓");
        Tool(AccountUpload,"icon_filecheck",SendLabel,"↑");
    }

    void SetupTransfer()
    {
        AccountDownload.Click+=(_,_)=>{CloseAccount();if(_current is {} p)Fetch(p);};
        AccountUpload.Click+=(_,_)=>{CloseAccount();if(_current is {} p)Send(p);};
        SetupServerTransfer();
    }

    /// <summary>The entries are always there; where they cannot work, a click says why.</summary>
    async Task<bool> TransferPossible(MiniProfile p,string title)
    {
        if(!_authServer)
        {
            await ShowAcknowledgement(title,R("На этом сервере нет защиты паролем SPT AUTH. Для скачивания и загрузки профиля нужен SPT AUTH 1.10.0 или новее с включённой защитой.",
                "This server does not use the password protection of SPT AUTH. Downloading and uploading a profile needs SPT AUTH 1.10.0 or newer with the protection switched on."));
            return false;
        }
        return true;
    }

    string LocalProfiles=>Path.Combine(_settings.Runtime,"user","profiles");

    /// <summary>A running local server keeps its profiles in memory and would overwrite or not yet have written the file.</summary>
    bool BlockedByLocalServer(string path)=>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(LocalProfiles),StringComparison.OrdinalIgnoreCase)
        && _modManager.LocalServerRunning();

    /// <summary>What a person recognises in a profile file; the file name is only the profile's number.</summary>
    sealed record ProfileFile(string Path,string Id,string Login,string Name,int Level,DateTime Changed);

    static ProfileFile? ReadProfileFile(string path)
    {
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var json=JsonDocument.Parse(stream);
            var info=json.RootElement.GetProperty("info");
            string id=info.GetProperty("id").GetString()??"",login=info.GetProperty("username").GetString()??"",name=login;
            int level=0;
            if(json.RootElement.TryGetProperty("characters",out var characters) && characters.TryGetProperty("pmc",out var pmc)
                && pmc.ValueKind==JsonValueKind.Object && pmc.TryGetProperty("Info",out var pmcInfo) && pmcInfo.ValueKind==JsonValueKind.Object)
            {
                if(pmcInfo.TryGetProperty("Nickname",out var nick) && nick.GetString() is {Length:>0} shown)name=shown;
                if(pmcInfo.TryGetProperty("Level",out var value))value.TryGetInt32(out level);
            }
            return new(path,id,login,name,level,File.GetLastWriteTime(path));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException){return null;}
    }

    string Describe(ProfileFile file)=>file.Name+"  ·  "+R("Уровень","Level")+" "+file.Level+"  ·  "+R("изменён","changed")+" "+file.Changed.ToString("g");

    /// <summary>The file of this profile in the local SPT folder. SPT names it after the profile's number.</summary>
    string OwnFile(MiniProfile p)=>ProfilePath(p.ProfileId);

    /// <summary>The number comes from the server, so it must not be able to point anywhere else.</summary>
    string ProfilePath(string id)=>System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[0-9a-fA-F]{24}\z")
        ?Path.Combine(LocalProfiles,id+".json"):throw new InvalidDataException(R("Повреждён список профилей","Invalid profile list"));

    /// <summary>Another local profile with the same login: SPT picks profiles by login and would mix them up.</summary>
    ProfileFile? NameClash(string id,string login)=>!Directory.Exists(LocalProfiles)?null:
        Directory.EnumerateFiles(LocalProfiles,"*.json").Select(ReadProfileFile)
            .FirstOrDefault(x=>x!=null && !string.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase) && string.Equals(x.Login,login,StringComparison.OrdinalIgnoreCase));

    string NameClashText(ProfileFile clash)=>R("В твоём локальном SPT уже есть другой профиль с тем же логином:","Your local SPT already has a different profile with the same login:")+"\n"+Describe(clash)+"\n\n"+
        R("SPT не смог бы их различить, поэтому ничего не изменено. Сначала сделай копию локального профиля и удали его, если хочешь играть дома профилем с сервера.",
          "SPT could not tell them apart, so nothing was changed. Back up and delete the local profile first if you want to play the server's profile at home.");

    /// <summary>Puts a downloaded profile into the local SPT; an existing state is backed up first. The local server must be off.</summary>
    async Task InstallProfile(byte[] data,string id)
    {
        string own=ProfilePath(id),temporary=own+".download";
        try
        {
            await File.WriteAllBytesAsync(temporary,data);
            if(ReadProfileFile(temporary) is not {} file || !string.Equals(file.Id,id,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(TransferMessage(new AuthReply{Error="not_a_profile"}));
            // the login in the file counts, not the one the server listed
            if(NameClash(file.Id,file.Login) is {} clash)throw new InvalidOperationException(NameClashText(clash));
            if(File.Exists(own))
            {
                var vault=Vault;
                var login=ReadProfileFile(own)?.Login??file.Login;
                await Task.Run(()=>vault.Save(id,login,"manual"));
            }
            if(_modManager.LocalServerRunning())throw new InvalidOperationException(LocalServerText);
            File.Move(temporary,own,true);
        }
        finally{File.Delete(temporary);}
    }

    /// <summary>true = accept, false = the other button, null = cancel.</summary>
    async Task<bool?> Choose(string title,string body,string accept,string? other)
    {
        bool alternate=false;
        bool accepted=await ShowAcknowledgement(title,body,ask:true,acceptText:accept,alternateText:other,alternate:other==null?null:()=>alternate=true);
        return accepted?true:alternate?false:null;
    }

    async Task DownloadProfile(MiniProfile p)
    {
        if(Locked||_api==null||!_ready||p.Invalid)return;
        string title=R("Скачать профиль","Download profile");
        HostLink? host=null;
        _editing=true;UpdatePlayButton();
        try
        {
            if(!await TransferPossible(p,title))return;
            var state=await _api.UploadStateAsync();
            if(!state.Ok||!state.TransferEnabled){await ShowAcknowledgement(title,TransferMessage(state.Ok?new AuthReply{Error="transfer_disabled"}:state));return;}

            string own=OwnFile(p),path;
            bool running=_modManager.LocalServerRunning(),stop=running && CanStopLocal,install=Directory.Exists(LocalProfiles) && (!running||stop);
            var clash=install?NameClash(p.ProfileId,p.Username):null;
            if(clash!=null)install=false;
            string body=p.DisplayName+"   ·   "+_settings.CurrentAddress+"\n\n";
            string elsewhere=R("Сохранить в другом месте…","Save elsewhere…");
            if(install)
            {
                body+=R("Профиль будет положен в твой локальный SPT, и ты сможешь играть дома. Нужны та же версия SPT и те же серверные моды.",
                    "The profile is put into your local SPT, so you can play on at home. You need the same SPT version and the same server mods.");
                if(File.Exists(own))body+="\n\n"+R("Там уже есть этот профиль, он будет сохранён в резервной копии и заменён:","It is already there; that state is backed up and replaced:")
                    +"\n"+(ReadProfileFile(own) is {} old?Describe(old):own);
                if(stop)body+="\n\n"+StopNote;
            }
            else if(clash!=null)body+=NameClashText(clash);
            else body+=running?R("Локальный сервер запущен, поэтому профиль нельзя положить прямо в твой SPT. Останови сервер или сохрани файл в другом месте.",
                "Your local server is running, so the profile cannot be put into your SPT directly. Stop the server first, or save the file elsewhere."):own;
            var choice=await Choose(title,body,install?R("В мой SPT","Put into my SPT"):elsewhere,install?elsewhere:null);
            if(choice==null)return;
            if(install && choice==true)path=own;
            else
            {
                var target=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title=title,SuggestedFileName=p.ProfileId+".json",DefaultExtension="json",FileTypeChoices=[ProfileFiles],
                });
                if(target?.TryGetLocalPath() is not {} chosen)return;
                path=chosen;
            }
            bool stopFirst=stop && install && choice==true; // only what the dialog announced
            if(!stopFirst && BlockedByLocalServer(path)){await ShowAcknowledgement(title,LocalServerText);return;}
            SetStatus(R("Профиль скачивается…","Downloading profile…"));
            var (data,reply)=await _api.DownloadProfileAsync();
            if(data==null){SetStatus(null);await ShowAcknowledgement(title,TransferMessage(reply!));return;}
            bool isOwn=string.Equals(Path.GetFullPath(path),Path.GetFullPath(own),StringComparison.OrdinalIgnoreCase);
            if(stopFirst)
            {
                // downloaded first: a failure then leaves the local server alone
                (host,bool stopped,var problem)=await StopLocalBehindRemote(title);
                if(!stopped){SetStatus(null);if(problem!=null)await ShowAcknowledgement(title,problem);return;}
            }
            // it may have been started while the dialogs were open
            if(BlockedByLocalServer(path)){SetStatus(null);await ShowAcknowledgement(title,LocalServerText);return;}
            if(isOwn)await InstallProfile(data,p.ProfileId);
            else
            {
                var temporary=path+".download";
                await File.WriteAllBytesAsync(temporary,data);
                File.Move(temporary,path,true);
            }
            await RestartHosted(host);host=null; // before the message, which may stay open for long
            SetStatus(null);
            await ShowAcknowledgement(R("Профиль скачан","Profile downloaded"),(ReadProfileFile(path) is {} file?Describe(file):p.DisplayName)+"\n\n"+
                (isOwn?R("Профиль теперь в твоём локальном SPT. Чтобы играть дома, выбери справа внизу сервер «Локальный».","The profile is now in your local SPT. To play at home, choose the server \"Local\" at the bottom right.")
                    :path+"\n\n"+R("Чтобы играть с ним, положи файл в SPT_Runtime\\user\\profiles и не меняй имя: по нему SPT находит профиль.","To play with it, put the file into SPT_Runtime\\user\\profiles and keep its name: SPT finds the profile by it."))
                +"\n\n"+R("Пока играешь дома, не играй на этом сервере: прогресс не объединяется.","Do not play on this server meanwhile: progress is not merged."));
        }
        catch(Exception ex){SetStatus(ex.Message);}
        finally{await RestartHosted(host);_editing=false;UpdatePlayButton();}
    }

    async Task UploadProfile(MiniProfile p)
    {
        if(Locked||_api==null||!_ready||p.Invalid)return;
        if(IsGameRunning()){SetStatus(Loc.T("exitGameRunning"));return;}
        bool sent=false;
        string title=R("Загрузить профиль на сервер","Upload profile");
        HostLink? host=null;
        _editing=true;UpdatePlayButton();
        try
        {
            if(!await TransferPossible(p,title))return;
            var state=await _api.UploadStateAsync();
            if(!state.Ok){await ShowAcknowledgement(title,TransferMessage(state));return;}
            if(!state.UploadEnabled){await ShowAcknowledgement(title,TransferMessage(new AuthReply{Error=state.TransferEnabled?"upload_disabled":"transfer_disabled"}));return;}

            var own=File.Exists(OwnFile(p))?ReadProfileFile(OwnFile(p)):null;
            bool stop=own!=null && CanStopLocal && _modManager.LocalServerRunning();
            string pick=R("Другой файл…","Other file…");
            var body=p.DisplayName+"   ·   "+_settings.CurrentAddress+"\n\n"
                +(own!=null?R("Твой профиль из локального SPT:","Your profile from the local SPT:")+"\n"+Describe(own)
                    :R("В твоём локальном SPT нет файла этого профиля. Сначала скачай профиль с этого сервера или выбери файл сам.",
                       "Your local SPT has no file of this profile. Download the profile from this server first, or choose a file yourself."))
                +"\n\n"+R("Он заменит твой профиль на этом сервере. Прогресс не объединяется: всё, что ты сделал здесь после скачивания, пропадёт. Сервер сохранит текущую версию.",
                    "It replaces your profile on this server. Progress is not merged: whatever you did here since the download is lost. The server keeps a copy of the current state.")
                +"\n\n"+(state.Approval
                    ?R("Владелец сервера должен одобрить загрузку.","The server owner has to approve the upload.")
                    :R("Профиль заменяется сам, как только игра на этом сервере будет закрыта.","The profile is replaced by itself once your game on this server is closed."))
                +"\n\n"+ModsNote
                +(state.UploadState!=null?"\n\n"+R("Последняя загрузка","Last upload")+": "+UploadStateText(state):"")
                +(stop?"\n\n"+StopNote:"");
            var choice=await Choose(title,body,own!=null?R("Загрузить этот","Upload this one"):R("Выбрать файл…","Choose file…"),own!=null?pick:null);
            if(choice==null)return;
            string path;
            if(own!=null && choice==true)path=own.Path;
            else
            {
                var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title=title,AllowMultiple=false,FileTypeFilter=[ProfileFiles]});
                if(files.FirstOrDefault()?.TryGetLocalPath() is not {} chosen)return;
                path=chosen;
            }
            if(stop && choice==true)
            {
                // the stopped server has saved, so the file holds the newest state
                (host,bool stopped,var problem)=await StopLocalBehindRemote(title);
                SetStatus(null);
                if(!stopped){if(problem!=null)await ShowAcknowledgement(title,problem);return;}
            }
            if(BlockedByLocalServer(path)){await ShowAcknowledgement(title,LocalServerText);return;}
            if(new FileInfo(path).Length>state.MaxBytes){await ShowAcknowledgement(title,TransferMessage(new AuthReply{Error="file_too_large"}));return;}
            if(ReadProfileFile(path) is not {} file){await ShowAcknowledgement(title,TransferMessage(new AuthReply{Error="not_a_profile"}));return;}
            if(!string.Equals(file.Id,p.ProfileId,StringComparison.OrdinalIgnoreCase))
            {
                await ShowAcknowledgement(title,R("В этом файле другой профиль:","This file holds a different profile:")+"\n"+Describe(file)+"\n\n"+
                    R("Загрузить можно только профиль, скачанный с этого сервера. Профиль, созданный дома отдельно, имеет другой номер, даже если имя совпадает.",
                      "Only the profile that came from this server can be uploaded. A profile created separately at home has another number, even with the same name."));
                return;
            }
            SetStatus(R("Профиль загружается…","Uploading profile…"));
            var bytes=await File.ReadAllBytesAsync(path);
            var reply=await _api.UploadProfileAsync(bytes);
            sent=reply.Ok;
            if(sent)await NameMods(_api,bytes);
            await RestartHosted(host);host=null; // before the message, which may stay open for long
            SetStatus(null);
            await ShowAcknowledgement(title,reply.Ok?Describe(file)+"\n\n"+UploadStateText(reply):TransferMessage(reply));
        }
        catch(Exception ex){SetStatus(ex.Message);}
        finally{await RestartHosted(host);_editing=false;UpdatePlayButton();}
        if(sent)await RefreshSafeAsync(); // without approval the new level is there at once
    }

    string ModsNote=>R("Лаунчер также передаст названия и версии твоих серверных модов, чтобы владелец сервера видел, каких там не хватает.",
        "The launcher also sends the names and versions of your server mods, so that the server owner sees which are missing there.");

    async Task NameMods(SptApi api,byte[] profile)
    {
        string runtime=_settings.Runtime;
        // only a hint for the server owner: the upload itself has worked
        try{await api.SendUploadModsAsync(await Task.Run(()=>ProfileMods.Collect(runtime,profile)));}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}
    }

    /// <summary>Not where the selected "other" server is the local one itself, entered by its network address.</summary>
    bool CanStopLocal=>!Net.IsThisPc(_settings.CurrentAddress);

    string StopNote=>(_server.StartedByUs
            ?R("Твой локальный сервер ещё работает и будет для этого остановлен. Он запустится снова, когда ты выберешь сервер «Локальный».",
                "Your local server is still running and is stopped for this. It starts again when you choose the server \"Local\".")
            :R("Локальный сервер для этого ненадолго перезапустится.","Your local server restarts briefly for this."))
        +" "+R("Кто сейчас на нём играет, будет отключён.","Anyone playing on it gets disconnected.");

    /// <summary>
    /// Stops the local server while another server is selected, so the state of the connection stays as it is. Our own
    /// server then stays off until "Local" is chosen; an SPT AUTH Host gets its server back through RestartHosted.
    /// Not stopped and no problem means cancelled.
    /// </summary>
    async Task<(HostLink? Host,bool Stopped,string? Problem)> StopLocalBehindRemote(string title)
    {
        if(IsGameRunning())return (null,false,Loc.T("exitGameRunning"));
        if(_server.StartedByUs)
        {
            SetStatus(R("Локальный сервер останавливается…","Stopping the local server…"));
            try{await StopServerOrAsk();}
            catch(Exception ex){return (null,false,ex.Message);}
        }
        else if(_modManager.LocalServerRunning())
        {
            var (host,problem)=await StopForeignServer(title,restarts:false);
            return (host,problem==null && (host!=null||!_modManager.LocalServerRunning()),problem);
        }
        return (null,true,null);
    }

    static async Task RestartHosted(HostLink? host)
    {
        if(host==null)return;
        await host.AskAsync("start",TimeSpan.FromSeconds(20));
        host.Dispose();
    }

    string LocalServerText=>R("Сначала останови локальный сервер: он хранит профили в памяти.","Stop your local server first: it keeps the profiles in memory.");

    string UploadStateText(AuthReply reply)
    {
        var text=reply.UploadState switch
        {
            "pending"=>R("ждёт одобрения владельца сервера","waiting for the server owner's approval"),
            "approved"=>R("принята, профиль заменится, когда игра на том сервере будет закрыта","accepted, the profile is replaced once your game on that server is closed"),
            "applied"=>R("профиль на сервере заменён","the profile on the server was replaced"),
            "rejected"=>R("отклонена владельцем сервера","refused by the server owner"),
            _=>R("не удалась, профиль на сервере не изменён","failed, the profile on the server is unchanged"),
        };
        return text+(reply.UploadTimeUtc is {} time?"  ("+time.ToLocalTime().ToString("g")+")":"");
    }

    string TransferMessage(AuthReply reply)=>reply.Error switch
    {
        "transfer_disabled"=>R("Владелец сервера отключил скачивание и загрузку профилей.","The server owner has switched off downloading and uploading profiles."),
        "upload_disabled"=>R("Владелец сервера отключил загрузку профилей.","The server owner has switched off profile uploads."),
        "file_too_large"=>R("Файл слишком большой для этого сервера.","The file is too large for this server."),
        "not_a_profile"=>R("Это не профиль SPT.","This is not an SPT profile."),
        "no_character"=>R("В этом профиле ещё нет персонажа.","This profile has no character yet."),
        "wrong_profile"=>R("Файл принадлежит другому профилю.","The file belongs to another profile."),
        "wrong_version"=>R("Файл от другой версии SPT.","The file is from another SPT version."),
        "name_taken" or "id_taken"=>R("Имя или номер уже занят другим профилем на сервере.","Another profile on the server uses the same name or number."),
        "method_not_allowed" or "unknown_action"=>R("Сервер это ещё не поддерживает. Нужен SPT AUTH 1.10.0 или новее.","The server does not support this yet. It needs SPT AUTH 1.10.0 or newer."),
        _=>AuthMessage(reply),
    };
}
