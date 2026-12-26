using System.Diagnostics;
using System.Text;

namespace SptAuth.Services;

public sealed partial class ServerManager
{
    private string? _saveRequest;
    private string? _saveReply;
    /// <summary>Exists while the server mod saves (since 1.12.1): the server is slow, not silent.</summary>
    private string? _savingSign;
    private static readonly TimeSpan SilenceLimit=TimeSpan.FromSeconds(20), SaveLimit=TimeSpan.FromMinutes(5);
    public bool SaveConfirmed {get;private set;}
    /// <summary>This server has saved and is shutting down. It answers no further request.</summary>
    private bool _stopping;

    private void PrepareSaveChannel(ProcessStartInfo start)
    {
        SaveConfirmed=_stopping=false;
        string runtime=start.WorkingDirectory;
        if(!File.Exists(Path.Combine(runtime,"user","mods","SptAuth.Server","SptAuth.Server.dll")))return;
        string channel=Guid.NewGuid().ToString("N");
        string folder=Path.Combine(runtime,"user","SptAuthChannel");
        Directory.CreateDirectory(folder);
        _saveRequest=Path.Combine(folder,channel+".request");
        _saveReply=Path.Combine(folder,channel+".reply");
        _savingSign=Path.Combine(folder,channel+".saving");
        start.Environment["SPT_AUTH_CHANNEL"]=channel;
    }

    private async Task ConfirmServerSave()
    {
        SaveConfirmed=false;
        if(_saveRequest is not {} request || _saveReply is not {} reply)return;
        string nonce=Guid.NewGuid().ToString("N");
        ClearSaveFiles();
        SafeFile.Write(request,Encoding.ASCII.GetBytes(nonce));
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while(!timeout.IsCancellationRequested)
            {
                // read the reply before checking the process, see StopThroughChannel
                bool exited=_process?.HasExited!=false;
                if(File.Exists(reply))
                {
                    if(new FileInfo(reply).Length>64)throw new IOException(Loc.T("saveNotConfirmed"));
                    string message=await File.ReadAllTextAsync(reply,timeout.Token);
                    if(message=="saved:"+nonce)
                    {
                        SaveConfirmed=true;
                        WriteLog("[SPT AUTH] SPT SaveAsync completed; write confirmed by server.");
                        return;
                    }
                    if(message=="failed:"+nonce)throw new IOException(Loc.T("saveNotConfirmed"));
                }
                if(exited)throw new IOException(Loc.T("saveNotConfirmed"));
                await Task.Delay(150,timeout.Token);
            }
            throw new IOException(Loc.T("saveNotConfirmed"));
        }
        catch(OperationCanceledException ex){throw new IOException(Loc.T("saveNotConfirmed"),ex);}
        finally{ClearSaveFiles();}
    }

    /// <summary>True when the server was started with the SPT AUTH server mod channel.</summary>
    private bool HasSaveChannel=>_saveRequest!=null && _saveReply!=null;

    /// <summary>
    /// Asks the SPT AUTH server mod to save and shut the server down (IHostApplicationLifetime.StopApplication).
    /// The SPT 5.0 server ignores Ctrl+C after startup, so this is the graceful way to stop it.
    /// </summary>
    private async Task StopThroughChannel(Process process,int exitTimeoutMs)
    {
        // a second try: the answer may also have come after the first one gave up
        bool again=_stopping || ReadReply()?.StartsWith("stopping:",StringComparison.Ordinal)==true;
        if(!again)await RequestStop(process);
        _stopping=SaveConfirmed=true;
        ClearSaveFiles();
        if(!await Task.Run(()=>process.WaitForExit(exitTimeoutMs)))
        {
            string text=Loc.Message("The profiles are saved, but the server is still running. Close browser pages of the server and try again in a moment.");
            if(ShutdownWaits() is {} waits)text+="\n\n"+Loc.Message("The server is waiting for:")+" "+waits;
            // it had its time twice: something in the server hangs and may never end
            throw again?new ServerSilentException(text){Saved=true}:new IOException(text);
        }
    }

    /// <summary>
    /// The answer of the server mod, null when there is none or it cannot be read right now. Only this launcher and the
    /// server it started know the channel, so any "stopping" is an answer to it. Never deletes an old answer: the mod could
    /// replace it at that moment. Shared for writing and deleting, so that the mod is not in the way of this and vice versa.
    /// </summary>
    private string? ReadReply()
    {
        try
        {
            using var file=new FileStream(_saveReply!,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(file.Length>64)return null;
            using var reader=new StreamReader(file,Encoding.ASCII);
            return reader.ReadToEnd();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return null;}
    }

    private async Task RequestStop(Process process)
    {
        SaveConfirmed=false;
        string request=_saveRequest!, reply=_saveReply!;
        string nonce=Guid.NewGuid().ToString("N");
        SafeFile.Write(request,Encoding.ASCII.GetBytes("stop:"+nonce));
        try
        {
            var asked=Stopwatch.StartNew();
            var quiet=Stopwatch.StartNew();
            bool heard=false;
            while(true)
            {
                // The mod writes the reply and then stops the host, which can exit within one poll interval:
                // take the exit state first and read the reply afterwards, so a fast exit is not a missing reply.
                bool exited=process.HasExited;
                string? message=ReadReply();
                // also the answer to an earlier request, whose save took longer than we waited: none follows to this one
                if(message?.StartsWith("stopping:",StringComparison.Ordinal)==true)break;
                if(message=="failed:"+nonce)throw new IOException(Loc.T("saveNotConfirmed"));
                // an answer that is there but cannot be read yet is tried again
                if(exited && (message!=null || !File.Exists(reply)))throw new IOException(Loc.T("saveNotConfirmed"));
                if(File.Exists(_savingSign)){heard=true;quiet.Restart();}
                // a server that has reacted or ended is never offered to be ended by force
                if(asked.Elapsed>SaveLimit || (heard || exited) && quiet.Elapsed>SilenceLimit)throw new IOException(Loc.T("saveNotConfirmed"));
                if(quiet.Elapsed>SilenceLimit)throw new ServerSilentException(Loc.T("saveNotConfirmed"));
                await Task.Delay(150);
            }
            WriteLog("[SPT AUTH] SPT SaveAsync completed; server confirmed and is shutting down.");
        }
        // the reply stays: it may arrive after the last look at it, and a stopping server answers no second request
        finally{Delete(request);}
    }

    /// <summary>What the stopping server is waiting for, from its last lines; null when the mod did not say.</summary>
    private string? ShutdownWaits()
    {
        const string mark=SptAuth.Shared.ConsoleChannel.Prefix+SptAuth.Shared.ConsoleChannel.ShutdownWaits;
        lock(_tail)return _tail.LastOrDefault(l=>l.StartsWith(mark,StringComparison.Ordinal))?[mark.Length..];
    }

    private void ClearSaveFiles()
    {
        Delete(_saveRequest);
        Delete(_saveReply);
    }

    private static void Delete(string? path)
    {
        if(path==null)return;
        try{File.Delete(path);}
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }

    private void EndSaveChannel()
    {
        ClearSaveFiles();
        Delete(_savingSign);
        _saveRequest=_saveReply=_savingSign=null;
        _stopping=false;
    }
}
