using System.Text.Json;
using System.Text.Json.Serialization;
using PasswordVault.Core.Storage;

namespace PasswordVault.Core.Profiles;

public enum ProviderKind { GitHub, Dropbox, GoogleDrive, LocalFile }

/// <summary>
/// A connected cloud account (GitHub token, Dropbox app + sign-in, or Google client + sign-in).
/// Any number of vaults can live on one account. Secrets are not stored here but in the platform's
/// secret store under <see cref="TokenKey"/> / <see cref="ClientSecretKey"/>.
/// </summary>
public sealed class StorageAccount
{
    public string Id { get; set; } = NewId();
    public ProviderKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string DropboxAppKey { get; set; } = "";
    public string GoogleClientId { get; set; } = "";

    /// <summary>GitHub access token, or Dropbox / Google refresh token.</summary>
    [JsonIgnore] public string TokenKey => $"account.{Id}.token";
    /// <summary>Google OAuth client secret.</summary>
    [JsonIgnore] public string ClientSecretKey => $"account.{Id}.clientSecret";

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Services offered under "Connect an account". Google Drive is hidden for now: each user would have to set up
    /// their own Google Cloud OAuth app, which proved too hard. The code stays for a future one-click "Sign in with Google".
    /// Existing Google Drive accounts keep working.
    /// </summary>
    public static readonly ProviderKind[] Connectable = [ProviderKind.GitHub, ProviderKind.Dropbox];
    public static string KindName(ProviderKind k) => k switch
    {
        ProviderKind.GitHub => "GitHub", ProviderKind.Dropbox => "Dropbox", ProviderKind.GoogleDrive => "Google Drive", _ => "This device",
    };
}

/// <summary>One vault: a name, where it lives, and (for cloud storage) which account reaches it.</summary>
public sealed class VaultProfile
{
    public string Id { get; set; } = StorageAccount.NewId();
    public string Name { get; set; } = "";
    public ProviderKind Kind { get; set; }
    public string? AccountId { get; set; }

    public string GitHubOwner { get; set; } = "";
    public string GitHubRepo { get; set; } = "";
    public string GitHubPath { get; set; } = "vault.pwv";
    public string GitHubBranch { get; set; } = "main";
    public string DropboxPath { get; set; } = "/vault.pwv";
    public string GoogleFileName { get; set; } = "vault.pwv";
    public string LocalPath { get; set; } = "";

    /// <summary>Where this device keeps the vault's quick-unlock record (wrapped key).</summary>
    [JsonIgnore] public string QuickUnlockKey => $"vault.{Id}.quickUnlock";

    /// <summary>Human description of the location, e.g. "GitHub me/secrets/work.pwv".</summary>
    [JsonIgnore]
    public string Location => Kind switch
    {
        ProviderKind.GitHub => $"GitHub {GitHubOwner}/{GitHubRepo}/{GitHubPath.TrimStart('/')}" + (GitHubBranch is "main" or "" ? "" : $" ({GitHubBranch})"),
        ProviderKind.Dropbox => $"Dropbox {NormalizeDropbox(DropboxPath)}",
        ProviderKind.GoogleDrive => $"Google Drive {GoogleFileName}",
        _ => LocalPath == "" ? "This device" : $"This device: {LocalPath}",
    };

    /// <summary>Identity of the place the file lives, used to stop two vault entries pointing at the same file.</summary>
    public string LocationKey(ProfileStore store) => Kind switch
    {
        ProviderKind.GitHub => $"gh|{GitHubOwner}|{GitHubRepo}|{GitHubBranch}|{GitHubPath.TrimStart('/')}".ToLowerInvariant(),
        ProviderKind.Dropbox => $"dbx|{store.Account(AccountId)?.DropboxAppKey}|{NormalizeDropbox(DropboxPath)}".ToLowerInvariant(),
        ProviderKind.GoogleDrive => $"gd|{store.Account(AccountId)?.GoogleClientId}|{GoogleFileName}".ToLowerInvariant(),
        _ => $"file|{Path.GetFullPath(LocalPath == "" ? "." : LocalPath)}".ToLowerInvariant(),
    };

    public VaultProfile Clone() => (VaultProfile)MemberwiseClone();

    /// <summary>Copies only the location (not id/name) from another profile, for "copy vault to another storage".</summary>
    public void SetLocationFrom(VaultProfile other)
    {
        Kind = other.Kind; AccountId = other.AccountId;
        GitHubOwner = other.GitHubOwner; GitHubRepo = other.GitHubRepo; GitHubPath = other.GitHubPath; GitHubBranch = other.GitHubBranch;
        DropboxPath = other.DropboxPath; GoogleFileName = other.GoogleFileName; LocalPath = other.LocalPath;
    }

    /// <summary>Returns an error message if required location fields are missing.</summary>
    public string? Validate(ProfileStore store)
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Give the vault a name.";
        if (Kind != ProviderKind.LocalFile)
        {
            var account = store.Account(AccountId);
            if (account is null || account.Kind != Kind) return "Choose the account this vault is stored in.";
        }
        return Kind switch
        {
            ProviderKind.GitHub when GitHubOwner.Trim() == "" || GitHubRepo.Trim() == "" => "Enter the repository owner and name.",
            ProviderKind.GitHub when GitHubPath.Trim('/', ' ') == "" => "Enter the file path inside the repository.",
            ProviderKind.Dropbox when DropboxPath.Trim('/', ' ') == "" => "Enter the Dropbox file path.",
            ProviderKind.GoogleDrive when GoogleFileName.Trim() == "" => "Enter the Google Drive file name.",
            ProviderKind.LocalFile when LocalPath.Trim() == "" => "Choose where to save the vault file.",
            _ => null,
        };
    }

    private static string NormalizeDropbox(string p) => "/" + p.Trim().TrimStart('/');
}

/// <summary>All accounts and vaults on this device. Contains no secrets; safe to store as plain JSON.</summary>
public sealed class ProfileStore
{
    public int Version { get; set; } = 1;
    public List<StorageAccount> Accounts { get; set; } = new();
    public List<VaultProfile> Vaults { get; set; } = new();
    public string? LastVaultId { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public StorageAccount? Account(string? id) => id is null ? null : Accounts.FirstOrDefault(a => a.Id == id);
    public VaultProfile? Vault(string? id) => id is null ? null : Vaults.FirstOrDefault(v => v.Id == id);
    public VaultProfile? LastVault => Vault(LastVaultId) ?? Vaults.FirstOrDefault();

    public IEnumerable<VaultProfile> VaultsUsing(StorageAccount a) => Vaults.Where(v => v.AccountId == a.Id);

    /// <summary>Another vault entry already pointing at the same file (excluding <paramref name="self"/>)?</summary>
    public VaultProfile? FindSameLocation(VaultProfile candidate, string? selfId = null)
    {
        var key = candidate.LocationKey(this);
        return Vaults.FirstOrDefault(v => v.Id != selfId && v.LocationKey(this) == key);
    }

    /// <summary>A default name like "GitHub" or "GitHub 2" that no account uses yet.</summary>
    public string SuggestAccountName(ProviderKind kind)
    {
        var baseName = StorageAccount.KindName(kind);
        if (Accounts.All(a => a.Name != baseName)) return baseName;
        for (var i = 2; ; i++) if (Accounts.All(a => a.Name != $"{baseName} {i}")) return $"{baseName} {i}";
    }

    public string SuggestVaultName()
    {
        if (Vaults.Count == 0) return "My vault";
        for (var i = 2; ; i++) if (Vaults.All(v => v.Name != $"Vault {i}")) return $"Vault {i}";
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ProfileStore FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new ProfileStore();
        try { return JsonSerializer.Deserialize<ProfileStore>(json, Json) ?? new ProfileStore(); }
        catch (JsonException) { return new ProfileStore(); }
    }
}

/// <summary>Platform secret storage (Windows: DPAPI; Android: Keystore-backed SecureStorage).</summary>
public interface ISecretStore
{
    Task<string> GetAsync(string key);   // "" when missing
    Task SetAsync(string key, string value);
    void Remove(string key);
}

public static class StorageFactory
{
    /// <summary>Builds the storage backend for a vault, or explains what is missing.</summary>
    public static async Task<(IVaultStorage? Storage, string? Error)> CreateAsync(VaultProfile v, ProfileStore store, ISecretStore secrets)
    {
        if (v.Kind == ProviderKind.LocalFile)
            return v.LocalPath == "" ? (null, "This vault has no file location.") : (new LocalFileStorage(v.LocalPath), null);

        var a = store.Account(v.AccountId);
        if (a is null || a.Kind != v.Kind) return (null, "This vault's storage account was removed. Connect the account again and edit the vault.");
        var token = await secrets.GetAsync(a.TokenKey);
        if (token == "") return (null, $"The {a.Name} account is not connected on this device. Open Manage vaults → Accounts and connect it again.");

        return v.Kind switch
        {
            ProviderKind.GitHub => (new GitHubStorage(v.GitHubOwner, v.GitHubRepo, v.GitHubPath, v.GitHubBranch, token), null),
            ProviderKind.Dropbox => (new DropboxStorage(a.DropboxAppKey, token, v.DropboxPath), null),
            ProviderKind.GoogleDrive => (new GoogleDriveStorage(a.GoogleClientId, await secrets.GetAsync(a.ClientSecretKey), token, v.GoogleFileName), null),
            _ => (null, "Unknown storage type."),
        };
    }
}
