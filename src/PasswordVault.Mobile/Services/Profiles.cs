using System.Security.Cryptography;
using System.Text;
using PasswordVault.Core.Profiles;

namespace PasswordVault.Mobile.Services;

/// <summary>Secrets (tokens, refresh tokens, quick-unlock records) in SecureStorage, whose key lives in the Android Keystore.</summary>
public sealed class SecureSecrets : ISecretStore
{
    public async Task<string> GetAsync(string key)
    {
        try { return await SecureStorage.Default.GetAsync(key) ?? ""; }
        catch (Exception) { return ""; }   // Keystore key lost (e.g. backup restored on a new phone): user reconnects
    }

    public Task SetAsync(string key, string value) =>
        value == "" ? Task.Run(() => SecureStorage.Default.Remove(key)) : SecureStorage.Default.SetAsync(key, value);

    public void Remove(string key) => SecureStorage.Default.Remove(key);
}

/// <summary>This phone's accounts and vaults (plain JSON in Preferences; no secrets in it).</summary>
public static class Profiles
{
    private const string StoreKey = "profiles.v1";

    public static ISecretStore Secrets { get; } = new SecureSecrets();
    public static ProfileStore Store { get; private set; } = new();

    public static int LockAfterSeconds => Preferences.Get("lockAfter", 30);
    public static int ClipboardClearSeconds => Preferences.Get("clipClear", 20);

    public static async Task LoadAsync()
    {
        Store = ProfileStore.FromJson(Preferences.Get(StoreKey, null));
        if (Store.Vaults.Count == 0 && Store.Accounts.Count == 0 && Preferences.ContainsKey("provider"))
            await UpgradeFromSingleStorageAsync();
    }

    public static void Save() => Preferences.Set(StoreKey, Store.ToJson());

    public static string CachePath(VaultProfile v) => Path.Combine(FileSystem.AppDataDirectory, "cache", $"{v.Id}.json");

    public static string NewLocalPath(string vaultId) => Path.Combine(FileSystem.AppDataDirectory, "vaults", $"{vaultId}.pwv");

    /// <summary>Forgets a vault on this phone: its entry, offline copy and quick-unlock record. Never touches the vault file itself.</summary>
    public static async Task RemoveVaultAsync(VaultProfile v)
    {
        Store.Vaults.RemoveAll(x => x.Id == v.Id);
        if (Store.LastVaultId == v.Id) Store.LastVaultId = Store.Vaults.FirstOrDefault()?.Id;
        try { File.Delete(CachePath(v)); } catch (IOException) { }
        await BiometricUnlock.DisableAsync(v);
        Save();
    }

    public static void RemoveAccount(StorageAccount a)
    {
        Store.Accounts.RemoveAll(x => x.Id == a.Id);
        Secrets.Remove(a.TokenKey);
        Secrets.Remove(a.ClientSecretKey);
        Save();
    }

    /// <summary>
    /// Version 0.1.0 stored one storage location in individual Preferences keys. Turn it into one account plus one vault
    /// called "My vault", carrying over the tokens, the offline copy (including unsynced edits) and fingerprint unlock.
    /// </summary>
    private static async Task UpgradeFromSingleStorageAsync()
    {
        var kind = (ProviderKind)Preferences.Get("provider", 0);
        var v = new VaultProfile { Name = "My vault", Kind = kind };
        string oldLocation;
        switch (kind)
        {
            case ProviderKind.GitHub:
            {
                var a = new StorageAccount { Kind = kind, Name = "GitHub" };
                await Secrets.SetAsync(a.TokenKey, await Secrets.GetAsync("gh.token"));
                Store.Accounts.Add(a);
                v.AccountId = a.Id;
                v.GitHubOwner = Preferences.Get("gh.owner", ""); v.GitHubRepo = Preferences.Get("gh.repo", "");
                v.GitHubPath = Preferences.Get("gh.path", "vault.pwv"); v.GitHubBranch = Preferences.Get("gh.branch", "main");
                oldLocation = $"gh:{v.GitHubOwner}/{v.GitHubRepo}@{v.GitHubBranch}:{v.GitHubPath}";
                break;
            }
            case ProviderKind.Dropbox:
            {
                var a = new StorageAccount { Kind = kind, Name = "Dropbox", DropboxAppKey = Preferences.Get("dbx.key", "") };
                await Secrets.SetAsync(a.TokenKey, await Secrets.GetAsync("dbx.refresh"));
                Store.Accounts.Add(a);
                v.AccountId = a.Id;
                v.DropboxPath = Preferences.Get("dbx.path", "/vault.pwv");
                oldLocation = $"dbx:{a.DropboxAppKey}:{v.DropboxPath}";
                break;
            }
            case ProviderKind.GoogleDrive:
            {
                var a = new StorageAccount { Kind = kind, Name = "Google Drive", GoogleClientId = Preferences.Get("g.id", "") };
                await Secrets.SetAsync(a.TokenKey, await Secrets.GetAsync("g.refresh"));
                await Secrets.SetAsync(a.ClientSecretKey, await Secrets.GetAsync("g.secret"));
                Store.Accounts.Add(a);
                v.AccountId = a.Id;
                v.GoogleFileName = Preferences.Get("g.file", "vault.pwv");
                oldLocation = $"gd:{a.GoogleClientId}:{v.GoogleFileName}";
                break;
            }
            default:
                v.LocalPath = Path.Combine(FileSystem.AppDataDirectory, "vault.pwv");   // where 0.1.0 kept it
                oldLocation = "file:local";
                break;
        }
        Store.Vaults.Add(v);
        Store.LastVaultId = v.Id;

        // Offline copy (may hold edits not yet uploaded).
        var oldId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldLocation.ToLowerInvariant())))[..16];
        var oldCache = Path.Combine(FileSystem.AppDataDirectory, "cache", $"{oldId}.json");
        if (File.Exists(oldCache))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath(v))!);
            File.Move(oldCache, CachePath(v), overwrite: true);
        }

        // Fingerprint unlock record.
        var quick = await Secrets.GetAsync("quick.record");
        if (quick != "") await Secrets.SetAsync(v.QuickUnlockKey, quick);
        if (Preferences.Get("quick.offered", false)) Preferences.Set($"quick.offered.{v.Id}", true);   // don't ask again

        Save();
        foreach (var k in new[] { "provider", "gh.owner", "gh.repo", "gh.path", "gh.branch", "dbx.key", "dbx.path", "g.id", "g.file" })
            Preferences.Remove(k);
        foreach (var k in new[] { "gh.token", "dbx.refresh", "g.secret", "g.refresh", "quick.record" })
            Secrets.Remove(k);
    }
}
