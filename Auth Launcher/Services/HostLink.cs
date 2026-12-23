using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace SptAuth.Services;

/// <summary>
/// Lets the launcher ask the SPT AUTH Host of the same server folder to stop its server for a moment. One line per
/// message over a named pipe that only the same Windows user can open. "stop" is answered with "stopped", "raid"
/// (somebody is in a raid), "foreign" (another program runs the server), "busy" or "failed"; after "stopped" the host starts the server again on "start", or as soon
/// as the connection ends, so a launcher that crashes never leaves the server off.
/// </summary>
public sealed class HostLink : IDisposable
{
    readonly NamedPipeClientStream _pipe;
    readonly StreamReader _reader;
    readonly StreamWriter _writer;

    HostLink(NamedPipeClientStream pipe)
    {
        _pipe=pipe;
        _reader=new(pipe,Encoding.ASCII,false,256,leaveOpen:true);
        _writer=new(pipe,Encoding.ASCII,256,leaveOpen:true){AutoFlush=true,NewLine="\n"};
    }

    public static string PipeName(string serverExe)=>
        "SPT.Auth.Host."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(serverExe).ToLowerInvariant())))[..32];

    /// <summary>null: no host with this function runs for the server.</summary>
    public static async Task<HostLink?> ConnectAsync(string serverExe)
    {
        var pipe=new NamedPipeClientStream(".",PipeName(serverExe),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await pipe.ConnectAsync(timeout.Token);
            return new(pipe);
        }
        catch(Exception ex) when(ex is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            return null;
        }
    }

    /// <summary>Sends one word and waits for the answer; "failed" when the host is gone or does not answer in time.</summary>
    public async Task<string> AskAsync(string word,TimeSpan limit)
    {
        try
        {
            using var timeout=new CancellationTokenSource(limit);
            await _writer.WriteLineAsync(word.AsMemory(),timeout.Token);
            return await _reader.ReadLineAsync(timeout.Token)??"failed";
        }
        catch(Exception ex) when(ex is OperationCanceledException or IOException or ObjectDisposedException){return "failed";}
    }

    public void Dispose()=>_pipe.Dispose();
}
