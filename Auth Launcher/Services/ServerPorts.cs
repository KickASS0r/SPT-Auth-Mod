using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SptAuth.Services;

internal static class ServerPorts
{
    /// <summary>Fika replaces the address and port of SPT with its own, each of them only where it is set.</summary>
    internal static void VerifyConfiguration(string executable,string address)
    {
        string runtime=Path.GetDirectoryName(executable)!;
        var uri=new Uri("https://"+address);
        bool port=false,ip=false;
        Check(Path.Combine(runtime,"user","mods","fika-server","assets","configs","fika.jsonc"),"server","SPT","http");
        Check(Path.Combine(runtime,"SPT_Data","configs","http.json"));

        void Check(string config,params string[] path)
        {
            if(port&&ip || !File.Exists(config))return;
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(config),new JsonDocumentOptions
                    {CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
                var http=doc.RootElement;
                foreach(var name in path)
                {
                    if(http.ValueKind!=JsonValueKind.Object || !http.TryGetProperty(name,out var child))return;
                    http=child;
                }
                if(http.ValueKind!=JsonValueKind.Object)return;
                if(!port && http.TryGetProperty("port",out var p) && p.ValueKind==JsonValueKind.Number && p.TryGetInt32(out int configured))
                {
                    port=true;
                    if(configured!=uri.Port)throw new IOException(Loc.F("serverPortMismatch",uri.Port,configured,config));
                }
                if(!ip && http.TryGetProperty("ip",out var i) && i.ValueKind==JsonValueKind.String)
                {
                    ip=true;
                    if(IPAddress.TryParse(i.GetString(),out var bound) && !BindsAddress(bound,uri.DnsSafeHost))
                        throw new IOException(Loc.F("serverAddressMismatch",address,bound,config));
                }
            }
            catch(JsonException ex){throw new IOException(Loc.F("serverConfigUnreadable",config),ex);}
        }
    }

    private static bool BindsAddress(IPAddress local,string host)
    {
        if(IPAddress.Any.Equals(local)||IPAddress.IPv6Any.Equals(local))return true;
        if(host.Equals("localhost",StringComparison.OrdinalIgnoreCase))return IPAddress.IsLoopback(local);
        if(!IPAddress.TryParse(host.Trim('[',']'),out var expected))return true;
        return local.Equals(expected) || (local.IsIPv4MappedToIPv6 && local.MapToIPv4().Equals(expected));
    }

    internal static void VerifyOwner(string address,string expectedExecutable)
    {
        if(!OperatingSystem.IsWindows())return;
        var uri=new Uri("https://"+address);
        foreach(var pid in Listeners(AddressFamily.InterNetwork,uri).Concat(Listeners(AddressFamily.InterNetworkV6,uri)).Distinct())
        {
            string owner;
            try
            {
                using var process=Process.GetProcessById(pid);
                if(process.HasExited)continue;
                owner=process.MainModule?.FileName??$"PID {pid}";
            }
            catch(ArgumentException){continue;}
            catch(Exception e) when(e is Win32Exception or InvalidOperationException or NotSupportedException){owner=$"PID {pid}";}
            if(!owner.Equals(expectedExecutable,StringComparison.OrdinalIgnoreCase))
                throw new IOException(Loc.F("serverPortOccupied",uri.Port,owner,expectedExecutable));
        }
    }

    private static List<int> Listeners(AddressFamily family,Uri endpoint)
    {
        int size=0;
        const int tableClass=3; // TCP_TABLE_OWNER_PID_LISTENER
        if(GetExtendedTcpTable(IntPtr.Zero,ref size,false,(int)family,tableClass,0)!=122 || size<=0)return [];
        for(int attempt=0;attempt<3;attempt++)
        {
            IntPtr table=Marshal.AllocHGlobal(size);
            try
            {
                uint result=GetExtendedTcpTable(table,ref size,false,(int)family,tableClass,0);
                if(result==122)continue;
                if(result!=0)return [];
                bool ipv6=family==AddressFamily.InterNetworkV6;
                int rowSize=ipv6?56:24;
                int addressOffset=ipv6?0:4;
                int portOffset=ipv6?20:8;
                var clients=new List<int>();
                for(int i=0,count=Marshal.ReadInt32(table);i<count;i++)
                {
                    var row=IntPtr.Add(table,4+i*rowSize);
                    int port=(Marshal.ReadByte(row,portOffset)<<8)|Marshal.ReadByte(row,portOffset+1);
                    if(port!=endpoint.Port)continue;
                    var ip=new byte[ipv6?16:4];
                    Marshal.Copy(IntPtr.Add(row,addressOffset),ip,0,ip.Length);
                    if(BindsAddress(new IPAddress(ip),endpoint.DnsSafeHost))
                        clients.Add(Marshal.ReadInt32(row,ipv6?52:20));
                }
                return clients;
            }
            finally{Marshal.FreeHGlobal(table);}
        }
        return [];
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool ordered,int family,int tableClass,uint reserved);
}
