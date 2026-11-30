using System.Security.Cryptography;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;
using PasswordVault.Core.Sync;

namespace PasswordVault.Tests;

public sealed class QuickUnlockTests : IDisposable
{
    private const string Pw = "correct horse battery staple";
    private readonly string _dir = Directory.CreateTempSubdirectory("pwvault-qu").FullName;
    private string Cache(string d) => Path.Combine(_dir, d + ".json");
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task SavedKey_OpensVault_WithoutPassword()
    {
        var cloud = new FakeCloud();
        byte[] key, salt;
        using (var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw))
        {
            s.Data.Entries.Add(new VaultEntry { Title = "x" });
            await s.SaveAsync();
            key = s.ExportKey(); salt = s.KeySalt;
        }
        var (o, _) = await VaultSession.OpenWithKeyAsync(cloud, Cache("a"), key, salt);
        Assert.Equal("x", Assert.Single(o.Data.Live).Title);
        o.Dispose();
    }

    [Fact]
    public async Task SavedKey_IsRejected_AfterMasterPasswordChange()
    {
        var cloud = new FakeCloud();
        var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw);
        var oldKey = s.ExportKey(); var oldSalt = s.KeySalt;
        await s.ChangeMasterPasswordAsync("a different master pw");
        s.Dispose();
        await Assert.ThrowsAsync<QuickUnlockOutdatedException>(() =>
            VaultSession.OpenWithKeyAsync(cloud, Cache("b"), oldKey, oldSalt));
    }

    [Fact]
    public async Task SavedKey_WorksOffline_FromCache()
    {
        var cloud = new FakeCloud();
        byte[] key, salt;
        using (var s = await VaultSession.CreateAsync(cloud, Cache("a"), Pw)) { key = s.ExportKey(); salt = s.KeySalt; }
        cloud.Offline = true;
        var (o, r) = await VaultSession.OpenWithKeyAsync(cloud, Cache("a"), key, salt);
        Assert.Equal(SyncState.Offline, r.State);
        o.Dispose();
    }

    [Fact]
    public void Wrap_RoundTrips_And_WrongSecretFails()
    {
        var vaultKey = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(16);
        var secret = RandomNumberGenerator.GetBytes(256);
        var rec = QuickUnlockRecord.Wrap(vaultKey, salt, secret, DateTimeOffset.UtcNow);

        var back = QuickUnlockRecord.FromJson(rec.ToJson())!;
        Assert.Equal(vaultKey, back.Unwrap(secret));
        Assert.Null(back.Unwrap(RandomNumberGenerator.GetBytes(256)));
        Assert.DoesNotContain(Convert.ToBase64String(vaultKey), rec.ToJson());
    }

    [Fact]
    public void PasswordReminder_AfterFourteenDays()
    {
        var rec = new QuickUnlockRecord { LastPasswordUnlockUtc = DateTimeOffset.UtcNow.AddDays(-13) };
        Assert.False(rec.PasswordDue(DateTimeOffset.UtcNow));
        rec.LastPasswordUnlockUtc = DateTimeOffset.UtcNow.AddDays(-15);
        Assert.True(rec.PasswordDue(DateTimeOffset.UtcNow));
    }
}
