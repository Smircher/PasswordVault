using System.Net;
using System.Text;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.Tests;

public class MergeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewestEditWins_PerEntry()
    {
        var id = Guid.NewGuid();
        var local = new VaultData { Entries = { new VaultEntry { Id = id, Password = "local", ModifiedUtc = T0.AddMinutes(2) } } };
        var remote = new VaultData { Entries = { new VaultEntry { Id = id, Password = "remote", ModifiedUtc = T0.AddMinutes(1) } } };
        Assert.Equal("local", Assert.Single(VaultMerger.Merge(local, remote).Entries).Password);
        Assert.Equal("local", Assert.Single(VaultMerger.Merge(remote, local).Entries).Password);
    }

    [Fact]
    public void EntriesAddedOnBothSides_AreKept()
    {
        var local = new VaultData { Entries = { new VaultEntry { Title = "A" } } };
        var remote = new VaultData { Entries = { new VaultEntry { Title = "B" } } };
        Assert.Equal(2, VaultMerger.Merge(local, remote).Entries.Count);
    }

    [Fact]
    public void NewerDelete_BeatsOlderEdit()
    {
        var id = Guid.NewGuid();
        var deleted = new VaultEntry { Id = id, ModifiedUtc = T0 };
        deleted.MarkDeleted();
        deleted.ModifiedUtc = T0.AddMinutes(5);
        var edited = new VaultEntry { Id = id, Title = "edited", ModifiedUtc = T0.AddMinutes(1) };
        var merged = VaultMerger.Merge(new VaultData { Entries = { edited } }, new VaultData { Entries = { deleted } });
        Assert.True(Assert.Single(merged.Entries).Deleted);
        Assert.Empty(merged.Live);
    }

    [Fact]
    public void Tie_PrefersTombstone()
    {
        var id = Guid.NewGuid();
        var deleted = new VaultEntry { Id = id };
        deleted.MarkDeleted();
        deleted.ModifiedUtc = T0;
        var live = new VaultEntry { Id = id, Title = "x", ModifiedUtc = T0 };
        Assert.True(Assert.Single(VaultMerger.Merge(new VaultData { Entries = { live } }, new VaultData { Entries = { deleted } }).Entries).Deleted);
    }

    [Fact]
    public void MarkDeleted_WipesSecrets()
    {
        var e = new VaultEntry { Title = "t", Username = "u", Password = "p", Notes = "n", Url = "x" };
        e.MarkDeleted();
        Assert.Equal("", e.Password + e.Username + e.Title + e.Notes + e.Url);
    }
}

/// <summary>In-memory storage that behaves like a cloud provider (revision check, optional offline mode).</summary>
internal sealed class FakeCloud : IVaultStorage
{
    public byte[]? Data;
    public int Rev;
    public bool Offline;
    public int Uploads;
    public string DisplayName => "fake cloud";

    public Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        if (Offline) throw new HttpRequestException("offline");
        return Task.FromResult(Data is null ? null : new RemoteBlob(Data, Rev.ToString()));
    }

    public Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default)
    {
        if (Offline) throw new HttpRequestException("offline");
        if ((Data is null ? null : Rev.ToString()) != expectedRevision) throw new StorageConflictException();
        Data = data; Rev++; Uploads++;
        return Task.FromResult(Rev.ToString());
    }
}

public sealed class SessionTests : IDisposable
{
    private const string Pw = "correct horse battery staple";
    private readonly string _dir = Directory.CreateTempSubdirectory("pwvault-test").FullName;
    private string Cache(string device) => Path.Combine(_dir, device + ".json");

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task Create_ThenOpen_OnAnotherDevice()
    {
        var cloud = new FakeCloud();
        using (var a = await VaultSession.CreateAsync(cloud, Cache("a"), Pw))
        {
            a.Data.Entries.Add(new VaultEntry { Title = "Mail", Password = "p1" });
            Assert.Equal(SyncState.Synced, (await a.SaveAsync()).State);
        }
        var (b, r) = await VaultSession.OpenAsync(cloud, Cache("b"), Pw);
        using (b)
        {
            Assert.Equal(SyncState.Synced, r.State);
            Assert.Equal("p1", Assert.Single(b.Data.Live).Password);
        }
    }

    [Fact]
    public async Task Open_WrongPassword_Throws()
    {
        var cloud = new FakeCloud();
        (await VaultSession.CreateAsync(cloud, Cache("a"), Pw)).Dispose();
        await Assert.ThrowsAsync<VaultAuthenticationException>(() => VaultSession.OpenAsync(cloud, Cache("b"), "nope nope nope"));
    }

    [Fact]
    public async Task ConcurrentEdits_OnTwoDevices_AreMerged()
    {
        var cloud = new FakeCloud();
        (await VaultSession.CreateAsync(cloud, Cache("a"), Pw)).Dispose();
        var (a, _) = await VaultSession.OpenAsync(cloud, Cache("a"), Pw);
        var (b, _) = await VaultSession.OpenAsync(cloud, Cache("b"), Pw);

        a.Data.Entries.Add(new VaultEntry { Title = "from A" });
        await a.SaveAsync();
        b.Data.Entries.Add(new VaultEntry { Title = "from B" });
        var r = await b.SaveAsync();       // stale revision → conflict → merge → retry

        Assert.True(r.MergedRemoteChanges);
        var (c, _) = await VaultSession.OpenAsync(cloud, Cache("c"), Pw);
        Assert.Equal(["from A", "from B"], c.Data.Live.Select(e => e.Title).Order());
        a.Dispose(); b.Dispose(); c.Dispose();
    }

    [Fact]
    public async Task Offline_UsesCache_AndUploadsPendingOnNextOpen()
    {
        var cloud = new FakeCloud();
        using (var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw)) { }

        cloud.Offline = true;
        var (offline, r) = await VaultSession.OpenAsync(cloud, Cache("a"), Pw);
        Assert.Equal(SyncState.Offline, r.State);
        offline.Data.Entries.Add(new VaultEntry { Title = "made offline" });
        Assert.Equal(SyncState.Offline, (await offline.SaveAsync()).State);
        offline.Dispose();

        cloud.Offline = false;
        var (online, r2) = await VaultSession.OpenAsync(cloud, Cache("a"), Pw);
        Assert.Equal(SyncState.Synced, r2.State);
        Assert.Contains("offline", r2.Message, StringComparison.OrdinalIgnoreCase);
        online.Dispose();

        var (other, _) = await VaultSession.OpenAsync(cloud, Cache("b"), Pw);
        Assert.Equal("made offline", Assert.Single(other.Data.Live).Title);
        other.Dispose();
    }

    [Fact]
    public async Task PasswordChangedElsewhere_LocalEditsSurviveAdoption()
    {
        var cloud = new FakeCloud();
        (await VaultSession.CreateAsync(cloud, Cache("a"), Pw)).Dispose();
        var (a, _) = await VaultSession.OpenAsync(cloud, Cache("a"), Pw);
        var (b, _) = await VaultSession.OpenAsync(cloud, Cache("b"), Pw);

        await a.ChangeMasterPasswordAsync("a brand new master pw");
        b.Data.Entries.Add(new VaultEntry { Title = "edit on B" });
        await Assert.ThrowsAsync<MasterPasswordChangedException>(() => b.SaveAsync());
        await b.AdoptRemotePasswordAsync("a brand new master pw");

        await Assert.ThrowsAsync<VaultAuthenticationException>(() => VaultSession.OpenAsync(cloud, Cache("c"), Pw));
        var (c, _) = await VaultSession.OpenAsync(cloud, Cache("c"), "a brand new master pw");
        Assert.Equal("edit on B", Assert.Single(c.Data.Live).Title);
        a.Dispose(); b.Dispose(); c.Dispose();
    }

    [Fact]
    public async Task DisposedSession_RefusesToSave()
    {
        var cloud = new FakeCloud();
        var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw);
        s.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.SaveAsync());
    }

    [Fact]
    public async Task OfflineCache_ContainsOnlyCiphertext()
    {
        var cloud = new FakeCloud();
        using var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw);
        s.Data.Entries.Add(new VaultEntry { Title = "TopSecretTitle", Password = "TopSecretPw" });
        await s.SaveAsync();
        var cache = await File.ReadAllTextAsync(Cache("a"));
        Assert.DoesNotContain("TopSecret", cache);
        Assert.DoesNotContain("TopSecret", Encoding.UTF8.GetString(cloud.Data!));
    }

    [Fact]
    public async Task LocalFileStorage_DetectsExternalChange()
    {
        var path = Path.Combine(_dir, "v.pwv");
        var st = new LocalFileStorage(path);
        var rev = await st.UploadAsync("one"u8.ToArray(), null);
        await File.WriteAllTextAsync(path, "changed elsewhere");
        await Assert.ThrowsAsync<StorageConflictException>(() => st.UploadAsync("two"u8.ToArray(), rev));
    }
}

/// <summary>Provider adapters against canned HTTP responses (no network).</summary>
public class ProviderTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task GitHub_Download_DecodesContentAndSha()
    {
        var b64 = Convert.ToBase64String("vault-bytes"u8.ToArray());
        var stub = new Stub(_ => Json(HttpStatusCode.OK, $$"""{"type":"file","sha":"abc123","encoding":"base64","content":"{{b64[..4]}}\n{{b64[4..]}}"}"""));
        var gh = new GitHubStorage("me", "secrets", "vault.pwv", "main", "tok", new HttpClient(stub));
        var blob = await gh.DownloadAsync();
        Assert.Equal("vault-bytes", Encoding.UTF8.GetString(blob!.Data));
        Assert.Equal("abc123", blob.Revision);
        Assert.Equal("Bearer", stub.Requests[0].Headers.Authorization!.Scheme);
    }

    [Fact]
    public async Task GitHub_Missing_ReturnsNull()
    {
        var gh = new GitHubStorage("me", "secrets", "vault.pwv", "main", "tok",
            new HttpClient(new Stub(_ => Json(HttpStatusCode.NotFound, """{"message":"Not Found"}"""))));
        Assert.Null(await gh.DownloadAsync());
    }

    [Fact]
    public async Task GitHub_StaleSha_IsConflict()
    {
        var gh = new GitHubStorage("me", "secrets", "vault.pwv", "main", "tok",
            new HttpClient(new Stub(_ => Json(HttpStatusCode.Conflict, """{"message":"is at x but expected y"}"""))));
        await Assert.ThrowsAsync<StorageConflictException>(() => gh.UploadAsync([1, 2, 3], "old"));
    }

    [Fact]
    public async Task GitHub_BadToken_IsAuthError()
    {
        var gh = new GitHubStorage("me", "secrets", "vault.pwv", "main", "tok",
            new HttpClient(new Stub(_ => Json(HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}"""))));
        await Assert.ThrowsAsync<StorageAuthException>(() => gh.DownloadAsync());
    }

    [Fact]
    public async Task Dropbox_NotFound_ReturnsNull_AndConflictIsDetected()
    {
        var stub = new Stub(req => req.RequestUri!.AbsolutePath switch
        {
            "/oauth2/token" => Json(HttpStatusCode.OK, """{"access_token":"at","expires_in":14400}"""),
            "/2/files/download" => Json(HttpStatusCode.Conflict, """{"error_summary":"path/not_found/.."}"""),
            "/2/files/upload" => Json(HttpStatusCode.Conflict, """{"error_summary":"path/conflict/file/.."}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var dbx = new DropboxStorage("key", "refresh", "/vault.pwv", new HttpClient(stub));
        Assert.Null(await dbx.DownloadAsync());
        await Assert.ThrowsAsync<StorageConflictException>(() => dbx.UploadAsync([1], "rev1"));

        var upload = stub.Requests.Last();
        Assert.Contains("\"update\":\"rev1\"", upload.Headers.GetValues("Dropbox-API-Arg").Single());
        Assert.Equal(1, stub.Requests.Count(r => r.RequestUri!.AbsolutePath == "/oauth2/token"));   // token cached
    }
}
