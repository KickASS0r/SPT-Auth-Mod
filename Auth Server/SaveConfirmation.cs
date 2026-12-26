using Microsoft.Extensions.Hosting;
using SemanticVersioning;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Servers;

namespace SptAuth.Server;

public sealed record Metadata : IModMetadata
{
    static Metadata() => ConsoleWidth.Apply();

    // Forge rules: GUID com.<user>.<mod>, Name and Author letters and digits only, Version equal to Version.props
    // The Forge takes every GUID only once, so the Linux package (own entry there) has its own. Folder and dll are the same everywhere.
#if SPTAUTH_LINUX
    public string ModGuid {get;init;}="com.kickass0r.sptauthlinux";
#elif SPTAUTH_LINUX_LAUNCHER
    public string ModGuid {get;init;}="com.kickass0r.sptauthlauncherlinux";
#else
    public string ModGuid {get;init;}="com.kickass0r.sptauth";
#endif
    public string Name {get;init;}="SptAuthServer";
    public string Author {get;init;}="KickASS0r";
    public SemanticVersioning.Version Version {get;init;}=new("1.13.0",false);
#if SPT41
    public SemanticVersioning.Range SptVersion {get;init;}=new("~4.1.7",false);
#else
    public SemanticVersioning.Range SptVersion {get;init;}=new("~5.0.0-0",false);
#endif
    public List<string>? Contributors {get;init;}
    public List<string>? Incompatibilities {get;init;}
    public Dictionary<string,SemanticVersioning.Range>? ModDependencies {get;init;}
    public string? Url {get;init;}="https://github.com/KickASS0r/SPT-Auth-Mod";
    public bool HasPrepatcher {get;init;}
    public string License {get;init;}="MIT";
}

/// <summary>
/// Server side of SPT AUTH (fork of SPT Echo). The launcher starts the server with a random channel id in SPT_AUTH_CHANNEL and
/// writes requests to user/SptAuthChannel/&lt;channel&gt;.request; only that launcher knows the id.
/// Request "&lt;nonce&gt;"      : save all profiles, reply "saved:&lt;nonce&gt;" or "failed:&lt;nonce&gt;".
/// Request "stop:&lt;nonce&gt;" : save, reply "stopping:&lt;nonce&gt;", then shut the server down gracefully
///                          (the 5.0 server swallows Ctrl+C after startup, so the launcher cannot stop it that way).
/// &lt;channel&gt;.saving exists from the moment a request is read until it is answered: saving can take long, and the
/// launcher must not take that for a server that does not react.
/// A failed save never stops the server.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class SaveConfirmation(SaveServer saves, IHostApplicationLifetime lifetime) : IOnUpdate
{
    private readonly string? _channel=Environment.GetEnvironmentVariable("SPT_AUTH_CHANNEL");
    private int _saving;

    public async Task<bool> OnUpdateAsync(long secondsSinceLastRun,CancellationToken cancellationToken)
    {
        if(_channel is not {} channel || !Guid.TryParseExact(channel,"N",out _))return false;
        string directory=Path.GetFullPath(Path.Combine("user","SptAuthChannel"));
        string request=Path.Combine(directory,channel+".request");
        string reply=Path.Combine(directory,channel+".reply");
        string saving=Path.Combine(directory,channel+".saving");
        if(!File.Exists(request) || Interlocked.Exchange(ref _saving,1)!=0)return false;
        try
        {
            long length=new FileInfo(request).Length;
            if(length!=32 && length!=37)return false;
            string text=await File.ReadAllTextAsync(request,cancellationToken);
            bool stop=text.StartsWith("stop:",StringComparison.Ordinal);
            string nonce=stop?text[5..]:text;
            if(!Guid.TryParseExact(nonce,"N",out _))return false;
            if(File.Exists(reply) && new FileInfo(reply).Length<=64)
            {
                string previous=await File.ReadAllTextAsync(reply,cancellationToken);
                if(previous.EndsWith(":"+nonce,StringComparison.Ordinal))return false;
            }
            string verdict=stop?"stopping:":"saved:";
            Sign(saving,true);
            try {await saves.SaveAsync(cancellationToken);}
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                Console.Error.WriteLine("[SPT AUTH] Save confirmation failed: "+ex);
                verdict="failed:";
                stop=false;
            }
            string temporary=reply+".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary,verdict+nonce,cancellationToken);
                File.Move(temporary,reply,true);
            }
            finally{File.Delete(temporary);}
            if(stop)
            {
                Console.WriteLine("[SPT AUTH] Profiles saved, server is shutting down on request of SPT AUTH.");
                lifetime.StopApplication();
            }
            return true;
        }
        // the request stays, so the next run tries again
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("[SPT AUTH] Save confirmation channel: "+ex.Message);
            return false;
        }
        finally
        {
            Sign(saving,false);
            Volatile.Write(ref _saving,0);
        }
    }

    private static void Sign(string file,bool on)
    {
        try
        {
            if(on)File.WriteAllBytes(file,[]);
            else File.Delete(file);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("[SPT AUTH] Save confirmation channel: "+ex.Message);
        }
    }
}
