using System.Text.RegularExpressions;
using Avalonia.Input;
using SptAuth.Services;

namespace SptAuth;

/// <summary>
/// Sign-in at servers that run the Authenticator server mod (/authenticator/v1).
/// The server hides the profile list until sign-in; the session token replaces the profile ID as -token for the game.
/// Tokens live only in memory for the running launcher. A password is stored only when the player ticks
/// "Remember password" (Services/PasswordStore.cs); the launcher then signs in by itself.
/// </summary>
public partial class MainWindow
{
    /// <summary>The connected server runs the Authenticator mod.</summary>
    bool _authServer;
    /// <summary>Session tokens of this launcher run, per server address.</summary>
    readonly Dictionary<string,string> _authTokens=new(StringComparer.OrdinalIgnoreCase);
    readonly PasswordStore _passwords=new();
    /// <summary>No automatic sign-in at these addresses in this run: signed out by hand, or the saved password did not work.</summary>
    readonly HashSet<string> _noAutoSignIn=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Shown in the next sign-in window: why the saved password did not work.</summary>
    string? _authNotice;
    TaskCompletionSource<bool>? _authReply;
    bool _authChange, _authBusy;

    bool SignedIn=>_authServer && _api?.SessionToken!=null;

    /// <summary>The automatic sign-in prompt was shown for the current connection.</summary>
    bool _signInOffered;

    void SetupServerAuth()
    {
        AuthAccept.Click+=async (_,_)=>await SubmitServerAuth();
        AuthCancel.Click+=(_,_)=>FinishServerAuth(false);
        AuthCreate.Click+=(_,_)=>{
            if(_authBusy||_isDismissing||_authReply==null)return;
            Dismiss(()=>{
                ClearAuthFields();
                var pending=_authReply;_authReply=null;
                ShowMain();
                pending?.TrySetResult(false);
                ShowCreatePanel();
            });
        };
        AuthSetupToggle.IsCheckedChanged+=(_,_)=>UpdateAuthFields();
        AuthRemember.Click+=async (_,_)=>{
            // unticking deletes the stored password at once, not only with the next sign-in
            if(AuthRemember.IsChecked==true||_api is not {} api||_passwords.UserFor(api.Address)==null)return;
            AuthPassword.Text="";
            await _passwords.ForgetAsync(api.Address);
        };
        AuthForgot.Click+=async (_,_)=>await ForgotPasswordAsync();
        AuthLocalCode.Click+=(_,_)=>UseLocalSetupCode();
        AccountLogout.Click+=async (_,_)=>{CloseAccount();await SignOutAsync();};
        AccountServerPassword.Click+=async (_,_)=>{
            CloseAccount();
            if(Locked||!SignedIn)return;
            _editing=true;UpdatePlayButton();
            try{await RequestServerAuth(change:true);}
            finally{_editing=false;UpdatePlayButton();}
        };
        KeyDown+=async (_,e)=>{
            if(!ServerLoginPanel.IsVisible||e.Handled||_authBusy||_isDismissing)return;
            if(e.Key==Key.Escape){e.Handled=true;FinishServerAuth(false);}
            else if(e.Key==Key.Enter){e.Handled=true;await SubmitServerAuth();}
        };
        Closed+=(_,_)=>_authReply?.TrySetResult(false);
    }

    /// <summary>Called on every refresh: detects the mod and restores this run's session for the address.</summary>
    async Task PrepareServerAuthAsync()
    {
        _transfersOff=false;
        if(_api is null)return;
        _authServer=await _api.DetectAuthenticatorAsync();
        if(!_authServer)return;
        if(_api.SessionToken==null && _authTokens.TryGetValue(_api.Address,out var token))_api.SetSession(token);
        if(_api.SessionToken!=null && !(await _api.AuthSessionAsync()).Ok)_authTokens.Remove(_api.Address);
        if(_api.SessionToken==null)await SignInSavedAsync(_api);
        _=_api.ReportPresenceAsync(true);
        await CheckTransfersAsync();
    }

    /// <summary>Reports the open launcher to the server, also while it is in the tray or the game runs.</summary>
    void SetupPresence()
    {
        var timer=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
        timer.Tick+=(_,_)=>{if(SignedIn && _api is {} api)_=api.ReportPresenceAsync(true);};
        timer.Start();
        Closed+=(_,_)=>timer.Stop();
    }

    /// <summary>The player leaves this server. While a game still runs the server must not hear that.</summary>
    Task LeaveServerAsync(SptApi? api)=>api==null||IsGameRunning()?Task.CompletedTask:api.ReportPresenceAsync(false);

    /// <summary>Signs in with the remembered password, if there is one. A failed try is not repeated in this run.</summary>
    async Task<bool> SignInSavedAsync(SptApi api)
    {
        if(_noAutoSignIn.Contains(api.Address)||_passwords.UserFor(api.Address) is not {} user)return false;
        if(await _passwords.LoadAsync(api.Address) is not {} password){_noAutoSignIn.Add(api.Address);return false;}
        var reply=await api.AuthLoginAsync(user,password);
        if(reply.Ok && api.SessionToken is {} token){_authTokens[api.Address]=token;return true;}
        _noAutoSignIn.Add(api.Address);
        if(reply.Error=="invalid_credentials")
        {
            await _passwords.ForgetAsync(api.Address);
            _authNotice=R("Сохранённый пароль больше не подходит. Введи его заново.","The saved password no longer works. Enter it again.");
        }
        else _authNotice=AuthMessage(reply);
        return false;
    }

    /// <summary>Stores or forgets the password after the server accepted it.</summary>
    async Task KeepPasswordAsync(string address,string user,string password,bool keep)
    {
        if(!keep)await _passwords.ForgetAsync(address);
        else if(!await _passwords.SaveAsync(address,user,password))
            SetStatus(R("Не удалось сохранить пароль","The password could not be saved"));
    }

    async Task FillSavedPasswordAsync()
    {
        if(_api is not {} api||_authChange||_passwords.UserFor(api.Address) is not {} user)return;
        var request=_authReply;
        if(AuthUser.Text=="")AuthUser.Text=user;
        if(!user.Equals(AuthUser.Text,StringComparison.OrdinalIgnoreCase))return;
        if(await _passwords.LoadAsync(api.Address) is {} saved && _authReply==request && string.IsNullOrEmpty(AuthPassword.Text)
            && AuthRemember.IsChecked==true && user.Equals(AuthUser.Text,StringComparison.OrdinalIgnoreCase))AuthPassword.Text=saved;
    }

    static string RememberLabel()=>PasswordStore.Supported
        ?R("Запомнить пароль","Remember password")
        :R("Запомнить пароль (нужен secret-tool)","Remember password (needs secret-tool)");

    void RememberSession()
    {
        if(_api?.SessionToken is {} token)_authTokens[_api.Address]=token;
    }

    void UpdateServerAuthMenu()
    {
        AccountLogout.IsVisible=AccountServerPassword.IsVisible=SignedIn;
        UpdateTransferMenu();
        Tool(AccountServerPassword,"icon_key",R("Пароль на сервере","Server password"),"◇");
        Tool(AccountLogout,"icon_exit",R("Выйти с сервера","Sign out from server"),"⏻");
    }

    /// <summary>No profile to show: sign in first on an Authenticator server, otherwise create one.</summary>
    void ShowEntryPanel()
    {
        // while connecting the launcher is locked; PromptPending opens the sign-in afterwards
        if(_authServer && !SignedIn)
        {
            // an invitation for a new player leads straight to the new profile
            if(InvitationFor(_settings.CurrentAddress) is {Username:null})ShowCreatePanel();
            else if(!Locked)_=SignInAsync();
        }
        else ShowCreatePanel();
    }

    async Task SignInAsync()
    {
        if(Locked||!_ready||ModalBackdrop.IsVisible||!_authServer)return;
        _editing=true;UpdatePlayButton();
        bool ok;
        try{ok=await RequestServerAuth(change:false);}
        finally{_editing=false;UpdatePlayButton();}
        if(ok)await RefreshSafeAsync();
    }

    async Task SignOutAsync()
    {
        if(Locked||_api==null||!SignedIn||IsGameRunning())return;
        _authTokens.Remove(_api.Address);
        _noAutoSignIn.Add(_api.Address); // a saved password stays, but must not sign in again right away
        try{await _api.AuthLogoutAsync();}
        catch(Exception ex){SetStatus(ex.Message);}
        _current=null;_activeId=null;
        await RefreshSafeAsync();
        UpdateServerAuthMenu();
        if(_profiles.Count==0)await SignInAsync();
    }

    Task<bool> RequestServerAuth(bool change)
    {
        if(_authReply!=null)return Task.FromResult(false);
        _authReply=new(TaskCreationOptions.RunContinuationsAsynchronously);
        _authChange=change;
        ClearAuthFields();
        AuthTitle.Text=(change?R("Пароль на сервере","Server password"):R("Вход на сервер","Server sign-in"))+"  ·  "+_settings.CurrentAddress;
        AuthInfo.Text=change
            ?R("После смены пароля остальные сессии этого профиля завершатся.","Changing the password ends all other sessions of this profile.")
            :R("Этот сервер защищён паролем. Войди своим логином. Есть код настройки от администратора? Отметь пункт ниже.","This server is password protected. Sign in with your login. Got a setup code from the host? Tick the box below.");
        AuthUser.Watermark=R("Логин","Login");
        AuthUser.Text=change?"":(_settings.LastProfiles.GetValueOrDefault(_settings.CurrentAddress)??"");
        AuthSetupToggle.Content=R("У меня есть код настройки","I have a setup code");
        AuthForgot.Content=R("Забыл пароль?","Forgot password?");
        AuthLocalCode.Content=R("Взять код с локального сервера","Use code from local server");
        AuthSetupToggle.IsChecked=false;
        AuthCode.Watermark=R("Код настройки · XXXX-XXXX-XXXX-XXXX","Setup code · XXXX-XXXX-XXXX-XXXX");
        AuthCreate.Content=R("Новый профиль","New profile");
        AuthAccept.Content=change?Loc.T("save"):R("Войти","Sign in");
        AuthError.IsVisible=false;
        AuthRemember.Content=RememberLabel();
        AuthRemember.IsEnabled=PasswordStore.Supported;
        AuthRemember.IsChecked=_passwords.UserFor(_settings.CurrentAddress)!=null;
        if(!change && _authNotice is {} notice){AuthError.Text=notice;AuthError.IsVisible=true;_authNotice=null;}
        if(!change && InvitationFor(_settings.CurrentAddress) is {Username:{} invited} invite)
        {
            AuthUser.Text=invited;
            AuthSetupToggle.IsChecked=true;
            AuthCode.Text=invite.Code;
        }
        UpdateAuthFields();
        ShowModal(ServerLoginPanel);
        if(AuthSetupToggle.IsChecked==true){AuthNewPassword.Focus();return _authReply.Task;}
        _=FillSavedPasswordAsync();
        (change||AuthUser.Text!=""?AuthPassword:AuthUser).Focus();
        return _authReply.Task;
    }

    void UpdateAuthFields()
    {
        bool setup=!_authChange && AuthSetupToggle.IsChecked==true;
        AuthUser.IsVisible=!_authChange;
        AuthRemember.IsVisible=!_authChange;
        AuthSetupToggle.IsVisible=!_authChange;
        AuthForgot.IsVisible=!_authChange && !setup;
        AuthLocalCode.IsVisible=setup && LocalSetupCodesFile()!=null;
        AuthCreate.IsVisible=!_authChange;
        AuthCode.IsVisible=setup;
        AuthPassword.IsVisible=!setup;
        AuthPassword.Watermark=_authChange?R("Текущий пароль","Current password"):R("Пароль","Password");
        AuthNewPassword.IsVisible=AuthRepeat.IsVisible=setup||_authChange;
        AuthNewPassword.Watermark=R("Новый пароль","New password");
        AuthRepeat.Watermark=R("Повтори новый пароль","Repeat new password");
    }

    /// <summary>
    /// Profile migration on the own PC: the Authenticator writes setup codes for profiles without a password
    /// (first start, "Forgot password") to user/mods/Authenticator/data/setup-codes.txt. Only for the local
    /// server; whoever can read that file is the server operator anyway. Remote servers never show this.
    /// </summary>
    string? LocalSetupCodesFile()
    {
        if(_settings.SelectedRemote!=null)return null;
        try
        {
            var dir=Path.GetDirectoryName(_settings.ResolveServerExe());
            if(string.IsNullOrEmpty(dir))return null;
            var file=Path.Combine(dir,"user","mods","Authenticator","data","setup-codes.txt");
            return File.Exists(file)?file:null;
        }
        catch{return null;}
    }

    static readonly Regex SetupCodePattern=new("^[A-Z2-9]{4}(-[A-Z2-9]{4}){3}$",RegexOptions.CultureInvariant);

    /// <summary>Newest code listed for the login; older lines of the same login are superseded.</summary>
    static string? FindSetupCode(string file,string user)
    {
        string? code=null;
        foreach(var line in File.ReadLines(file))
        {
            var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==2 && string.Equals(parts[0],user,StringComparison.OrdinalIgnoreCase) && SetupCodePattern.IsMatch(parts[1]))code=parts[1];
        }
        return code;
    }

    void UseLocalSetupCode()
    {
        void Error(string text){AuthError.Text=text;AuthError.IsVisible=true;}
        var user=(AuthUser.Text??"").Trim();
        if(user==""){Error(R("Введи логин","Enter your login"));AuthUser.Focus();return;}
        var file=LocalSetupCodesFile();
        string? code=null;
        try{if(file!=null)code=FindSetupCode(file,user);}
        catch(Exception ex){Error(ex.Message);return;}
        if(code==null)
        {
            Error(R("Для этого логина в setup-codes.txt нет кода. Создай код в SIC в разделе Authenticator или нажми «Забыл пароль?».",
                "No setup code for this login in setup-codes.txt. Create one in the SIC under Authenticator, or use \"Forgot password?\"."));
            return;
        }
        AuthCode.Text=code;
        AuthError.IsVisible=false;
        AuthNewPassword.Focus();
    }

    void ClearAuthFields()=>AuthPassword.Text=AuthNewPassword.Text=AuthRepeat.Text=AuthCode.Text="";

    async Task SubmitServerAuth()
    {
        if(_authBusy||_authReply==null||_isDismissing||_api==null)return;
        void Error(string text){AuthError.Text=text;AuthError.IsVisible=true;}
        var user=(AuthUser.Text??"").Trim();
        var password=AuthPassword.Text??"";
        var next=AuthNewPassword.Text??"";
        bool setup=!_authChange && AuthSetupToggle.IsChecked==true;
        if(!_authChange && user==""){Error(R("Введи логин","Enter your login"));return;}
        if((setup||_authChange) && next!=(AuthRepeat.Text??"")){Error(R("Новые пароли не совпадают","The new passwords do not match"));return;}
        if(setup && string.IsNullOrWhiteSpace(AuthCode.Text)){Error(R("Введи код настройки","Enter the setup code"));return;}
        string code="";
        if(setup)
        {
            if(!TakeCode(AuthCode.Text,_api.Address,out code,out var invited,out var problem)){Error(problem!);return;}
            if(LooksLikeInvitation(AuthCode.Text) && !user.Equals(invited,StringComparison.OrdinalIgnoreCase))
            {
                Error(invited==null
                    ?R("Это приглашение для нового игрока. Нажми «Новый профиль».","This invitation is for a new player. Use \"New profile\".")
                    :R("Это приглашение для логина","This invitation is for login")+": "+invited);
                return;
            }
        }
        if(!setup && password==""){Error(R("Введи пароль","Enter your password"));return;}
        _authBusy=true;ServerLoginPanel.IsEnabled=false;
        try
        {
            var reply=_authChange ? await _api.AuthPasswordAsync(password,next)
                : setup ? await _api.AuthSetupAsync(user,code,next)
                : await _api.AuthLoginAsync(user,password);
            if(!reply.Ok){Error(AuthMessage(reply));return;}
            if(!_authChange)
            {
                RememberSession();
                if(setup && InvitationFor(_api.Address) is {Username:not null})_invitation=null;
                _settings.LastProfiles[_settings.CurrentAddress]=reply.Username??user;
                _settings.Save();
                _noAutoSignIn.Remove(_api.Address);
                await KeepPasswordAsync(_api.Address,reply.Username??user,setup?next:password,AuthRemember.IsChecked==true);
            }
            else if(_passwords.UserFor(_api.Address) is {} saved)await KeepPasswordAsync(_api.Address,saved,next,true);
            _authBusy=false;
            FinishServerAuth(true);
            if(_authChange)SetStatus(R("Пароль изменён","Password changed"));
        }
        catch(Exception ex){Error(ex.Message);}
        finally{_authBusy=false;ServerLoginPanel.IsEnabled=true;}
    }

    /// <summary>
    /// "Forgot password": the server writes a one-time setup code for the operator (setup-codes.txt, server log).
    /// The player gets it from the operator and sets a new password with "I have a setup code".
    /// </summary>
    async Task ForgotPasswordAsync()
    {
        if(_authBusy||_authReply==null||_authChange||_isDismissing||_api==null)return;
        var user=(AuthUser.Text??"").Trim();
        if(user==""){AuthError.Text=R("Введи логин","Enter your login");AuthError.IsVisible=true;return;}
        _authBusy=true;ServerLoginPanel.IsEnabled=false;
        try
        {
            var reply=await _api.AuthForgotAsync(user);
            if(!reply.Ok)
            {
                AuthError.Text=reply.Error=="reset_disabled"
                    ?R("На этом сервере сброс пароля отключён. Обратись к администратору.","Password reset is turned off on this server. Contact the host.")
                    :AuthMessage(reply);
                AuthError.IsVisible=true;
                return;
            }
            AuthError.IsVisible=false;
            AuthInfo.Text=R("Запрос отправлен. Если логин существует, администратор сервера получил одноразовый код настройки. Получи код у него и задай новый пароль ниже. Старый пароль действует, пока код не использован.",
                "Request sent. If the login exists, the server host received a one-time setup code. Get the code from the host and set a new password below. Your old password keeps working until the code is used.");
            AuthSetupToggle.IsChecked=true;
            AuthCode.Focus();
        }
        catch(Exception ex){AuthError.Text=ex.Message;AuthError.IsVisible=true;}
        finally{_authBusy=false;ServerLoginPanel.IsEnabled=true;}
    }

    void FinishServerAuth(bool success)
    {
        if(_authBusy||_isDismissing||_authReply==null)return;
        Dismiss(()=>{
            ClearAuthFields();
            var pending=_authReply;_authReply=null;
            ShowMain();
            UpdateServerAuthMenu();
            pending?.TrySetResult(success);
        });
    }

    /// <summary>Registers on an Authenticator server: the account gets its password right away and is signed in.</summary>
    async Task CreateServerProfileAsync(string username,string password,string edition,bool pin,bool remember)
    {
        if(_api==null)return;
        if(!TakeCode(CreateInvite.Text,_api.Address,out var invitation,out var invited,out var problem)){ShowCreateError(problem!);return;}
        if(invited!=null)
        {
            ShowCreateError(R("Это приглашение для существующего логина. Войди с ним как с кодом настройки","This invitation is for an existing login. Sign in with it as a setup code")+": "+invited);
            return;
        }
        _editing=true;
        CreatePanel.IsEnabled=false;
        UpdatePlayButton();
        try
        {
            var reply=await _api.AuthRegisterAsync(username,password,edition,invitation==""?null:invitation);
            if(!reply.Ok)
            {
                if(reply.Error is "invitation_required" or "invitation_invalid")CreateInvite.IsVisible=true;
                ShowCreateError(AuthMessage(reply));
                return;
            }
            if(InvitationFor(_api.Address) is {Username:null})_invitation=null;
            CreateInvite.Text="";
            CreatePassword.Text="";
            RememberSession();
            _noAutoSignIn.Remove(_api.Address);
            await KeepPasswordAsync(_api.Address,reply.Username??username,password,remember);
            var profiles=await _api.GetProfilesAsync();
            if(pin && reply.ProfileId!=null)_settings.StartupProfiles[_settings.CurrentAddress]=reply.ProfileId;
            _settings.LastProfiles[_settings.CurrentAddress]=username;
            _settings.Save();
            await CloseEditionsAsync();
            await DismissAsync(()=>{
                ApplyProfiles(profiles,username);
                UpdateServerAuthMenu();
                ShowMain();
                SetStatus(StartupWarning());
            });
        }
        catch(Exception ex)
        {
            await RefreshSafeAsync();
            if(!_ready)ShowError(ex.Message);
            else ShowCreateError(ex.Message);
        }
        finally
        {
            _editing=false;
            CreatePanel.IsEnabled=true;
            UpdatePlayButton();DrawProfiles();
        }
    }

    /// <summary>User-facing text for an Authenticator error code.</summary>
    string AuthMessage(AuthReply reply)=>reply.Error switch
    {
        "invalid_credentials"=>R("Неверный логин, пароль или код","Wrong login, password or code"),
        "too_many_attempts"=>R("Слишком много попыток. Подожди","Too many attempts. Wait")+$" {reply.RetryAfterSeconds ?? 60} s",
        "password_too_short"=>R("Пароль слишком короткий","Password too short"),
        "password_too_long"=>R("Пароль слишком длинный","Password too long"),
        "password_equals_username"=>R("Пароль не должен совпадать с логином","Password must differ from the login"),
        "registration_closed"=>R("Регистрация на сервере закрыта","Registration is closed on this server"),
        "invitation_required"=>R("Для нового профиля на этом сервере нужно приглашение. Попроси его у владельца сервера и вставь выше.","This server needs an invitation for a new profile. Ask the server owner for one and paste it above."),
        "invitation_invalid"=>R("Приглашение недействительно: истекло, отозвано или уже использовано. Попроси у владельца сервера новое.","The invitation is not valid: expired, revoked or already used. Ask the server owner for a new one."),
        "register_failed"=>Loc.T("errProfileExists"),
        "username_reserved"=>R("Этот логин зарезервирован, выбери другой.","This login is reserved, please choose another one."),
        "not_logged_in"=>R("Сессия истекла. Войди снова.","Session expired. Sign in again."),
        "invalid_request"=>R("Сервер отклонил запрос","Server rejected request"),
        _=>R("Ошибка сервера","Server error")+$" ({reply.Error ?? reply.Status.ToString()})",
    };
}
