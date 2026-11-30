using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PasswordVault.Core.Storage;

namespace PasswordVault.App;

public enum ProviderKind { GitHub, Dropbox, GoogleDrive, LocalFile }

/// <summary>
/// Per-user app settings in %APPDATA%\PasswordVault\settings.json. Cloud tokens are encrypted with Windows DPAPI
/// (bound to this Windows account) — they grant access to the encrypted vault file, never to its contents.
/// </summary>
public sealed class AppSettings
{
    public ProviderKind? Provider { get; set; }

    public string GitHubOwner { get; set; } = "";
    public string GitHubRepo { get; set; } = "";
    public string GitHubPath { get; set; } = "vault.pwv";
    public string GitHubBranch { get; set; } = "main";
    public string? GitHubTokenProtected { get; set; }

    public string DropboxAppKey { get; set; } = "";
    public string DropboxPath { get; set; } = "/vault.pwv";
    public string? DropboxRefreshTokenProtected { get; set; }

    public string GoogleClientId { get; set; } = "";
    public string? GoogleClientSecretProtected { get; set; }
    public string GoogleFileName { get; set; } = "vault.pwv";
    public string? GoogleRefreshTokenProtected { get; set; }

    public string LocalPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "vault.pwv");

    /// <summary>Windows Hello quick-unlock record (wrapped vault key), DPAPI-protected. Null when Hello unlock is off.</summary>
    public string? QuickUnlockProtected { get; set; }
    public bool QuickUnlockOffered { get; set; }

    public int AutoLockMinutes { get; set; } = 5;
    public int ClipboardClearSeconds { get; set; } = 20;

    /// <summary>Data folder: %PASSWORDVAULT_HOME% if set (portable use), else %APPDATA%\PasswordVault.</summary>
    private static readonly string Dir = Environment.GetEnvironmentVariable("PASSWORDVAULT_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PasswordVault");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PasswordVault.AppSettings.v1");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (JsonException) { }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!;

    public static string? Protect(string? secret) => string.IsNullOrEmpty(secret) ? null :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string? blob)
    {
        if (string.IsNullOrEmpty(blob)) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException) { return ""; }   // copied from another account/PC: must reconnect
    }

    /// <summary>Builds the storage backend, or returns an error describing what is missing.</summary>
    public (IVaultStorage? Storage, string? Error) CreateStorage() => Provider switch
    {
        ProviderKind.GitHub when Unprotect(GitHubTokenProtected) is { Length: > 0 } token &&
                                 GitHubOwner != "" && GitHubRepo != "" =>
            (new GitHubStorage(GitHubOwner, GitHubRepo, GitHubPath, GitHubBranch, token), null),
        ProviderKind.Dropbox when Unprotect(DropboxRefreshTokenProtected) is { Length: > 0 } rt && DropboxAppKey != "" =>
            (new DropboxStorage(DropboxAppKey, rt, DropboxPath), null),
        ProviderKind.GoogleDrive when Unprotect(GoogleRefreshTokenProtected) is { Length: > 0 } rt && GoogleClientId != "" =>
            (new GoogleDriveStorage(GoogleClientId, Unprotect(GoogleClientSecretProtected), rt, GoogleFileName), null),
        ProviderKind.LocalFile when LocalPath != "" => (new LocalFileStorage(LocalPath), null),
        null => (null, "Choose where to store your vault."),
        _ => (null, "Storage is not connected. Open storage settings and connect again."),
    };

    /// <summary>Encrypted offline copy, one per storage location.</summary>
    public string CachePath
    {
        get
        {
            var location = Provider switch
            {
                ProviderKind.GitHub => $"gh:{GitHubOwner}/{GitHubRepo}@{GitHubBranch}:{GitHubPath}",
                ProviderKind.Dropbox => $"dbx:{DropboxAppKey}:{DropboxPath}",
                ProviderKind.GoogleDrive => $"gd:{GoogleClientId}:{GoogleFileName}",
                _ => $"file:{LocalPath}",
            };
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(location.ToLowerInvariant())))[..16];
            var root = Environment.GetEnvironmentVariable("PASSWORDVAULT_HOME") is { Length: > 0 } home
                ? home
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PasswordVault");
            return Path.Combine(root, "cache", $"{id}.json");
        }
    }
}
