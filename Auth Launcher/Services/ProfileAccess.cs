using System.Security.Cryptography;
using System.Text.Json;
using System.Security.Principal;

namespace SptAuth.Services;

// A local privacy lock in SPT AUTH. No password is sent to SPT or included in a game save.
internal sealed record ProfileLock(byte[] Salt,byte[] Digest,string? RememberFor)
{
    static readonly string WindowsUser=GetWindowsUser();
    static string GetWindowsUser()
    {
        if(!OperatingSystem.IsWindows())return Environment.UserName;
        using var account=WindowsIdentity.GetCurrent();
        return account.User!.Value;
    }
    public bool Remembered()=>RememberFor==WindowsUser;
    public ProfileLock Remember(bool enabled)=>this with { RememberFor=enabled?WindowsUser:null };
    private static byte[] Derive(string value,byte[] salt)=>
        Rfc2898DeriveBytes.Pbkdf2(value,salt,600000,HashAlgorithmName.SHA256,32);
    public static ProfileLock Create(string value,bool remember)
    {
        var salt=RandomNumberGenerator.GetBytes(24);
        return new ProfileLock(salt,Derive(value,salt),null).Remember(remember);
    }
    public bool Matches(string value)=>CryptographicOperations.FixedTimeEquals(Digest,Derive(value,Salt));
}

internal sealed class ProfileAccess
{
    // Preserve the lock across restores and changes to the address of a local server.
    private readonly string _path=Path.Combine(Settings.BaseDir,"SptAuth.access.json");
    private Dictionary<string,ProfileLock> _locks=new();
    public bool Damaged {get;private set;}
    public ProfileAccess()
    {
        Legacy.CopyAccess(_path);
        try
        {
            if(!File.Exists(_path))return;
            _locks=JsonSerializer.Deserialize<Dictionary<string,ProfileLock>>(File.ReadAllBytes(_path))??throw new InvalidDataException();
            if(_locks.Values.Any(x=>x?.Salt?.Length!=24||x.Digest?.Length!=32))throw new InvalidDataException();
        }
        catch{Damaged=true;_locks=new();}
    }
    public ProfileLock? Get(string id)=>_locks.GetValueOrDefault(id);
    public void Set(string id,ProfileLock? value)
    {
        if(Damaged||string.IsNullOrWhiteSpace(id))throw new InvalidDataException(Loc.Message("Profile access unavailable"));
        var next=new Dictionary<string,ProfileLock>(_locks);
        if(value==null)next.Remove(id);else next[id]=value;
        SafeFile.Write(_path,JsonSerializer.SerializeToUtf8Bytes(next));
        _locks=next;
    }
    public void Preflight()
    {
        if(Damaged)throw new InvalidDataException(Loc.Message("Profile access unavailable"));
        SafeFile.Write(_path,JsonSerializer.SerializeToUtf8Bytes(_locks));
    }
    public static bool ValidName(string name)=>name.Length is >=2 and <=24 && name.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-')&&name.Any(char.IsAsciiLetterOrDigit);
    public static bool ValidPassword(string password)=>password.Length is >=4 and <=64 && password.All(c=>c is >= '!' and <= '~');
}
