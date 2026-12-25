using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Shared;

/// <summary>
/// What an invitation carries: where the server is, how to recognise it, and a one-time code. With a username the code
/// is a setup code for that existing profile, without one it allows creating a new profile.
/// </summary>
internal sealed record Invitation(string Server, string Address, string? Fingerprint, string Code, DateTime ExpiresUtc, string? Username);

/// <summary>
/// The one-line text a server owner sends to a player: "SPTAUTH1:" and base64url JSON. Written by the Authenticator, read
/// by the launcher. Everything in it may come from a stranger, so every field is checked before use.
/// Shared source file, linked into each project.
/// </summary>
internal static partial class InviteText
{
    public const string Prefix = "SPTAUTH1:";
    private const string Family = "SPTAUTH";
    public const int MaxLength = 2048;
    public const int MaxServerName = 60;

    public static string Write(Invitation invite)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["n"] = invite.Server,
            ["a"] = invite.Address,
            ["f"] = invite.Fingerprint,
            ["c"] = invite.Code,
            ["e"] = new DateTimeOffset(DateTime.SpecifyKind(invite.ExpiresUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            ["u"] = invite.Username,
        });
        return Prefix + Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// The invitation, or null and the reason: "invalid" (not an invitation, damaged) or "version" (made by a newer version).
    /// Line breaks and blanks that a chat program added are ignored. An expired one is returned; the caller decides.
    /// </summary>
    public static Invitation? Read(string? text, out string? error)
    {
        error = "invalid";
        if (text is null || text.Length > MaxLength * 2)
        {
            return null;
        }
        string line = new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (line.Length > MaxLength || !line.StartsWith(Family, StringComparison.Ordinal))
        {
            return null;
        }
        if (!line.StartsWith(Prefix, StringComparison.Ordinal))
        {
            if (OtherVersion().IsMatch(line)) error = "version";
            return null;
        }
        try
        {
            string body = line[Prefix.Length..];
            if (!Base64Url().IsMatch(body))
            {
                return null;
            }
            body = body.Replace('-', '+').Replace('_', '/');
            using var document = JsonDocument.Parse(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '=')), new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Str(root, "a") is not { } written || !GoodAddress(written) || Canonical(written) is not { } address
                || Str(root, "c") is not { } code || !CodePattern().IsMatch(code)
                || !root.TryGetProperty("e", out var e) || e.ValueKind != JsonValueKind.Number || !e.TryGetInt64(out long seconds)
                || seconds is < 0 or > 253402300799)
            {
                return null;
            }
            string? fingerprint = Str(root, "f");
            string? username = Str(root, "u");
            // a field that is there but wrong must not count as missing: without a fingerprint the player is asked less
            if ((fingerprint is null && Present(root, "f")) || (username is null && Present(root, "u"))
                || (fingerprint is not null && !FingerprintPattern().IsMatch(fingerprint))
                || (username is not null && !GoodUsername(username)))
            {
                return null;
            }
            string name = ConsoleChannel.Clean(Str(root, "n") ?? "").Trim();
            if (name.Length > MaxServerName) name = name[..MaxServerName];
            error = null;
            return new Invitation(name, address, fingerprint, code, DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime, username);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>"host:port", "1.2.3.4:port" or "[ipv6]:port", nothing else.</summary>
    public static bool GoodAddress(string address)
    {
        int colon = address.LastIndexOf(':');
        if (address.Length > 260 || colon < 1 || !ushort.TryParse(address[(colon + 1)..], System.Globalization.NumberStyles.None, null, out var port) || port == 0)
        {
            return false;
        }
        string host = address[..colon];
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            return System.Net.IPAddress.TryParse(host[1..^1], out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && ip.ScopeId == 0;
        }
        return HostPattern().IsMatch(host) && Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4;
    }

    /// <summary>Adds the default port and drops "https://"; null when the result is no address.</summary>
    public static string? NormalizeAddress(string? address)
    {
        string a = (address ?? "").Trim();
        if (a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) a = a[8..];
        a = a.TrimEnd('/').ToLowerInvariant();
        bool hasPort = a.StartsWith('[') ? a.Contains("]:") : a.Contains(':');
        if (!hasPort) a += ":6969";
        return GoodAddress(a) ? Canonical(a) : null;
    }

    /// <summary>One spelling for one server ("192.168.1.020", "[0::1]"), so an address is recognised as known.</summary>
    private static string? Canonical(string address)
    {
        if (!Uri.TryCreate("https://" + address, UriKind.Absolute, out var uri)) return null;
        string text = uri.Host.ToLowerInvariant() + ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return GoodAddress(text) ? text : null;
    }

    public static bool GoodUsername(string username) => UsernamePattern().IsMatch(username);

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Present(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    [GeneratedRegex(@"\ASPTAUTH[0-9]{1,4}:")]
    private static partial Regex OtherVersion();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z")]
    private static partial Regex Base64Url();

    [GeneratedRegex(@"\A[A-Z2-9]{4}(-[A-Z2-9]{4}){3}\z")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"\A[0-9A-F]{64}\z")]
    private static partial Regex FingerprintPattern();

    [GeneratedRegex(@"\A[^\s\p{C}]{1,64}\z")]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"\A[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?\z")]
    private static partial Regex HostPattern();
}
