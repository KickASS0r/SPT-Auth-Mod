using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace SptAuth;

/// <summary>Сервер из списка (например, сервер кента для Fika).</summary>
public sealed class ServerEntry
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
}

/// <summary>Строка в меню выбора сервера.</summary>
public sealed class ServerChoice
{
    public string Title { get; init; } = "";
    public string Address { get; init; } = "";
    public bool IsLocal { get; init; }
    public bool CanDelete => !IsLocal;
}

/// <summary>Адрес этого ПК для окна хостинга.</summary>
public sealed class HostAddress
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

public static class Net
{
    /// <summary>Хост из «host:port» или «[ipv6]:port».</summary>
    public static string HostOf(string address)
    {
        if (address.StartsWith('['))
        {
            var end = address.IndexOf(']');
            return end > 0 ? address[1..end] : address;
        }
        var colon = address.LastIndexOf(':');
        return colon > 0 ? address[..colon] : address;
    }

    public static string PortOf(string address)
    {
        var colon = address.LastIndexOf(':');
        return colon > 0 && colon < address.Length - 1 && !address.EndsWith(']') ? address[(colon + 1)..] : "6969";
    }

    /// <summary>Адрес указывает на этот ПК — значит, сервер можно поднять самим.</summary>
    public static bool Loopback(string address)
    {
        var host=HostOf(address);
        return host.Equals("localhost",StringComparison.OrdinalIgnoreCase) ||
              IPAddress.TryParse(host,out var ip) && IPAddress.IsLoopback(ip);
    }
    public static bool IsThisPc(string address)
    {
        var host = HostOf(address);
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false; // доменное имя — считаем чужим
        if (IPAddress.IsLoopback(ip)) return true;
        return LocalAddresses().Any(a => a.Ip == ip.ToString());
    }

    /// <summary>IPv4-адреса этого ПК (локальная сеть, Radmin, ZeroTier и т.п.).</summary>
    public static List<(string Interface, string Ip)> LocalAddresses()
    {
        var result = new List<(string, string)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.")) continue; // «нет сети» в Windows
                    result.Add((nic.Name, ip));
                }
            }
        }
        catch
        {
            // нет доступа к сетевым интерфейсам — вернём что есть
        }
        return result;
    }
}

/// <summary>Состояние хостинга: установлена ли Fika и открыт ли сервер для подключений извне.</summary>
public sealed class HostingInfo
{
    public bool FikaInstalled { get; init; }
    public bool FikaConfigMissing { get; init; }
    public string? ConfigPath { get; init; }
    public string? Ip { get; init; }
    public bool IsOpen => Ip == "0.0.0.0";
}

public static class Hosting
{
    /// <summary>Fika перекрывает сетевые настройки SPT своими (fika.jsonc), поэтому правим её конфиг, если он есть.</summary>
    public static HostingInfo Read(Settings settings)
    {
        var runtime = Path.GetDirectoryName(settings.ResolveServerExe()) ?? Settings.BaseDir;
        var mods = Path.Combine(runtime, "user", "mods");
        var fikaInstalled =
            (Directory.Exists(mods) && Directory.EnumerateDirectories(mods)
                .Any(d => Path.GetFileName(d).Contains("fika", StringComparison.OrdinalIgnoreCase)))
            || Directory.Exists(Path.Combine(settings.ResolveGamePath(), "BepInEx", "plugins", "Fika"));

        string? fikaConfig = null;
        if (Directory.Exists(mods))
        {
            try
            {
                fikaConfig = Directory.EnumerateFiles(mods, "fika.jsonc", SearchOption.AllDirectories).FirstOrDefault();
            }
            catch { /* нет доступа к какой-то папке мода */ }
        }

        
        var path = fikaConfig;

        string? ip = null;
        if (path is not null)
        {
            try
            {
                var text = File.ReadAllText(path);
                using var d=System.Text.Json.JsonDocument.Parse(text,new System.Text.Json.JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=System.Text.Json.JsonCommentHandling.Skip});
                var root=d.RootElement;
                // current Fika: server.SPT.http, old versions: http
                var http=root.TryGetProperty("server",out var server) && server.TryGetProperty("SPT",out var spt)
                    && spt.TryGetProperty("http",out var nested)?nested:root.GetProperty("http");
                ip=http.GetProperty("ip").GetString();
            }
            catch { /* конфиг не читается — покажем как «неизвестно» */ }
        }

        return new HostingInfo
        {
            FikaInstalled = fikaInstalled,
            FikaConfigMissing = fikaInstalled && fikaConfig is null,
            ConfigPath = path,
            Ip = ip,
        };
    }

    // Preserve JSONC comments, order and formatting. Only touch the two HTTP keys.
    public static void Change(string configPath, bool open)
    {
        if(!Path.GetFileName(configPath).Equals("fika.jsonc",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Message("Fika configuration required."));
        var bytes=File.ReadAllBytes(configPath);
        var start=bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble)?3:0;
        var json = new System.Text.Json.Utf8JsonReader(bytes.AsSpan(start), new System.Text.Json.JsonReaderOptions {
            CommentHandling=System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas=true });
        var ranges = new Dictionary<string,(int Start,int End)>();
        // names of the objects around the current token; "" for an object without a name
        var path=new List<string>(); var name=""; string? found=null;
        while(json.Read())
        {
            switch(json.TokenType)
            {
                case System.Text.Json.JsonTokenType.PropertyName:
                    name=json.GetString()!;
                    continue;
                case System.Text.Json.JsonTokenType.StartObject or System.Text.Json.JsonTokenType.StartArray:
                    path.Add(name);
                    break;
                case System.Text.Json.JsonTokenType.EndObject or System.Text.Json.JsonTokenType.EndArray:
                    path.RemoveAt(path.Count-1);
                    break;
                default:
                    var place=string.Join('/',path);
                    // current Fika: server.SPT.http, old versions: http
                    if((place is "/server/SPT/http" or "/http") && (name is "ip" or "backendIp"))
                    {
                        if(json.TokenType!=System.Text.Json.JsonTokenType.String || (found??=place)!=place) throw new InvalidDataException(place+"/"+name);
                        ranges.Add(name,(start+(int)json.TokenStartIndex,start+(int)json.BytesConsumed));
                    }
                    break;
            }
            name="";
        }
        if(ranges.Count!=2) throw new InvalidDataException("Fika · server.SPT.http.ip / backendIp");
        var result=bytes;
        foreach(var pair in ranges.Values.OrderByDescending(x=>x.Start))
            result=[..result[..pair.Start],..System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(open?"0.0.0.0":"127.0.0.1"),..result[pair.End..]];
        if(!File.ReadAllBytes(configPath).AsSpan().SequenceEqual(bytes)) throw new IOException(Loc.Message("File changed."));
        Services.SafeFile.Write(configPath,result,configPath+"."+DateTime.UtcNow.Ticks+".bak");
    }
}
