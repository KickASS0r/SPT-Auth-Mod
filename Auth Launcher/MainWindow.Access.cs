using Avalonia.Input;
using SptAuth.Services;

namespace SptAuth;

public partial class MainWindow
{
    readonly ProfileAccess _access=new();
    string? _activeId;
    MiniProfile? _pendingEntry;
    TaskCompletionSource<bool>? _accessReply;
    string _requestedId="";
    bool _manage,_checking;
    string AccessDamaged=>R("Файл доступа SPT AUTH повреждён. Вход заблокирован.","SPT AUTH access data is damaged. Sign-in blocked.");
    string PasswordHelp=>R("Пароль · 4–64 символа. Латиница, цифры и знаки без пробелов.","Password · 4–64 English letters, digits or symbols without spaces.");
    bool CanEnter(string id)=>!_access.Damaged && (_activeId==id || _access.Get(id) is not {} pin || pin.Remembered());

    void SetupAccess()
    {
        SetupTransfer();
        AccountAccess.Click+=(_,_)=>{CloseAccount();if(_current is {} p)EditAccess(p);};
        CreatePassword.TextChanged+=(_,_)=>{
            CreateRemember.IsEnabled=!string.IsNullOrEmpty(CreatePassword.Text);
            if(!CreateRemember.IsEnabled)CreateRemember.IsChecked=false;
        };
        AccessCancel.Click+=(_,_)=>FinishAccess(false);
        AccessAccept.Click+=async (_,_)=>await SubmitAccess();
        RemovePassword.IsCheckedChanged+=(_,_)=>UpdateAccessFields();
        ChangePassword.TextChanged+=(_,_)=>UpdateAccessFields();
        KeyDown+=async (_,e)=>{
            if(!AccessPanel.IsVisible||e.Handled||_checking||_isDismissing)return;
            if(e.Key==Key.Escape){e.Handled=true;FinishAccess(false);}
            else if(e.Key==Key.Enter){e.Handled=true;await SubmitAccess();}
        };
        Closed+=(_,_)=>_accessReply?.TrySetResult(false);
    }
    void UpdateAccessFields()
    {
        ChangePassword.IsEnabled=RemovePassword.IsChecked!=true;
        RememberAccess.IsEnabled=ChangePassword.IsEnabled && (_access.Get(_requestedId)!=null || !string.IsNullOrEmpty(ChangePassword.Text));
        if(!RememberAccess.IsEnabled)RememberAccess.IsChecked=false;
    }
    void PromptPending()
    {
        if(Locked || !_ready || ModalBackdrop.IsVisible)return;
        // Authenticator server without a session: ask for sign-in once per connection when the launcher is free.
        // After that the big "Sign in" button opens it; closing another dialog must not bring it back.
        if(_authServer && !SignedIn && _profiles.Count==0)
        {
            if(!_signInOffered){_signInOffered=true;_=SignInAsync();}
            return;
        }
        if(_pendingEntry is not {} p)return;
        _pendingEntry=null;
        ChooseProfile(p);
    }
    async void ChooseProfile(MiniProfile p,Action? after=null)
    {
        if(Locked||!_ready||!_profiles.Contains(p)||ModalBackdrop.IsVisible)return;
        if(!CanEnter(p.ProfileId))
        {
            _editing=true;UpdatePlayButton();
            try{if(!await RequestAccess(p.ProfileId,p.Username,false))return;}
            finally{_editing=false;UpdatePlayButton();}
            if(!_profiles.Contains(p)||!_ready)return;
            _activeId=p.ProfileId;
        }
        if(_current!=p)SelectProfile(p,true,moveMarker:true);
        after?.Invoke();
    }
    async void EditAccess(MiniProfile p)
    {
        if(Locked||!_ready||!_profiles.Contains(p)||!CanEnter(p.ProfileId))return;
        _editing=true;UpdatePlayButton();
        try{await RequestAccess(p.ProfileId,p.Username,true);}
        finally{_editing=false;DrawProfiles();UpdatePlayButton();}
    }
    Task<bool> RequestAccess(string id,string login,bool manage)
    {
        if(_access.Damaged){SetStatus(AccessDamaged);return Task.FromResult(false);}
        if(_accessReply!=null)return Task.FromResult(false);
        _accessReply=new(TaskCreationOptions.RunContinuationsAsynchronously);
        _requestedId=id;_manage=manage;
        var protection=_access.Get(id);
        AccessTitle.Text=(manage?R("Доступ и запуск","Access and startup"):R("Вход в профиль","Sign in"))+"  ·  "+login;
        AccessInfo.IsVisible=!manage;
        AccessInfo.Text=R("Введи пароль профиля в SPT AUTH.","Enter this profile’s SPT AUTH password.");
        AccessPassword.Text=ChangePassword.Text="";
        AccessPassword.Watermark=manage?R("Текущий пароль","Current password"):R("Пароль","Password");
        AccessPassword.IsVisible=protection!=null;
        ChangePassword.IsVisible=manage;
        ChangePassword.Watermark=protection!=null?R("Новый пароль · оставь пустым, чтобы сохранить прежний","New password · leave empty to keep current"):Loc.T("optionalPassword");
        RemovePassword.IsVisible=manage&&protection!=null;
        RemovePassword.Content=R("Снять пароль","Remove password");
        RemovePassword.IsChecked=false;
        RememberAccess.Content=R("Запомнить вход в этот профиль","Remember this profile");
        RememberAccess.IsChecked=protection?.Remembered()==true;
        StartHere.Content=R("Выбирать при запуске лаунчера","Select on startup");
        StartHere.IsVisible=manage;
        StartHere.IsChecked=_settings.StartupProfiles.GetValueOrDefault(_settings.CurrentAddress)==id;
        AccessAccept.Content=manage?Loc.T("save"):R("Войти","Sign in");
        AccessError.IsVisible=false;
        UpdateAccessFields();
        ShowModal(AccessPanel);
        (protection!=null?AccessPassword:ChangePassword).Focus();
        return _accessReply.Task;
    }
    async Task SubmitAccess()
    {
        if(_checking||_accessReply==null||_isDismissing)return;
        var id=_requestedId;
        var current=_access.Get(id);
        var password=AccessPassword.Text??"";
        var next=ChangePassword.Text??"";
        bool delete=_manage && RemovePassword.IsChecked==true;
        bool remember=RememberAccess.IsChecked==true;
        bool pin=StartHere.IsChecked==true;
        _checking=true;AccessPanel.IsEnabled=false;
        void Error(string text){AccessError.Text=text;AccessError.IsVisible=true;}
        try
        {
            if(current!=null && (!_manage || delete || next!="" || (remember&&!current.Remembered())))
            {
                if(!ProfileAccess.ValidPassword(password)||!await Task.Run(()=>current.Matches(password)))
                {Error(R("Неверный пароль","Incorrect password"));return;}
            }
            ProfileLock? changed=current;
            if(delete)changed=null;
            else if(_manage && next!="")
            {
                if(!ProfileAccess.ValidPassword(next)){Error(PasswordHelp);return;}
                changed=await Task.Run(()=>ProfileLock.Create(next,remember));
            }
            else if(current!=null)changed=current.Remember(remember);
            if(changed!=current)_access.Set(id,changed);
            if(_manage)
            {
                var address=_settings.CurrentAddress;
                var before=_settings.StartupProfiles.GetValueOrDefault(address);
                if(pin)_settings.StartupProfiles[address]=id;
                else if(before==id)_settings.StartupProfiles.Remove(address);
                if(!_settings.Save())
                {
                    if(before==null)_settings.StartupProfiles.Remove(address);else _settings.StartupProfiles[address]=before;
                    Error(Settings.Warning??"Save failed");return;
                }
            }
            _checking=false;
            FinishAccess(true);
        }
        catch(Exception ex){Error(ex.Message);}
        finally{_checking=false;AccessPanel.IsEnabled=true;}
    }
    void FinishAccess(bool success)
    {
        if(_checking||_isDismissing||_accessReply==null)return;
        Dismiss(()=>{
            AccessPassword.Text=ChangePassword.Text="";
            var pending=_accessReply;_accessReply=null;
            ShowMain();
            pending?.TrySetResult(success);
        });
    }
}
