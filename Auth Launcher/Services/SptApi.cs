using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace SptAuth.Services;

/// <summary>
/// Клиент launcher-API сервера SPT 4.x/5.0. Повторяет протокол официального лаунчера:
/// https://адрес/launcher/v2/*, тела и ответы — JSON, сжатый zlib, самоподписанный сертификат.
/// With the Authenticator server mod it signs in at /authenticator/v1 and sends the session token as PHPSESSID.
/// </summary>
public sealed class SptApi : IDisposable
{
    private readonly HttpClient _http;
    // mod sync, downloads and passwords may take longer than the 10 s of _http
    private readonly HttpClient _long;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public string Address { get; }

    public string? PendingFingerprint {get;private set;}
    public SptApi(string address, Settings settings)
    {
        if (!Settings.GoodAddress(address)) throw new ArgumentException(Loc.Message("Invalid server address."));
        Address = address;
        bool loopback=Net.Loopback(address);
        string? expected=settings.TrustedServers.GetValueOrDefault(address);
        string certFile=Path.Combine(settings.Runtime,"user","certs","server.crt");
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                if(cert is null) return false;
                var digest=cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
                if (loopback && File.Exists(certFile))
                {
                    using var local=System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(File.ReadAllText(certFile));
                    return digest==local.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
                }
                if (expected is null && errors==System.Net.Security.SslPolicyErrors.None) return true;
                if (digest==expected) return true;
                PendingFingerprint=digest;
                return false;
            },
            UseCookies = false,
            // сервер локальный: системный прокси/VPN тут только мешает
            // (иначе запрос к 127.0.0.1 может улететь в прокси и не вернуться)
            UseProxy = false,
        };
        _http = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://" + address),
            Timeout = TimeSpan.FromSeconds(10),
        };
        _handler = handler;
        _long = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://" + address),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>Почему последний ping не удался — показываем в окне ошибки, чтобы было видно причину.</summary>
    public string? LastPingError { get; private set; }

    public async Task<bool> PingAsync()
    {
        try
        {
            using var timeout=new CancellationTokenSource(_http.Timeout);
            using var resp = await _http.GetAsync("/launcher/v2/ping",HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            if (!resp.IsSuccessStatusCode)
            {
                LastPingError = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                return false;
            }

            var r = Deserialize<SptResponse<string>>(await ReadBodyAsync(resp.Content,timeout.Token),timeout.Token);
            if (r.Response == "Pong!")
            {
                LastPingError = null;
                return true;
            }

            LastPingError = $"unexpected answer: {r.Response}";
            return false;
        }
        catch (TaskCanceledException)
        {
            LastPingError = Loc.T("pingTimeout");
            return false;
        }
        catch (Exception ex)
        {
            // самая глубокая причина обычно самая понятная: «connection refused», ошибка TLS и т.п.
            var inner = ex;
            while (inner.InnerException is not null) inner = inner.InnerException;
            LastPingError = inner == ex
                ? $"{ex.GetType().Name}: {ex.Message}"
                : $"{ex.GetType().Name}: {ex.Message} → {inner.GetType().Name}: {inner.Message}";
            return false;
        }
    }

    // ---------------------------------------------------------------- Authenticator (server mod)

    /// <summary>Session token from the Authenticator server mod. Sent as PHPSESSID and used as -token for the game.</summary>
    public string? SessionToken { get; private set; }

    public void SetSession(string? token) =>
        SessionToken = token is not null && System.Text.RegularExpressions.Regex.IsMatch(token, @"\A[0-9a-f]{24}\z") ? token : null;

    /// <summary>True when the server runs the Authenticator mod (its API answers), false for a plain SPT server.</summary>
    public async Task<bool> DetectAuthenticatorAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthPrefix + "session");
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (resp.StatusCode is not (System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.Unauthorized)) return false;
        try
        {
            using var doc = JsonDocument.Parse(Zlib.TryDecompress(await ReadBodyAsync(resp.Content, timeout.Token), timeout.Token));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("ok", out _);
        }
        catch (JsonException) { return false; }
    }

    public Task<AuthReply> AuthSessionAsync() => AuthAsync(HttpMethod.Get, "session", null);
    public Task<AuthReply> AuthLoginAsync(string username, string password) => AuthAsync(HttpMethod.Post, "login", new { username, password });
    public Task<AuthReply> AuthSetupAsync(string username, string setupCode, string newPassword) => AuthAsync(HttpMethod.Post, "setup", new { username, setupCode, newPassword });
    /// <summary>Asks the server for a setup code; the code goes to the server operator, never to this launcher.</summary>
    public Task<AuthReply> AuthForgotAsync(string username) => AuthAsync(HttpMethod.Post, "forgot", new { username });
    public Task<AuthReply> AuthRegisterAsync(string username, string password, string edition, string? invitation = null) => AuthAsync(HttpMethod.Post, "register",
        invitation is null ? new { username, password, edition } : new { username, password, edition, invitation });
    public Task<AuthReply> AuthPasswordAsync(string currentPassword, string newPassword) => AuthAsync(HttpMethod.Post, "password", new { currentPassword, newPassword });
    public Task<AuthReply> AuthRemoveAsync(string password) => AuthAsync(HttpMethod.Post, "remove", new { password });
    public Task<AuthReply> AuthWipeAsync(string password, string edition) => AuthAsync(HttpMethod.Post, "wipe", new { password, edition });

    public async Task AuthLogoutAsync()
    {
        try { if (SessionToken is not null) await AuthAsync(HttpMethod.Post, "logout", new { }); }
        finally { SessionToken = null; }
    }

    private readonly SemaphoreSlim _presence = new(1, 1);
    private bool _presenceOver;

    /// <summary>
    /// Tells the server that this launcher is open or that it closes, so the player list is right. Failures do not matter:
    /// the server forgets a silent launcher by itself, and one without this route answers 404 and is not asked again.
    /// </summary>
    public async Task ReportPresenceAsync(bool open)
    {
        if (SessionToken is null || _presenceOver) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(open ? 8 : 2));
        bool entered = false;
        try
        {
            // one after the other: a late "open" must not follow the "closed"
            await _presence.WaitAsync(timeout.Token);
            entered = true;
            if (_presenceOver) return;
            if (!open) _presenceOver = true;
            using var request = new HttpRequestMessage(HttpMethod.Post, AuthPrefix + "presence")
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { open })) { Headers = { ContentType = new("application/json") } },
            };
            AddSession(request);
            using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) _presenceOver = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { if (entered) _presence.Release(); }
    }

    /// <summary>Whether the server takes profile uploads, and what became of the last one.</summary>
    public Task<AuthReply> UploadStateAsync() => AuthAsync(HttpMethod.Get, "upload", null);

    /// <summary>The own profile file from the server, or the refusal.</summary>
    public async Task<(byte[]? Data, AuthReply? Refusal)> DownloadProfileAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthPrefix + "profile");
        AddSession(request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var resp = await _long.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var body = Zlib.TryDecompress(await ReadBodyAsync(resp.Content, timeout.Token), timeout.Token);
        if (!resp.IsSuccessStatusCode) return (null, Reply(body, resp));
        using (JsonDocument.Parse(body)) { } // never store a half or foreign answer as a profile
        return (body, null);
    }

    public async Task<AuthReply> UploadProfileAsync(byte[] profile)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AuthPrefix + "upload")
        {
            Content = new ByteArrayContent(profile) { Headers = { ContentType = new("application/json") } },
        };
        AddSession(request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var resp = await _long.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        return Reply(Zlib.TryDecompress(await ReadBodyAsync(resp.Content, timeout.Token), timeout.Token), resp);
    }

    /// <summary>
    /// Names the own server mods after an upload, so that the owner sees which are missing there. Failures do not matter:
    /// a server before 1.13.0 does not know the route.
    /// </summary>
    public async Task SendUploadModsAsync(List<ProfileMods.Entry> mods)
    {
        if (mods.Count == 0) return;
        try { await AuthAsync(HttpMethod.Post, "uploadmods", new { mods }); }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException or JsonException or InvalidDataException) { }
    }

    private static AuthReply Reply(byte[] body, HttpResponseMessage resp)
    {
        AuthReply? reply = null;
        try { reply = JsonSerializer.Deserialize<AuthReply>(body, Json); }
        catch (JsonException) { }
        reply ??= new AuthReply { Ok = false, Error = "http_" + (int)resp.StatusCode };
        reply.Status = (int)resp.StatusCode;
        return reply;
    }

    private const string AuthPrefix = "/authenticator/v1/";

    private async Task<AuthReply> AuthAsync(HttpMethod method, string action, object? body)
    {
        using var request = new HttpRequestMessage(method, AuthPrefix + action);
        if (body is not null)
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)) { Headers = { ContentType = new("application/json") } };
        AddSession(request);
        // passwords: Argon2 on the server takes a moment, and it lets a request wait up to 15 s for its turn
        using var timeout = new CancellationTokenSource(method == HttpMethod.Get || action == "logout" ? _http.Timeout : TimeSpan.FromSeconds(30));
        try
        {
            using var resp = await _long.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var reply = Reply(Zlib.TryDecompress(await ReadBodyAsync(resp.Content, timeout.Token), timeout.Token), resp);
            if (reply.Ok && reply.Token is not null) SetSession(reply.Token);
            else if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized && action is "session") SessionToken = null;
            return reply;
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(Loc.Message("The server did not answer in time. Please try again."), ex);
        }
    }

    private void AddSession(HttpRequestMessage request)
    {
        if (SessionToken is not null) request.Headers.Add("Cookie", "PHPSESSID=" + SessionToken);
    }

    // ---------------------------------------------------------------- launcher API

    public async Task<string?> GetVersionAsync() =>
        (await GetAsync<SptResponse<string>>("/launcher/v2/version")).Response;

    public async Task<List<MiniProfile>> GetProfilesAsync() =>
        (await GetAsync<SptResponse<List<MiniProfile>>>("/launcher/v2/profiles")).Response ?? [];

    /// <summary>Издания профиля: имя → описание.</summary>
    public async Task<Dictionary<string, string>> GetEditionsAsync() =>
        (await GetAsync<SptResponse<Dictionary<string, string>>>("/launcher/v2/types")).Response ?? [];

    public async Task<bool> LoginAsync(string username) =>
        (await PutAsync<SptResponse<bool>>("/launcher/v2/login", new { username })).Response;

    public async Task<MiniProfile?> GetProfileAsync(string username) =>
        (await PutAsync<SptResponse<MiniProfile>>("/launcher/v2/profile", new { username })).Response;

    // SPT 4.1.6 and 5.0 return Profiles as part of each mutation, including rejected requests.
    public Task<SptProfilesChangedResponse> RegisterAsync(string username, string edition) =>
        PutAsync<SptProfilesChangedResponse>("/launcher/v2/register", new { username, edition });

    public async Task<SptProfilesChangedResponse> ChangeProfileAsync(MiniProfile target,bool wipe)
    {
        if (!Net.Loopback(Address)) throw new InvalidOperationException(Loc.Message("Local only"));
        var p=await GetProfileAsync(target.Username);
        if (p is null || p.Username!=target.Username || p.ProfileId!=target.ProfileId || p.Edition!=target.Edition)
            throw new InvalidOperationException(Loc.Message("Profile changed. Refresh."));
        return wipe
            ? await PutAsync<SptProfilesChangedResponse>("/launcher/v2/wipe",new { username=p.Username,edition=p.Edition })
            : await PutAsync<SptProfilesChangedResponse>("/launcher/v2/remove",new { username=p.Username });
    }

    public Task<List<BundleManifestItem>> GetBundlesAsync() => GetAsync<List<BundleManifestItem>>("/singleplayer/bundles");

    // ---------------------------------------------------------------- mod sync (SptAuth.Server 1.5.0+)

    private readonly HttpClientHandler _handler;

    /// <summary>The server's mod list for this client kind; null when the server offers no mod sync.</summary>
    public async Task<SptAuth.Sync.SyncManifest?> GetSyncManifestAsync(string profile, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3)); // the first request after a server start hashes every file
        using var request = new HttpRequestMessage(HttpMethod.Get, "/sptauth/sync/manifest?profile=" + Uri.EscapeDataString(profile));
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        AddSession(request);
        using var resp = await _long.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException(Loc.Choice("Сессия истекла. Войди снова.", "Session expired. Sign in again."));
        resp.EnsureSuccessStatusCode();
        await using var body = await resp.Content.ReadAsStreamAsync(timeout.Token);
        Stream stream = resp.Content.Headers.ContentEncoding.Contains("gzip") ? new GZipStream(body, CompressionMode.Decompress) : body;
        await using (stream)
        {
            // counted after unpacking: a small answer can hold a huge text
            var manifest = JsonSerializer.Deserialize<SptAuth.Sync.SyncManifest>(await ReadLimitedAsync(stream, ManifestLimit, timeout.Token), Json);
            if (manifest is null) return null;
            if (manifest.Files is null || manifest.Paths is null || manifest.Keep is null || manifest.Remove is null
                || manifest.Files.Any(f => f?.Path is null || f.Hash is null)) throw new InvalidDataException(Loc.Message("Empty server response."));
            if (manifest.Files.Count > 100_000 || manifest.Paths.Count > 100 || manifest.Keep.Count + manifest.Remove.Count > 2000)
                throw new InvalidDataException(Loc.T("responseTooLarge"));
            return manifest;
        }
    }

    /// <summary>Streams one file of the manifest into sink, chunk by chunk.</summary>
    public Task DownloadSyncFileAsync(string profile, string path, Func<ReadOnlyMemory<byte>, ValueTask> sink, CancellationToken token) =>
        DownloadAsync("/sptauth/sync/file?profile=" + Uri.EscapeDataString(profile) + "&path=" + Uri.EscapeDataString(path), sink, token);

    /// <summary>Streams one bundle of /singleplayer/bundles into sink; served by SPT itself.</summary>
    public Task DownloadBundleAsync(string name, Func<ReadOnlyMemory<byte>, ValueTask> sink, CancellationToken token) =>
        DownloadAsync("/files/bundle/" + string.Join('/', name.Split('/').Select(Uri.EscapeDataString)), sink, token);

    private async Task DownloadAsync(string url, Func<ReadOnlyMemory<byte>, ValueTask> sink, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddSession(request);
        using var resp = await _long.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        resp.EnsureSuccessStatusCode();
        await using var body = await resp.Content.ReadAsStreamAsync(token);
        var buffer = new byte[1 << 16];
        while (true)
        {
            // a stalled connection must not hang the launcher forever
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            int read = await body.ReadAsync(buffer, idle.Token);
            if (read == 0) break;
            await sink(buffer.AsMemory(0, read));
        }
    }

    /// <summary>Tells the server (and SPT AUTH Host) what this client does; failures do not matter.</summary>
    public async Task ReportSyncAsync(string state, int files = 0, long bytes = 0)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/sptauth/sync/report")
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { state, files, bytes })) { Headers = { ContentType = new("application/json") } },
            };
            AddSession(request);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var _ = await _http.SendAsync(request, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
    }

    private async Task<T> GetAsync<T>(string url)
    {
        using var timeout=new CancellationTokenSource(_http.Timeout);
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        AddSession(request);
        using var resp=await _http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        resp.EnsureSuccessStatusCode();
        return Deserialize<T>(await ReadBodyAsync(resp.Content,timeout.Token),timeout.Token);
    }

    private async Task<T> PutAsync<T>(string url, object body)
    {
        var json=JsonSerializer.SerializeToUtf8Bytes(body);
        using var request=new HttpRequestMessage(HttpMethod.Put,url){Content=new ByteArrayContent(Zlib.Compress(json))};
        AddSession(request);
        using var timeout=new CancellationTokenSource(_http.Timeout);
        using var resp=await _http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        resp.EnsureSuccessStatusCode();
        return Deserialize<T>(await ReadBodyAsync(resp.Content,timeout.Token),timeout.Token);
    }

    private const int WireLimit=32*1024*1024;
    private const int ExpandedLimit=64*1024*1024;

    private static async Task<byte[]> ReadBodyAsync(HttpContent content,CancellationToken token)
    {
        if(content.Headers.ContentLength>WireLimit)throw new InvalidDataException(Loc.T("responseTooLarge"));
        await using var stream=await content.ReadAsStreamAsync(token);
        return await ReadLimitedAsync(stream,WireLimit,token);
    }

    private const int ManifestLimit = 32 * 1024 * 1024;

    private static async Task<byte[]> ReadLimitedAsync(Stream stream,long limit,CancellationToken token)
    {
        using var output=new MemoryStream();
        var buffer=new byte[64*1024];
        int count;
        while((count=await stream.ReadAsync(buffer,token))!=0)
        {
            if(output.Length+count>limit)throw new InvalidDataException(Loc.T("responseTooLarge"));
            output.Write(buffer,0,count);
        }
        return output.ToArray();
    }

    private static T Deserialize<T>(byte[] bytes,CancellationToken token) =>
        JsonSerializer.Deserialize<T>(Zlib.TryDecompress(bytes,token),Json)
        ?? throw new InvalidDataException(Loc.Message("Empty server response."));

    public void Dispose() { _http.Dispose(); _long.Dispose(); _handler.Dispose(); }

    private static class Zlib
    {
        public static byte[] Compress(byte[] data)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                z.Write(data);
            return ms.ToArray();
        }

        /// <summary>Распаковывает zlib; если это не zlib — возвращает как есть.</summary>
        public static byte[] TryDecompress(byte[] data,CancellationToken token)
        {
            // The SPT API accepts both uncompressed JSON and RFC 1950 responses.
            if(data.Length<2 || (data[0]&15)!=8 || (((data[0]<<8)|data[1])%31)!=0)return data;
            using var input=new MemoryStream(data);
            using var z=new ZLibStream(input,CompressionMode.Decompress);
            using var output=new MemoryStream();
            var buffer=new byte[64*1024];
            int count;
            while((count=z.Read(buffer,0,buffer.Length))!=0)
            {
                token.ThrowIfCancellationRequested();
                if(output.Length+count>ExpandedLimit)throw new InvalidDataException(Loc.T("responseTooLarge"));
                output.Write(buffer,0,count);
            }
            return output.ToArray();
        }
    }
}
