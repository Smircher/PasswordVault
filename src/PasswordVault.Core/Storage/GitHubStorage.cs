using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PasswordVault.Core.Storage;

/// <summary>
/// Stores the vault as a file in a (private!) GitHub repository via the REST contents API.
/// Auth: a fine-grained personal access token limited to that one repo with "Contents: read and write".
/// Revision = the file's blob SHA; GitHub rejects a PUT whose sha is stale, which gives us conflict detection.
/// </summary>
public sealed class GitHubStorage : IVaultStorage
{
    private readonly HttpClient _http;
    private readonly string _owner, _repo, _path, _branch;

    public GitHubStorage(string owner, string repo, string path, string branch, string token, HttpClient? http = null)
    {
        _owner = owner.Trim(); _repo = repo.Trim(); _path = path.Trim().TrimStart('/'); _branch = branch.Trim();
        _http = http ?? new HttpClient();
        _http.BaseAddress = new Uri("https://api.github.com/");
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PasswordVault/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public string DisplayName => $"GitHub {_owner}/{_repo}/{_path}";

    private string ContentsUrl => $"repos/{Uri.EscapeDataString(_owner)}/{Uri.EscapeDataString(_repo)}/contents/" +
                                  string.Join('/', _path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>Checks a token works and returns the GitHub username it belongs to.</summary>
    public static async Task<string> GetLoginAsync(string token, HttpClient? http = null, CancellationToken ct = default)
    {
        var gh = new GitHubStorage("-", "-", "-", "main", token, http);
        using var resp = await gh._http.GetAsync("user", ct);
        await EnsureOk(resp, ct);
        var user = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return user.TryGetProperty("login", out var login) ? login.GetString() ?? "" : "";
    }

    /// <summary>Checks the token can reach the repo and warns if it is public.</summary>
    public async Task<string?> VerifyAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"repos/{Uri.EscapeDataString(_owner)}/{Uri.EscapeDataString(_repo)}", ct);
        await EnsureOk(resp, ct);
        var repo = await resp.Content.ReadFromJsonAsync<RepoInfo>(ct);
        return repo is { Private: false }
            ? "Warning: this repository is PUBLIC. The vault is encrypted, but anyone could download it and attack the master password offline. Use a private repository."
            : null;
    }

    public async Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"{ContentsUrl}?ref={Uri.EscapeDataString(_branch)}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureOk(resp, ct);
        var file = await resp.Content.ReadFromJsonAsync<ContentFile>(ct) ?? throw new StorageException("Empty GitHub response.");
        if (file.Type != "file") throw new StorageException($"'{_path}' in the repository is not a file.");

        byte[] data;
        if (file.Encoding == "base64" && !string.IsNullOrEmpty(file.Content))
            data = Convert.FromBase64String(file.Content.Replace("\n", ""));
        else
        {
            // Files over 1 MB are not inlined; fetch the blob directly.
            using var blobResp = await _http.GetAsync(
                $"repos/{Uri.EscapeDataString(_owner)}/{Uri.EscapeDataString(_repo)}/git/blobs/{file.Sha}", ct);
            await EnsureOk(blobResp, ct);
            var blob = await blobResp.Content.ReadFromJsonAsync<ContentFile>(ct);
            data = Convert.FromBase64String((blob?.Content ?? "").Replace("\n", ""));
        }
        return new RemoteBlob(data, file.Sha!);
    }

    public async Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>
        {
            ["message"] = $"Update vault ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC)",
            ["content"] = Convert.ToBase64String(data),
            ["branch"] = _branch,
        };
        if (expectedRevision is not null) body["sha"] = expectedRevision;

        using var resp = await _http.PutAsJsonAsync(ContentsUrl, body, ct);
        // 409: sha is stale. 422: sha missing because the file now exists.
        if (resp.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            throw new StorageConflictException();
        await EnsureOk(resp, ct);
        var result = await resp.Content.ReadFromJsonAsync<PutResult>(ct);
        return result?.Content?.Sha ?? throw new StorageException("GitHub did not return the new file revision.");
    }

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        string msg;
        try { msg = (await resp.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("message").GetString() ?? ""; }
        catch { msg = resp.ReasonPhrase ?? ""; }
        throw resp.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new StorageAuthException($"GitHub rejected the token ({msg})."),
            HttpStatusCode.Forbidden => new StorageAuthException($"The token is not allowed to do this ({msg}). It needs Contents: read and write on this repository."),
            HttpStatusCode.NotFound => new StorageException("Repository not found, or the token cannot see it."),
            _ => new StorageException($"GitHub error {(int)resp.StatusCode}: {msg}"),
        };
    }

    private sealed class ContentFile
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("sha")] public string? Sha { get; set; }
        [JsonPropertyName("encoding")] public string? Encoding { get; set; }
        [JsonPropertyName("content")] public string? Content { get; set; }
    }

    private sealed class PutResult
    {
        [JsonPropertyName("content")] public ContentFile? Content { get; set; }
    }

    private sealed class RepoInfo
    {
        [JsonPropertyName("private")] public bool Private { get; set; }
    }
}
