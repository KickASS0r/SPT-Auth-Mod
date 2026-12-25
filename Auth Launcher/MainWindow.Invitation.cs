using System.Globalization;
using SptAuth.Shared;

namespace SptAuth;

/// <summary>
/// Joining a server with an invitation (Authenticator 1.11.0 or newer): one line of text with address, certificate
/// fingerprint and a one-time code. The text comes from somebody else, so nothing in it is used before the player agreed,
/// and it never replaces a known certificate without the same question as a changed one. The code stays in memory only.
/// </summary>
public partial class MainWindow
{
    /// <summary>The accepted invitation until its code was used.</summary>
    Invitation? _invitation;

    /// <summary>What to put back when the server turns out not to be the one from the invitation.</summary>
    sealed record Joining(string Address,string? OldPin,bool NewServer,string? OldSelected);
    Joining? _joining;

    static bool LooksLikeInvitation(string? text)=>(text??"").TrimStart().StartsWith("SPTAUTH",StringComparison.Ordinal);

    Invitation? InvitationFor(string address)=>_invitation is {} i && i.Address==address?i:null;

    void SetupInvitation()
    {
        ServerInviteBox.TextChanged+=(_,_)=>ServerAddrBox.IsEnabled=ServerNameBox.IsEnabled=string.IsNullOrWhiteSpace(ServerInviteBox.Text);
    }

    void ResetInviteFields()
    {
        ServerInviteLabel.Text=R("Приглашение от владельца сервера","Invitation from the server owner");
        ServerInviteOr.Text=R("Или без приглашения:","Or without an invitation:");
        ServerInviteBox.Text="";
        ServerAddrBox.IsEnabled=ServerNameBox.IsEnabled=true;
    }

    /// <summary>The invitation, or null and the text for the player.</summary>
    Invitation? ReadInvitation(string? text,out string? problem)
    {
        var invite=InviteText.Read(text,out var error);
        problem=invite==null
            ?error=="version"
                ?R("Это приглашение создано более новой версией SPT AUTH. Обнови лаунчер.","This invitation was made by a newer version of SPT AUTH. Update the launcher.")
                :R("Это не приглашение или оно повреждено. Скопируй строку целиком.","This is not an invitation, or it is damaged. Copy the whole line.")
            :invite.ExpiresUtc<=DateTime.UtcNow
                ?R("Срок приглашения истёк. Попроси у владельца сервера новое.","This invitation has expired. Ask the server owner for a new one.")
                :null;
        return problem==null?invite:null;
    }

    /// <summary>
    /// The way this launcher already writes that server ("HOST:6969", "192.168.1.020:6969"): certificate, password and
    /// profile are remembered under it, a second spelling would look like a new server.
    /// </summary>
    string KnownSpelling(string address)
    {
        // a pin may be left over from a deleted entry, so it comes last
        var known=new[]{_settings.ServerAddress}.Concat(_settings.Servers.Select(s=>s.Address)).Concat(_settings.LastProfiles.Keys).Concat(_settings.TrustedServers.Keys).ToList();
        return known.Contains(address)?address:known.FirstOrDefault(k=>SameServer(k,address))??address;
    }

    static bool SameServer(string known,string address)=>known==address||InviteText.NormalizeAddress(known)==InviteText.NormalizeAddress(address);

    static string Spaced(string fingerprint)=>string.Join(" ",fingerprint.Chunk(8).Select(x=>new string(x)));

    async Task JoinAsync(string text)
    {
        if(ReadInvitation(text,out var problem) is not {} invite){ShowAddServerError(problem!);return;}
        var address=KnownSpelling(invite.Address);
        invite=invite with{Address=address};
        if(!Settings.GoodAddress(address)){ShowAddServerError(R("Проверь адрес и порт","Check address and port"));return;}
        if(address==_settings.ServerAddress)
        {
            ShowAddServerError(R("Это адрес твоего собственного сервера. Приглашение предназначено для других игроков.","This is the address of your own server. The invitation is meant for other players."));
            return;
        }

        var oldPin=_settings.TrustedServers.GetValueOrDefault(address);
        // signed in there before without a fingerprint: the certificate was valid by itself, so a new one is a change as well
        bool changed=invite.Fingerprint!=null && oldPin!=invite.Fingerprint
            && (oldPin!=null || _settings.LastProfiles.ContainsKey(address) || _passwords.UserFor(address)!=null);
        _editing=true;
        bool ok;
        try
        {
            ok=await Confirm(R("Подключиться по приглашению?","Join with this invitation?"),
                (invite.Server==""?"":R("Сервер","Server")+": "+invite.Server+"\n")+R("Адрес","Address")+": "+address+"\n"+
                (invite.Username is {} user?R("Для логина","For login")+": "+user+"\n":"")+
                R("Действует до","Valid until")+": "+invite.ExpiresUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture)+"\n\n"+
                R("Принимай приглашение, только если владелец сервера отправил его тебе лично.","Accept an invitation only if the server owner sent it to you directly."),
                R("Подключиться","Join"));
            if(ok && changed)
                ok=await Confirm(R("Сертификат изменился","Certificate changed"),
                    address+"\nSHA-256\n"+Spaced(invite.Fingerprint!)+"\n\n"+
                    (oldPin!=null
                        ?R("Ты уже подключался к этому адресу, и сертификат там был другим. Спроси владельца сервера, менял ли он его.","You have used this address before, and it had a different certificate. Ask the server owner whether it was changed.")
                        :R("Ты уже входил по этому адресу. Приглашение задаёт для него отпечаток сертификата. Спроси владельца сервера, верен ли он.","You have signed in at this address before. The invitation sets a certificate fingerprint for it. Ask the server owner whether it is right.")),
                    R("Доверять","Trust"),address,true);
        }
        finally{_editing=false;}
        if(!ok)
        {
            ShowModal(AddServerPanel);
            return;
        }

        // the state before the first try counts, also when the same invitation is pasted again
        if(_joining is {} earlier && earlier.Address!=address)
        {
            // that server stays in the list, so without an older fingerprint it keeps the one from its invitation
            if(earlier.OldPin!=null)UndoJoining();
            else _joining=null;
        }
        bool known=_settings.Servers.Any(s=>s.Address==address);
        if(invite.Fingerprint!=null)
        {
            _joining??=new(address,oldPin,!known,_settings.SelectedServer);
            if(oldPin!=invite.Fingerprint)
            {
                // a saved password must not go to a certificate it was not saved for
                await _passwords.ForgetAsync(address);
                _authTokens.Remove(address);
                _settings.TrustedServers[address]=invite.Fingerprint;
            }
        }
        _invitation=invite;
        ServerInviteBox.Text="";
        if(!known)_settings.Servers.Add(new ServerEntry{Name=invite.Server==""?Net.HostOf(address):invite.Server,Address=address});
        _settings.SelectedServer=address;
        _settings.Save();
        await ServerChangedAsync();
    }

    /// <summary>
    /// The server shows another certificate than the invitation says: no question whether to trust it, that is what the
    /// fingerprint is for. Puts the settings back and returns the text for the player; null when no invitation is involved.
    /// </summary>
    string? RefuseInvitedServer(string address)
    {
        if(_joining is not {} joining||joining.Address!=address)return null;
        UndoJoining();
        if(joining.NewServer)_settings.Servers.RemoveAll(s=>s.Address==address);
        if(_settings.SelectedServer==address && joining.OldSelected!=address)
            _settings.SelectedServer=_settings.Servers.Any(s=>s.Address==joining.OldSelected)?joining.OldSelected:null;
        _settings.Save();
        RebuildServerChoices();
        UpdateServerLabel();
        return address+"\n\n"+R("Сертификат этого сервера не совпадает с приглашением. Подключение отменено, ничего не отправлено. Попроси у владельца сервера новое приглашение.",
            "The certificate of this server does not match the invitation. The connection was cancelled and nothing was sent. Ask the server owner for a new invitation.");
    }

    /// <summary>Forgets the invitation and puts the certificate back that was known before.</summary>
    void UndoJoining()
    {
        if(_joining is not {} joining)return;
        if(joining.OldPin!=null)_settings.TrustedServers[joining.Address]=joining.OldPin;
        else _settings.TrustedServers.Remove(joining.Address);
        if(_invitation?.Address==joining.Address)_invitation=null;
        _joining=null;
    }

    /// <summary>Connected: the certificate was the right one.</summary>
    void InvitedServerReached(string address)
    {
        if(_joining?.Address==address)_joining=null;
        if(!_authServer && _invitation?.Address==address)_invitation=null;
    }

    /// <summary>
    /// A code field may hold the code alone or the whole invitation. False when it cannot be used here; then
    /// <paramref name="problem"/> says why. <paramref name="user"/>: the login the invitation is for.
    /// </summary>
    bool TakeCode(string? text,string address,out string code,out string? user,out string? problem)
    {
        code=(text??"").Trim();user=null;problem=null;
        if(!LooksLikeInvitation(code))return true;
        if(ReadInvitation(code,out problem) is not {} invite)return false;
        if(!SameServer(address,invite.Address))
        {
            problem=R("Это приглашение для другого сервера","This invitation is for another server")+": "+invite.Address;
            return false;
        }
        if(invite.Fingerprint!=null && _settings.TrustedServers.GetValueOrDefault(address) is {} pin && pin!=invite.Fingerprint)
        {
            problem=R("Приглашение указывает другой сертификат, не тот, что у этого сервера. Спроси владельца сервера.","The invitation names another certificate than the one of this server. Ask the server owner.");
            return false;
        }
        code=invite.Code;user=invite.Username;
        return true;
    }
}
