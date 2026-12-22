using System.Diagnostics;
using System.Text;

namespace SptAuth.Services;

public sealed partial class ServerManager
{
    private string? _saveRequest;
    private string? _saveReply;
    public bool SaveConfirmed {get;private set;}

    private void PrepareSaveChannel(ProcessStartInfo start)
    {
        SaveConfirmed=false;
        string runtime=start.WorkingDirectory;
        if(!File.Exists(Path.Combine(runtime,"user","mods","SptAuth.Server","SptAuth.Server.dll")))return;
        string channel=Guid.NewGuid().ToString("N");
        string folder=Path.Combine(runtime,"user","SptAuthChannel");
        Directory.CreateDirectory(folder);
        _saveRequest=Path.Combine(folder,channel+".request");
        _saveReply=Path.Combine(folder,channel+".reply");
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
        SaveConfirmed=false;
        string request=_saveRequest!, reply=_saveReply!;
        string nonce=Guid.NewGuid().ToString("N");
        ClearSaveFiles();
        SafeFile.Write(request,Encoding.ASCII.GetBytes("stop:"+nonce));
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while(true)
            {
                // The mod writes the reply and then stops the host, which can exit within one poll interval:
                // take the exit state first and read the reply afterwards, so a fast exit is not a missing reply.
                bool exited=process.HasExited;
                if(File.Exists(reply))
                {
                    if(new FileInfo(reply).Length>64)throw new IOException(Loc.T("saveNotConfirmed"));
                    string message=await File.ReadAllTextAsync(reply,timeout.Token);
                    if(message=="stopping:"+nonce)break;
                    if(message=="failed:"+nonce)throw new IOException(Loc.T("saveNotConfirmed"));
                }
                if(exited)throw new IOException(Loc.T("saveNotConfirmed"));
                await Task.Delay(150,timeout.Token);
            }
            SaveConfirmed=true;
            WriteLog("[SPT AUTH] SPT SaveAsync completed; server confirmed and is shutting down.");
        }
        catch(OperationCanceledException ex){throw new IOException(Loc.T("saveNotConfirmed"),ex);}
        finally{ClearSaveFiles();}
        if(!await Task.Run(()=>process.WaitForExit(exitTimeoutMs)))
            throw new IOException(Loc.Message("Server did not stop within 10 seconds. Forced shutdown was cancelled to protect saved data."));
    }

    private void ClearSaveFiles()
    {
        foreach(string? path in new[]{_saveRequest,_saveReply})
        {
            if(path==null)continue;
            try{File.Delete(path);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }

    private void EndSaveChannel()
    {
        ClearSaveFiles();
        _saveRequest=_saveReply=null;
    }
}
