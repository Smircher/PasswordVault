using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PasswordVault.Core.Profiles;

namespace PasswordVault.App;

/// <summary>
/// Per-user settings in %APPDATA%\PasswordVault\settings.json: accounts and vaults (no secrets), plus a table of
/// secrets (tokens, quick-unlock records) each encrypted with Windows DPAPI for this Windows account.
/// </summary>
public sealed class AppSettings
{
    public ProfileStore Profiles { get; set; } = new();

    /// <summary>Secret name → DPAPI-protected value (base64).</summary>
    public Dictionary<string, string> Secrets { get; set; } = new();

    /// <summary>Vault ids for which Windows Hello unlock has already been offered.</summary>
    public HashSet<string> QuickUnlockOffered { get; set; } = new();

    public int AutoLockMinutes { get; set; } = 5;
    public int ClipboardClearSeconds { get; set; } = 20;

    // ---- Settings from version 0.1.0 (one storage location). Read once, upgraded into Profiles, then cleared. ----
    public ProviderKind? Provider { get; set; }
    public string? GitHubOwner { get; set; }
    public string? GitHubRepo { get; set; }
    public string? GitHubPath { get; set; }
    public string? GitHubBranch { get; set; }
    public string? GitHubTokenProtected { get; set; }
    public string? DropboxAppKey { get; set; }
    public string? DropboxPath { get; set; }
    public string? DropboxRefreshTokenProtected { get; set; }
    public string? GoogleClientId { get; set; }
    public string? GoogleClientSecretProtected { get; set; }
    public string? GoogleFileName { get; set; }
    public string? GoogleRefreshTokenProtected { get; set; }
    public string? LocalPath { get; set; }
    public string? QuickUnlockProtected { get; set; }

    /// <summary>Data folder: %PASSWORDVAULT_HOME% if set (portable use), else %APPDATA%\PasswordVault.</summary>
    private static readonly string Dir = Environment.GetEnvironmentVariable("PASSWORDVAULT_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PasswordVault");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly string CacheRoot = Environment.GetEnvironmentVariable("PASSWORDVAULT_HOME") is { Length: > 0 } h
        ? Path.Combine(h, "cache")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PasswordVault", "cache");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PasswordVault.AppSettings.v1");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() },
    };

    [JsonIgnore] public ISecretStore SecretStore => new DpapiSecrets(this);

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            s = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new() : new();
        }
        catch (JsonException) { s = new AppSettings(); }
        if (s.Provider is not null && s.Profiles.Vaults.Count == 0) s.UpgradeFromSingleStorage();
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public static string CachePath(VaultProfile v) => Path.Combine(CacheRoot, $"{v.Id}.json");

    /// <summary>Forgets a vault on this PC: its entry, offline copy and Hello record. Never touches the vault file itself.</summary>
    public async Task RemoveVaultAsync(VaultProfile v)
    {
        Profiles.Vaults.RemoveAll(x => x.Id == v.Id);
        if (Profiles.LastVaultId == v.Id) Profiles.LastVaultId = Profiles.Vaults.FirstOrDefault()?.Id;
        try { File.Delete(CachePath(v)); } catch (IOException) { }
        await HelloUnlock.DisableAsync(this, v);
        Save();
    }

    public void RemoveAccount(StorageAccount a)
    {
        Profiles.Accounts.RemoveAll(x => x.Id == a.Id);
        Secrets.Remove(a.TokenKey);
        Secrets.Remove(a.ClientSecretKey);
        Save();
    }

    public static string? Protect(string? secret) => string.IsNullOrEmpty(secret) ? null :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string? blob)
    {
        if (string.IsNullOrEmpty(blob)) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return ""; }   // copied from another account/PC
    }

    /// <summary>
    /// Version 0.1.0 had one storage location. Turn it into one account plus a vault called "My vault",
    /// carrying over the tokens, the offline copy (including unsynced edits) and Windows Hello unlock.
    /// </summary>
    private void UpgradeFromSingleStorage()
    {
        var kind = Provider!.Value;
        var v = new VaultProfile { Name = "My vault", Kind = kind };
        string oldLocation;
        switch (kind)
        {
            case ProviderKind.GitHub:
            {
                var a = new StorageAccount { Kind = kind, Name = "GitHub" };
                if (GitHubTokenProtected is not null) Secrets[a.TokenKey] = GitHubTokenProtected;
                Profiles.Accounts.Add(a);
                v.AccountId = a.Id;
                v.GitHubOwner = GitHubOwner ?? ""; v.GitHubRepo = GitHubRepo ?? "";
                v.GitHubPath = GitHubPath ?? "vault.pwv"; v.GitHubBranch = GitHubBranch ?? "main";
                oldLocation = $"gh:{v.GitHubOwner}/{v.GitHubRepo}@{v.GitHubBranch}:{v.GitHubPath}";
                break;
            }
            case ProviderKind.Dropbox:
            {
                var a = new StorageAccount { Kind = kind, Name = "Dropbox", DropboxAppKey = DropboxAppKey ?? "" };
                if (DropboxRefreshTokenProtected is not null) Secrets[a.TokenKey] = DropboxRefreshTokenProtected;
                Profiles.Accounts.Add(a);
                v.AccountId = a.Id;
                v.DropboxPath = DropboxPath ?? "/vault.pwv";
                oldLocation = $"dbx:{a.DropboxAppKey}:{v.DropboxPath}";
                break;
            }
            case ProviderKind.GoogleDrive:
            {
                var a = new StorageAccount { Kind = kind, Name = "Google Drive", GoogleClientId = GoogleClientId ?? "" };
                if (GoogleRefreshTokenProtected is not null) Secrets[a.TokenKey] = GoogleRefreshTokenProtected;
                if (GoogleClientSecretProtected is not null) Secrets[a.ClientSecretKey] = GoogleClientSecretProtected;
                Profiles.Accounts.Add(a);
                v.AccountId = a.Id;
                v.GoogleFileName = GoogleFileName ?? "vault.pwv";
                oldLocation = $"gd:{a.GoogleClientId}:{v.GoogleFileName}";
                break;
            }
            default:
                v.LocalPath = LocalPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "vault.pwv");
                oldLocation = $"file:{v.LocalPath}";
                break;
        }
        Profiles.Vaults.Add(v);
        Profiles.LastVaultId = v.Id;

        var oldId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldLocation.ToLowerInvariant())))[..16];
        var oldCache = Path.Combine(CacheRoot, $"{oldId}.json");
        if (File.Exists(oldCache))
        {
            Directory.CreateDirectory(CacheRoot);
            File.Move(oldCache, CachePath(v), overwrite: true);
        }
        if (QuickUnlockProtected is not null) Secrets[v.QuickUnlockKey] = QuickUnlockProtected;
        QuickUnlockOffered.Add(v.Id);   // 0.1.0 already offered it (or the user turned it on)

        Provider = null; GitHubOwner = GitHubRepo = GitHubPath = GitHubBranch = GitHubTokenProtected = null;
        DropboxAppKey = DropboxPath = DropboxRefreshTokenProtected = null;
        GoogleClientId = GoogleClientSecretProtected = GoogleFileName = GoogleRefreshTokenProtected = null;
        LocalPath = QuickUnlockProtected = null;
        Save();
    }

    private sealed class DpapiSecrets(AppSettings s) : ISecretStore
    {
        public Task<string> GetAsync(string key) => Task.FromResult(s.Secrets.TryGetValue(key, out var v) ? Unprotect(v) : "");

        public Task SetAsync(string key, string value)
        {
            if (value == "") s.Secrets.Remove(key); else s.Secrets[key] = Protect(value)!;
            s.Save();
            return Task.CompletedTask;
        }

        public void Remove(string key) { if (s.Secrets.Remove(key)) s.Save(); }
    }
}
