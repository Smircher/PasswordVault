using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PasswordVault.Core.Storage;

/// <summary>
/// Stores the vault in Dropbox. Auth: OAuth 2 PKCE with the app key only (no app secret is embedded),
/// yielding a long-lived refresh token. Revision = Dropbox "rev"; uploads use mode=update:&lt;rev&gt;,
/// which Dropbox refuses if the file changed, giving conflict detection.
/// </summary>
public sealed class DropboxStorage : IVaultStorage
{
    private const string TokenUrl = "https://api.dropboxapi.com/oauth2/token";
    private readonly HttpClient _http;
    private readonly string _path;
    private readonly AccessTokenCache _tokens;

    public DropboxStorage(string appKey, string refreshToken, string path, HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _path = "/" + path.Trim().TrimStart('/');
        _tokens = new AccessTokenCache(ct => OAuthHttp.PostTokenAsync(_http, TokenUrl, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = appKey,
        }, ct));
    }

    public string DisplayName => $"Dropbox {_path}";

    /// <summary>Step 1: URL the user opens to approve access. Dropbox then shows a code to paste back.</summary>
    public static string GetAuthorizeUrl(string appKey, PkcePair pkce) =>
        "https://www.dropbox.com/oauth2/authorize" +
        $"?client_id={Uri.EscapeDataString(appKey)}&response_type=code&token_access_type=offline" +
        $"&code_challenge={pkce.Challenge}&code_challenge_method=S256";

    /// <summary>Step 2: exchange the pasted code for a refresh token.</summary>
    public static async Task<string> ExchangeCodeAsync(string appKey, string code, PkcePair pkce, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var r = await OAuthHttp.PostTokenAsync(http, TokenUrl, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code.Trim(),
            ["client_id"] = appKey,
            ["code_verifier"] = pkce.Verifier,
        }, ct);
        return r.RefreshToken ?? throw new StorageAuthException("Dropbox did not return a refresh token.");
    }

    public async Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        using var resp = await SendAsync("https://content.dropboxapi.com/2/files/download",
            new { path = _path }, null, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            if (err.Contains("not_found")) return null;
            throw new StorageException($"Dropbox error: {err}");
        }
        await EnsureOk(resp, ct);
        var meta = resp.Headers.TryGetValues("Dropbox-API-Result", out var v)
            ? JsonSerializer.Deserialize<FileMeta>(v.First())
            : null;
        var data = await resp.Content.ReadAsByteArrayAsync(ct);
        return new RemoteBlob(data, meta?.Rev ?? throw new StorageException("Dropbox did not return a revision."));
    }

    public async Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default)
    {
        object mode = expectedRevision is null
            ? new Dictionary<string, string> { [".tag"] = "add" }
            : new Dictionary<string, string> { [".tag"] = "update", ["update"] = expectedRevision };
        using var resp = await SendAsync("https://content.dropboxapi.com/2/files/upload",
            new { path = _path, mode, autorename = false, mute = true }, data, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            if (err.Contains("conflict")) throw new StorageConflictException();
            throw new StorageException($"Dropbox error: {err}");
        }
        await EnsureOk(resp, ct);
        var meta = await resp.Content.ReadFromJsonAsync<FileMeta>(ct);
        return meta?.Rev ?? throw new StorageException("Dropbox did not return a revision.");
    }

    private async Task<HttpResponseMessage> SendAsync(string url, object arg, byte[]? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetAsync(ct));
            // Default encoder escapes non-ASCII as \uXXXX, which HTTP headers require.
            req.Headers.Add("Dropbox-API-Arg", JsonSerializer.Serialize(arg));
            if (body is not null)   // download endpoints reject a Content-Type of octet-stream
            {
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            }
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

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var msg = await resp.Content.ReadAsStringAsync(ct);
        throw resp.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new StorageAuthException("Dropbox access was revoked. Reconnect Dropbox."),
            HttpStatusCode.BadRequest when msg.Contains("scope") =>
                new StorageAuthException("The Dropbox app is missing the files.content.read / files.content.write permissions."),
            _ => new StorageException($"Dropbox error {(int)resp.StatusCode}: {msg}"),
        };
    }

    private sealed class FileMeta
    {
        [JsonPropertyName("rev")] public string? Rev { get; set; }
    }
}
