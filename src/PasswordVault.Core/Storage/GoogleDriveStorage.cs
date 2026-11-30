using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PasswordVault.Core.Storage;

/// <summary>
/// Stores the vault in Google Drive using the narrow "drive.file" scope: the app can only see files it created,
/// not the rest of the user's Drive. Auth: OAuth 2 loopback redirect + PKCE for a "Desktop app" OAuth client.
/// Revision = the file's Drive "version" number, checked right before each upload.
/// </summary>
public sealed class GoogleDriveStorage : IVaultStorage
{
    public const string Scope = "https://www.googleapis.com/auth/drive.file";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string Api = "https://www.googleapis.com/drive/v3/files";
    private const string UploadApi = "https://www.googleapis.com/upload/drive/v3/files";

    private readonly HttpClient _http;
    private readonly string _fileName;
    private readonly AccessTokenCache _tokens;
    private string? _fileId;

    public GoogleDriveStorage(string clientId, string clientSecret, string refreshToken, string fileName, HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _fileName = fileName.Trim();
        _tokens = new AccessTokenCache(ct => OAuthHttp.PostTokenAsync(_http, TokenUrl, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
        }, ct));
    }

    public string DisplayName => $"Google Drive {_fileName}";

    /// <summary>
    /// Full interactive sign-in: opens the browser, waits for the loopback redirect, returns a refresh token.
    /// (Google desktop OAuth clients have a "client secret" that is not actually secret; PKCE protects the flow.)
    /// </summary>
    public static async Task<string> AuthorizeAsync(string clientId, string clientSecret, Action<string> openBrowser,
        CancellationToken ct = default)
    {
        var pkce = PkcePair.Create();
        var state = PkcePair.Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        using var receiver = new LoopbackReceiver();
        openBrowser("https://accounts.google.com/o/oauth2/v2/auth" +
                    $"?client_id={Uri.EscapeDataString(clientId)}" +
                    $"&redirect_uri={Uri.EscapeDataString(receiver.RedirectUri)}" +
                    $"&response_type=code&scope={Uri.EscapeDataString(Scope)}" +
                    $"&code_challenge={pkce.Challenge}&code_challenge_method=S256" +
                    $"&access_type=offline&prompt=consent&state={state}");
        var code = await receiver.WaitForCodeAsync(state, ct);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var r = await OAuthHttp.PostTokenAsync(http, TokenUrl, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = receiver.RedirectUri,
            ["code_verifier"] = pkce.Verifier,
        }, ct);
        return r.RefreshToken ?? throw new StorageAuthException("Google did not return a refresh token.");
    }

    public async Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        var meta = await FindAsync(ct);
        if (meta is null) return null;
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{Api}/{meta.Id}?alt=media"), ct);
        await EnsureOk(resp, ct);
        return new RemoteBlob(await resp.Content.ReadAsByteArrayAsync(ct), meta.Version!);
    }

    public async Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default)
    {
        var meta = await FindAsync(ct);
        if (meta is null)
        {
            if (expectedRevision is not null) throw new StorageConflictException("The vault was deleted from Google Drive.");
            return await CreateAsync(data, ct);
        }
        // Drive v3 has no conditional write, so check the version immediately before writing.
        if (meta.Version != expectedRevision) throw new StorageConflictException();

        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Patch,
            $"{UploadApi}/{meta.Id}?uploadType=media&fields=id,version")
        { Content = Octets(data) }, ct);
        await EnsureOk(resp, ct);
        var updated = await resp.Content.ReadFromJsonAsync<DriveFile>(ct);
        return updated?.Version ?? throw new StorageException("Google Drive did not return a version.");
    }

    private async Task<string> CreateAsync(byte[] data, CancellationToken ct)
    {
        const string boundary = "pwvault_boundary_7d1f";
        var metaJson = JsonSerializer.Serialize(new { name = _fileName, mimeType = "application/octet-stream" });
        using var resp = await SendAsync(() =>
        {
            var body = new MemoryStream();
            void W(string s) => body.Write(Encoding.UTF8.GetBytes(s));
            W($"--{boundary}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n{metaJson}\r\n");
            W($"--{boundary}\r\nContent-Type: application/octet-stream\r\n\r\n");
            body.Write(data);
            W($"\r\n--{boundary}--");
            var content = new ByteArrayContent(body.ToArray());
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={boundary}");
            return new HttpRequestMessage(HttpMethod.Post, $"{UploadApi}?uploadType=multipart&fields=id,version") { Content = content };
        }, ct);
        await EnsureOk(resp, ct);
        var created = await resp.Content.ReadFromJsonAsync<DriveFile>(ct);
        _fileId = created?.Id;
        return created?.Version ?? throw new StorageException("Google Drive did not return a version.");
    }

    private async Task<DriveFile?> FindAsync(CancellationToken ct)
    {
        if (_fileId is not null)
        {
            using var byId = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{Api}/{_fileId}?fields=id,version,trashed"), ct);
            if (byId.IsSuccessStatusCode)
            {
                var f = await byId.Content.ReadFromJsonAsync<DriveFile>(ct);
                if (f is { Trashed: false }) return f;
            }
            _fileId = null;
        }

        var q = $"name = '{_fileName.Replace("\\", "\\\\").Replace("'", "\\'")}' and trashed = false";
        using var resp = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get,
            $"{Api}?q={Uri.EscapeDataString(q)}&spaces=drive&orderBy=createdTime&fields=files(id,version)"), ct);
        await EnsureOk(resp, ct);
        var list = await resp.Content.ReadFromJsonAsync<DriveList>(ct);
        var file = list?.Files?.FirstOrDefault();
        _fileId = file?.Id;
        return file;
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var req = make();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetAsync(ct));
            var resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                resp.Dispose();
                _tokens.Invalidate();
                continue;
            }
            return resp;
        }
    }

    private static ByteArrayContent Octets(byte[] data)
    {
        var c = new ByteArrayContent(data);
        c.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return c;
    }

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var msg = await resp.Content.ReadAsStringAsync(ct);
        throw resp.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new StorageAuthException("Google Drive access was revoked. Reconnect Google Drive."),
            HttpStatusCode.Forbidden => new StorageException($"Google Drive refused the request: {msg}"),
            _ => new StorageException($"Google Drive error {(int)resp.StatusCode}: {msg}"),
        };
    }

    private sealed class DriveFile
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("trashed")] public bool Trashed { get; set; }
    }

    private sealed class DriveList
    {
        [JsonPropertyName("files")] public List<DriveFile>? Files { get; set; }
    }
}
