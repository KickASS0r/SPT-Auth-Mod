using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Authenticator;

internal static class Http
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static IPAddress? ClientIp(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        return ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip;
    }

    /// <summary>Address for counting attempts: an IPv6 host can pick any address of its /64 network, so the network counts.</summary>
    public static string RateKey(IPAddress ip)
    {
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6 || ip.IsIPv6LinkLocal || IPAddress.IsLoopback(ip))
        {
            return ip.ToString();
        }
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>Text from a client for the server log: one line, no control characters, not endless.</summary>
    public static string ForLog(string? text, int max = 120)
    {
        string clean = SptAuth.Shared.ConsoleChannel.Clean(text ?? "");
        return clean.Length <= max ? clean : clean[..max] + "…";
    }

    /// <summary>Reads a small plain JSON body; null when missing, too large or not a JSON object.</summary>
    public static async Task<JsonElement?> ReadJsonAsync(HttpContext context, int maxBytes, CancellationToken cancellationToken)
    {
        if (await ReadBytesAsync(context, maxBytes, cancellationToken) is not { } bytes)
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The request body, or null when it is larger than maxBytes.</summary>
    public static async Task<byte[]?> ReadBytesAsync(HttpContext context, int maxBytes, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength is > 0 and var length && length > maxBytes)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
            {
                return null;
            }
        }
        return buffer.ToArray();
    }

    public static string? Str(JsonElement body, string name)
    {
        return body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    public static async Task WriteJsonAsync(HttpContext context, int status, object payload)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload, WebJson));
    }

    public static Task ErrorAsync(HttpContext context, int status, string error, int? retryAfterSeconds = null)
    {
        if (retryAfterSeconds is { } retry)
        {
            context.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return WriteJsonAsync(context, status, new { ok = false, error, retryAfterSeconds, err = status, errmsg = error });
    }

    /// <summary>Same wire format as the SPT server for launcher routes: zlib-compressed JSON.</summary>
    public static async Task WriteZlibJsonAsync(HttpContext context, string json)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(Encoding.UTF8.GetBytes(json));
        }
        await context.Response.Body.WriteAsync(output.ToArray());
    }
}
