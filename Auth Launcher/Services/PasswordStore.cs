using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SptAuth.Services;

/// <summary>
/// Server passwords the player asked to remember, one account per server address. Windows encrypts them with DPAPI for
/// the signed-in Windows user, the address is part of the encryption, so an entry cannot be moved to another server.
/// Linux keeps them in the keyring of the desktop (Secret Service, command "secret-tool"); without a keyring nothing
/// is stored. The file itself never holds a readable password.
/// </summary>
internal sealed class PasswordStore
{
    sealed record Entry(string User,byte[]? Data);

    static readonly string FilePath=Path.Combine(Settings.BaseDir,"SptAuth.passwords.json");
    static readonly string? SecretTool=OperatingSystem.IsWindows()?null:LinuxGame.FindCommand("secret-tool");

    readonly string _path;
    readonly Dictionary<string,Entry> _entries=new(StringComparer.OrdinalIgnoreCase);

    public static bool Supported=>OperatingSystem.IsWindows()||SecretTool!=null;

    public PasswordStore():this(FilePath){}

    internal PasswordStore(string path)
    {
        _path=path;
        try
        {
            if(!File.Exists(path))return;
            foreach(var (address,entry) in JsonSerializer.Deserialize<Dictionary<string,Entry>>(File.ReadAllBytes(path))??[])
                if(!string.IsNullOrEmpty(entry?.User))_entries[address]=entry;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){} // worst case: type the password again
    }

    public string? UserFor(string address)=>_entries.GetValueOrDefault(address)?.User;

    /// <summary>null: nothing stored, another Windows user, or the keyring stayed locked.</summary>
    public async Task<string?> LoadAsync(string address)
    {
        if(!_entries.TryGetValue(address,out var entry))return null;
        try
        {
            if(OperatingSystem.IsWindows())
                return entry.Data==null?null:Encoding.UTF8.GetString(Protect(entry.Data,Scope(address),false));
            var (code,text)=await RunSecretTool(null,["lookup",..Attributes(address)]);
            return code==0&&text.Trim()!=""?Encoding.UTF8.GetString(Convert.FromBase64String(text.Trim())):null;
        }
        catch(Exception ex) when(ex is Win32Exception or IOException or FormatException or InvalidOperationException){return null;}
    }

    public async Task<bool> SaveAsync(string address,string user,string password)
    {
        if(!Supported)return false;
        try
        {
            byte[]? data=null;
            var plain=Encoding.UTF8.GetBytes(password);
            if(OperatingSystem.IsWindows())data=Protect(plain,Scope(address),true);
            // base64: the tool must not trip over line ends or special characters
            else if((await RunSecretTool(Convert.ToBase64String(plain),["store","--label=SPT AUTH "+address,..Attributes(address)])).Code!=0)return false;
            _entries[address]=new(user,data);
            Write();
            return true;
        }
        catch(Exception ex) when(ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }

    public async Task ForgetAsync(string address)
    {
        if(!_entries.Remove(address))return;
        try{Write();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        try{if(SecretTool!=null)await RunSecretTool(null,["clear",..Attributes(address)]);}
        catch(Exception ex) when(ex is Win32Exception or IOException or InvalidOperationException){}
    }

    void Write()=>SafeFile.Write(_path,JsonSerializer.SerializeToUtf8Bytes(_entries));

    static byte[] Scope(string address)=>Encoding.UTF8.GetBytes("SPT AUTH|"+address.ToLowerInvariant());
    static string[] Attributes(string address)=>["application","spt-auth","server",address.ToLowerInvariant()];

    static async Task<(int Code,string Output)> RunSecretTool(string? input,string[] arguments)
    {
        if(SecretTool==null)return (-1,"");
        var start=new ProcessStartInfo(SecretTool){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in arguments)start.ArgumentList.Add(argument);
        using var process=Process.Start(start)??throw new InvalidOperationException();
        if(input!=null)await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var output=process.StandardOutput.ReadToEndAsync();
        _=process.StandardError.ReadToEndAsync();
        // a locked keyring asks the player for its password first
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try{await process.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{process.Kill();}catch(InvalidOperationException){} return (-1,"");}
        return (process.ExitCode,await output);
    }

    // ---------------------------------------------------------------- DPAPI, current Windows user

    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Size; public IntPtr Data; }

    const int NoUi=1; // CRYPTPROTECT_UI_FORBIDDEN

    static byte[] Protect(byte[] input,byte[] scope,bool encrypt)
    {
        var inputPin=GCHandle.Alloc(input,GCHandleType.Pinned);
        var scopePin=GCHandle.Alloc(scope,GCHandleType.Pinned);
        var output=new Blob();
        try
        {
            var source=new Blob{Size=input.Length,Data=inputPin.AddrOfPinnedObject()};
            var extra=new Blob{Size=scope.Length,Data=scopePin.AddrOfPinnedObject()};
            bool ok=encrypt
                ?CryptProtectData(ref source,null,ref extra,IntPtr.Zero,IntPtr.Zero,NoUi,ref output)
                :CryptUnprotectData(ref source,IntPtr.Zero,ref extra,IntPtr.Zero,IntPtr.Zero,NoUi,ref output);
            if(!ok)throw new Win32Exception(Marshal.GetLastWin32Error());
            var result=new byte[output.Size];
            Marshal.Copy(output.Data,result,0,result.Length);
            return result;
        }
        finally
        {
            inputPin.Free();scopePin.Free();
            if(output.Data!=IntPtr.Zero)LocalFree(output.Data);
        }
    }

    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob input,string? description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,ref Blob output);
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref Blob input,IntPtr description,ref Blob entropy,IntPtr reserved,IntPtr prompt,int flags,ref Blob output);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
}
