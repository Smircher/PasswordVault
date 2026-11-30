using System.Net;
using System.Text;
using PasswordVault.Core.Storage;

namespace PasswordVault.Tests;

/// <summary>Dropbox failures must explain what to do, not just say "error".</summary>
public class DropboxErrorTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static DropboxStorage With(Func<HttpRequestMessage, HttpResponseMessage> files) =>
        new("key", "refresh", "/vault.pwv", new HttpClient(new Stub(req =>
            req.RequestUri!.AbsolutePath == "/oauth2/token"
                ? Json(HttpStatusCode.OK, """{"access_token":"at","expires_in":14400}""")
                : files(req))));

    [Fact]
    public async Task MissingPermission_ExplainsHowToFixIt()
    {
        var dbx = With(_ => Json(HttpStatusCode.Unauthorized,
            """{"error_summary": "missing_scope/..", "error": {".tag": "missing_scope", "required_scope": "files.content.read"}}"""));
        var ex = await Assert.ThrowsAsync<StorageAuthException>(() => dbx.DownloadAsync());
        Assert.Contains("files.content.read", ex.Message);
        Assert.Contains("Permissions", ex.Message);
        Assert.Contains("Reconnect Dropbox", ex.Message);
    }

    [Fact]
    public async Task RevokedConnection_SaysReconnect()
    {
        var dbx = With(_ => Json(HttpStatusCode.Unauthorized, """{"error_summary": "invalid_access_token/.."}"""));
        var ex = await Assert.ThrowsAsync<StorageAuthException>(() => dbx.DownloadAsync());
        Assert.Contains("Reconnect Dropbox", ex.Message);
        Assert.Contains("invalid_access_token", ex.Message);
    }

    [Fact]
    public async Task BadRequest_PlainText_IsShown()
    {
        var dbx = With(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            { Content = new StringContent("Error in call to API function \"files/upload\": something specific") });
        var ex = await Assert.ThrowsAsync<StorageException>(() => dbx.UploadAsync([1, 2], null));
        Assert.Contains("something specific", ex.Message);
    }

    [Fact]
    public async Task MalformedPath_IsExplained()
    {
        var dbx = With(_ => Json(HttpStatusCode.Conflict, """{"error_summary": "path/malformed_path/.."}"""));
        var ex = await Assert.ThrowsAsync<StorageException>(() => dbx.UploadAsync([1], null));
        Assert.Contains("file path", ex.Message);
    }

    private static HttpClient TokenEndpoint(string scope) => new(new Stub(_ => Json(HttpStatusCode.OK,
        $$"""{"access_token":"at","refresh_token":"rt","expires_in":14400,"scope":"{{scope}}"}""")));

    [Fact]
    public async Task Connect_WithoutFilePermissions_IsRefusedWithTheFix()
    {
        var ex = await Assert.ThrowsAsync<StorageAuthException>(() => DropboxStorage.ExchangeCodeAsync(
            "key", "code", PkcePair.Create(), default, TokenEndpoint("account_info.read files.metadata.read")));
        Assert.Contains("files.content.read", ex.Message);
        Assert.Contains("files.content.write", ex.Message);
        Assert.Contains("not saved", ex.Message);
    }

    [Fact]
    public async Task Connect_WithFilePermissions_ReturnsRefreshToken()
    {
        var rt = await DropboxStorage.ExchangeCodeAsync("key", "code", PkcePair.Create(), default,
            TokenEndpoint("account_info.read files.content.read files.content.write files.metadata.read"));
        Assert.Equal("rt", rt);
    }

    [Fact]
    public async Task NotFound_IsNull_AndConflict_IsConflict()
    {
        Assert.Null(await With(_ => Json(HttpStatusCode.Conflict, """{"error_summary": "path/not_found/..."}""")).DownloadAsync());
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            With(_ => Json(HttpStatusCode.Conflict, """{"error_summary": "path/conflict/file/.."}""")).UploadAsync([1], "rev"));
    }
}
