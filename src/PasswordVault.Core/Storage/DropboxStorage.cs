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
        $"&code_challenge={pkce.Challenge}&code_challenge_method=S256" +
        // Ask for exactly the file permissions: Dropbox's own page then says so if the app doesn't have them.
        $"&scope={Uri.EscapeDataString(string.Join(' ', RequiredScopes))}";

    /// <summary>Permissions the Dropbox app must have; Dropbox grants them only to connections made after they were submitted.</summary>
    public static readonly string[] RequiredScopes = ["files.content.read", "files.content.write"];

    /// <summary>
    /// Step 2: exchange the pasted code for a refresh token. Refuses the connection (with the exact fix) if Dropbox
    /// did not grant the file permissions, so the problem shows up here rather than later when adding a vault.
    /// </summary>
    public static async Task<string> ExchangeCodeAsync(string appKey, string code, PkcePair pkce, CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        using var owned = httpClient is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(30) } : null;
        var http = httpClient ?? owned!;
        var r = await OAuthHttp.PostTokenAsync(http, TokenUrl, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code.Trim(),
            ["client_id"] = appKey,
            ["code_verifier"] = pkce.Verifier,
        }, ct);
        if (r.Scope is { } granted)
        {
            var have = granted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var missing = RequiredScopes.Where(s => !have.Contains(s)).ToList();
            if (missing.Count > 0)
                throw new StorageAuthException(
                    $"Dropbox connected, but your Dropbox app doesn't have the {string.Join(" and ", missing.Select(m => $"\"{m}\""))} permission. " +
                    "In the Dropbox App Console open your app → Permissions, tick files.content.read and files.content.write, press Submit, " +
                    "then press Connect Dropbox here again. The account was not saved.");
        }
        return r.RefreshToken ?? throw new StorageAuthException("Dropbox did not return a refresh token.");
    }

    public async Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        using var resp = await SendAsync("https://content.dropboxapi.com/2/files/download",
            new { path = _path }, null, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            if (Summary(err).StartsWith("path/not_found")) return null;
            throw ErrorFor(resp.StatusCode, err);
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
            if (Summary(err).StartsWith("path/conflict")) throw new StorageConflictException();
            throw ErrorFor(resp.StatusCode, err);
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
        throw ErrorFor(resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    internal const string ReconnectHint = "open Manage vaults → your Dropbox account → Reconnect Dropbox.";

    /// <summary>Turns Dropbox's error (JSON with an error_summary, or plain text for bad requests) into an actionable message.</summary>
    internal static Exception ErrorFor(HttpStatusCode status, string body)
    {
        var summary = Summary(body);
        var requiredScope = RequiredScope(body);
        if (summary.StartsWith("missing_scope") || body.Contains("\"missing_scope\""))
            return new StorageAuthException(
                $"Your Dropbox app doesn't have the \"{requiredScope ?? "files.content.write"}\" permission. In the Dropbox App Console open your app → " +
                "Permissions, tick files.content.read and files.content.write and press Submit. Then " + ReconnectHint +
                " (Dropbox only applies permissions to connections made after they were submitted.)");
        if (status == HttpStatusCode.Unauthorized)
            return new StorageAuthException($"Dropbox no longer accepts this connection ({(summary == "" ? "unauthorized" : summary)}). To fix it, {ReconnectHint}");
        if (summary.StartsWith("path/malformed_path") || summary.StartsWith("path/disallowed_name"))
            return new StorageException("Dropbox doesn't accept that file path. Use something simple like /work.pwv.");
        if (summary.StartsWith("path/insufficient_space"))
            return new StorageException("Your Dropbox is full, so the vault could not be saved there.");
        if (summary.StartsWith("path/no_write_permission"))
            return new StorageException("Dropbox doesn't allow writing to that path. Use a path inside the app's own folder, like /work.pwv.");
        if ((int)status == 429)
            return new StorageException("Dropbox is limiting requests right now. Wait a minute and try again.");
        var detail = summary != "" ? summary : body.Length > 300 ? body[..300] + "…" : body;
        return new StorageException($"Dropbox error {(int)status}: {detail.Trim()}");
    }

    private static string Summary(string body)
    {
        try { return JsonDocument.Parse(body).RootElement.TryGetProperty("error_summary", out var s) ? s.GetString() ?? "" : ""; }
        catch (JsonException) { return ""; }
    }

    private static string? RequiredScope(string body)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            return root.TryGetProperty("error", out var e) && e.TryGetProperty("required_scope", out var s) ? s.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class FileMeta
    {
        [JsonPropertyName("rev")] public string? Rev { get; set; }
    }
}
