using PasswordVault.Core.Model;
using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.Tests;

internal sealed class MemorySecrets : ISecretStore
{
    public readonly Dictionary<string, string> Values = new();
    public Task<string> GetAsync(string key) => Task.FromResult(Values.TryGetValue(key, out var v) ? v : "");
    public Task SetAsync(string key, string value) { Values[key] = value; return Task.CompletedTask; }
    public void Remove(string key) => Values.Remove(key);
}

public sealed class ProfileTests : IDisposable
{
    private const string Pw = "correct horse battery staple";
    private readonly string _dir = Directory.CreateTempSubdirectory("pwvault-prof").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Store_RoundTrips_AndContainsNoSecrets()
    {
        var store = new ProfileStore();
        var gh = new StorageAccount { Kind = ProviderKind.GitHub, Name = "GitHub" };
        store.Accounts.Add(gh);
        store.Vaults.Add(new VaultProfile { Name = "Work", Kind = ProviderKind.GitHub, AccountId = gh.Id, GitHubOwner = "me", GitHubRepo = "v", GitHubPath = "work.pwv" });
        store.Vaults.Add(new VaultProfile { Name = "Family", Kind = ProviderKind.GitHub, AccountId = gh.Id, GitHubOwner = "me", GitHubRepo = "v", GitHubPath = "family.pwv" });
        store.LastVaultId = store.Vaults[1].Id;

        var back = ProfileStore.FromJson(store.ToJson());
        Assert.Equal(2, back.Vaults.Count);
        Assert.Equal("Family", back.LastVault!.Name);
        Assert.Equal(ProviderKind.GitHub, back.Vaults[0].Kind);
        Assert.Equal(2, back.VaultsUsing(back.Accounts[0]).Count());
        Assert.DoesNotContain("token", store.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SameFile_IsDetected_DifferentPaths_AreNot()
    {
        var store = new ProfileStore();
        var gh = new StorageAccount { Kind = ProviderKind.GitHub };
        store.Accounts.Add(gh);
        var a = new VaultProfile { Name = "A", Kind = ProviderKind.GitHub, AccountId = gh.Id, GitHubOwner = "Me", GitHubRepo = "V", GitHubPath = "a.pwv" };
        store.Vaults.Add(a);

        var same = a.Clone(); same.Id = "other"; same.GitHubOwner = "me"; same.GitHubPath = "/a.pwv";
        Assert.Same(a, store.FindSameLocation(same, same.Id));
        var different = a.Clone(); different.Id = "other"; different.GitHubPath = "b.pwv";
        Assert.Null(store.FindSameLocation(different, different.Id));
        Assert.Null(store.FindSameLocation(a, a.Id));   // itself does not count
    }

    [Fact]
    public void Validate_RequiresAccountAndLocation()
    {
        var store = new ProfileStore();
        var v = new VaultProfile { Name = "X", Kind = ProviderKind.Dropbox };
        Assert.NotNull(v.Validate(store));                                  // no account
        var dbx = new StorageAccount { Kind = ProviderKind.Dropbox }; store.Accounts.Add(dbx);
        v.AccountId = dbx.Id; v.DropboxPath = "/";
        Assert.NotNull(v.Validate(store));                                  // empty path
        v.DropboxPath = "/x.pwv";
        Assert.Null(v.Validate(store));
        v.AccountId = new StorageAccount { Kind = ProviderKind.GitHub }.Id;
        Assert.NotNull(v.Validate(store));                                  // unknown account
    }

    [Fact]
    public async Task Factory_ExplainsMissingConnection()
    {
        var store = new ProfileStore();
        var gh = new StorageAccount { Kind = ProviderKind.GitHub, Name = "GitHub" }; store.Accounts.Add(gh);
        var v = new VaultProfile { Name = "V", Kind = ProviderKind.GitHub, AccountId = gh.Id, GitHubOwner = "me", GitHubRepo = "r" };
        var secrets = new MemorySecrets();

        var (none, error) = await StorageFactory.CreateAsync(v, store, secrets);
        Assert.Null(none);
        Assert.Contains("not connected", error);

        await secrets.SetAsync(gh.TokenKey, "tok");
        var (storage, _) = await StorageFactory.CreateAsync(v, store, secrets);
        Assert.IsType<GitHubStorage>(storage);
    }

    [Fact]
    public async Task CopyTo_UseCopy_VerifiesAndSwitches_KeepingOriginal()
    {
        var from = new FakeCloud();
        var to = new FakeCloud();
        var cache = Path.Combine(_dir, "v.json");
        using var s = await VaultSession.CreateAsync(from, cache, Pw);
        s.Data.Entries.Add(new VaultEntry { Title = "kept" });
        await s.SaveAsync();
        var originalBytes = from.Data!.ToArray();
        var salt = s.KeySalt;

        var r = await s.CopyToAsync(to, useCopy: true);
        Assert.Equal(SyncState.Synced, r.State);
        Assert.Same(to, s.Storage);
        Assert.Equal(originalBytes, from.Data);           // original untouched (backup)

        s.Data.Entries.Add(new VaultEntry { Title = "after move" });
        await s.SaveAsync();
        Assert.Equal(originalBytes, from.Data);           // later saves go only to the new storage

        var (reopened, _) = await VaultSession.OpenAsync(to, Path.Combine(_dir, "other.json"), Pw);
        Assert.Equal(["after move", "kept"], reopened.Data.Live.Select(e => e.Title).Order());
        Assert.Equal(salt, reopened.KeySalt);             // same key, so quick unlock keeps working
        reopened.Dispose();
    }

    [Fact]
    public async Task CopyTo_AsBackup_KeepsUsingOriginal()
    {
        var from = new FakeCloud();
        var backup = new FakeCloud();
        using var s = await VaultSession.CreateAsync(from, Path.Combine(_dir, "v.json"), Pw);
        s.Data.Entries.Add(new VaultEntry { Title = "snapshot" });
        await s.SaveAsync();

        var r = await s.CopyToAsync(backup, useCopy: false);
        Assert.Contains("Backup copy", r.Message);
        Assert.Same(from, s.Storage);                     // still using the original
        var snapshot = backup.Data!.ToArray();

        s.Data.Entries.Add(new VaultEntry { Title = "later" });
        await s.SaveAsync();
        Assert.Equal(snapshot, backup.Data);              // backup is a snapshot; later edits go to the original
        var (b, _) = await VaultSession.OpenAsync(backup, Path.Combine(_dir, "b.json"), Pw);
        Assert.Equal("snapshot", Assert.Single(b.Data.Live).Title);   // and it opens with the same password
        b.Dispose();
    }

    [Fact]
    public async Task CopyTo_RefusesToOverwriteExistingVault()
    {
        var from = new FakeCloud();
        var to = new FakeCloud { Data = "someone else's vault"u8.ToArray(), Rev = 7 };
        using var s = await VaultSession.CreateAsync(from, Path.Combine(_dir, "v.json"), Pw);
        var ex = await Assert.ThrowsAsync<StorageException>(() => s.CopyToAsync(to, useCopy: true));
        Assert.Contains("already a vault file", ex.Message);
        Assert.Same(from, s.Storage);
        Assert.Equal("someone else's vault", System.Text.Encoding.UTF8.GetString(to.Data!));
    }
}
