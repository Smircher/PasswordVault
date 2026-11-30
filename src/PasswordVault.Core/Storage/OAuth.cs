using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace PasswordVault.Core.Storage;

public sealed record PkcePair(string Verifier, string Challenge)
{
    public static PkcePair Create()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new PkcePair(verifier, challenge);
    }

    internal static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class TokenResponse
{
    [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    /// <summary>Space-separated scopes actually granted (Dropbox, Google).</summary>
    [JsonPropertyName("scope")] public string? Scope { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
}

/// <summary>Caches a short-lived access token obtained from a long-lived refresh token.</summary>
internal sealed class AccessTokenCache(Func<CancellationToken, Task<TokenResponse>> refresh)
{
    private string? _token;
    private DateTimeOffset _expires;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<string> GetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is null || DateTimeOffset.UtcNow >= _expires)
            {
                var r = await refresh(ct);
                _token = r.AccessToken ?? throw new StorageAuthException("The provider did not return an access token.");
                _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, r.ExpiresIn) - 60);
            }
            return _token;
        }
        finally { _lock.Release(); }
    }

    public void Invalidate() => _token = null;
}

internal static class OAuthHttp
{
    public static async Task<TokenResponse> PostTokenAsync(HttpClient http, string url, Dictionary<string, string> form,
        CancellationToken ct)
    {
        using var resp = await http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        TokenResponse? body = null;
        try { body = await resp.Content.ReadFromJsonAsync<TokenResponse>(ct); } catch (System.Text.Json.JsonException) { }
        if (!resp.IsSuccessStatusCode || body?.AccessToken is null)
        {
            var why = body?.ErrorDescription ?? body?.Error ?? resp.ReasonPhrase;
            if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                throw new StorageAuthException($"Sign-in was rejected ({why}). Reconnect the storage provider.");
            throw new StorageException($"Token request failed: {why}");
        }
        return body;
    }
}

/// <summary>Receives an OAuth redirect on http://127.0.0.1:&lt;random port&gt;/ (RFC 8252 loopback flow).</summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly HttpListener _listener = new();
    public string RedirectUri { get; }

    public LoopbackReceiver()
    {
        var port = FreePort();
        RedirectUri = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(RedirectUri);
        _listener.Start();
    }

    /// <summary>Waits for the browser redirect and returns the authorization code after checking state.</summary>
    public async Task<string> WaitForCodeAsync(string expectedState, CancellationToken ct)
    {
        using var reg = ct.Register(() => { try { _listener.Stop(); } catch { } });
        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }

            var q = ctx.Request.QueryString;
            if (q["code"] is null && q["error"] is null)
            {
                ctx.Response.StatusCode = 404; ctx.Response.Close();   // favicon etc.
                continue;
            }
            var ok = q["error"] is null && q["state"] == expectedState;
            var html = ok
                ? "<html><body style='font-family:sans-serif'><h2>Connected.</h2>You can close this tab and return to Password Vault.</body></html>"
                : "<html><body style='font-family:sans-serif'><h2>Sign-in failed.</h2>Return to Password Vault and try again.</body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.OutputStream.WriteAsync(bytes, ct);
            ctx.Response.Close();

            if (q["error"] is { } err) throw new StorageAuthException($"Sign-in was cancelled or denied ({err}).");
            if (q["state"] != expectedState) throw new StorageAuthException("Sign-in response did not match this request.");
            return q["code"]!;
        }
    }

    public void Dispose() { try { _listener.Close(); } catch { } }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
