using System.Security.Cryptography;
using System.Text;
using PasswordVault.Core.Storage;

namespace PasswordVault.Mobile;

public enum ProviderKind { GitHub, Dropbox, GoogleDrive, LocalFile }

/// <summary>
/// Connection settings. Non-secret values go in Preferences; tokens go in SecureStorage, which on Android is
/// encrypted with a key held in the Android Keystore. Tokens only grant access to the encrypted vault file.
/// </summary>
public sealed class MobileSettings
{
    public ProviderKind? Provider { get; set; }
    public string GitHubOwner { get; set; } = "";
    public string GitHubRepo { get; set; } = "";
    public string GitHubPath { get; set; } = "vault.pwv";
    public string GitHubBranch { get; set; } = "main";
    public string DropboxAppKey { get; set; } = "";
    public string DropboxPath { get; set; } = "/vault.pwv";
    public string GoogleClientId { get; set; } = "";
    public string GoogleFileName { get; set; } = "vault.pwv";
    public int LockAfterSeconds { get; set; } = 30;
    public int ClipboardClearSeconds { get; set; } = 20;

    // Secrets: only held in memory while being edited/used.
    public string GitHubToken { get; set; } = "";
    public string DropboxRefreshToken { get; set; } = "";
    public string GoogleClientSecret { get; set; } = "";
    public string GoogleRefreshToken { get; set; } = "";

    public static async Task<MobileSettings> LoadAsync()
    {
        var s = new MobileSettings
        {
            Provider = Preferences.Get("provider", -1) is var p and >= 0 ? (ProviderKind)p : null,
            GitHubOwner = Preferences.Get("gh.owner", ""),
            GitHubRepo = Preferences.Get("gh.repo", ""),
            GitHubPath = Preferences.Get("gh.path", "vault.pwv"),
            GitHubBranch = Preferences.Get("gh.branch", "main"),
            DropboxAppKey = Preferences.Get("dbx.key", ""),
            DropboxPath = Preferences.Get("dbx.path", "/vault.pwv"),
            GoogleClientId = Preferences.Get("g.id", ""),
            GoogleFileName = Preferences.Get("g.file", "vault.pwv"),
            LockAfterSeconds = Preferences.Get("lockAfter", 30),
            ClipboardClearSeconds = Preferences.Get("clipClear", 20),
        };
        s.GitHubToken = await Secret("gh.token");
        s.DropboxRefreshToken = await Secret("dbx.refresh");
        s.GoogleClientSecret = await Secret("g.secret");
        s.GoogleRefreshToken = await Secret("g.refresh");
        return s;
    }

    public async Task SaveAsync()
    {
        Preferences.Set("provider", Provider is { } p ? (int)p : -1);
        Preferences.Set("gh.owner", GitHubOwner); Preferences.Set("gh.repo", GitHubRepo);
        Preferences.Set("gh.path", GitHubPath); Preferences.Set("gh.branch", GitHubBranch);
        Preferences.Set("dbx.key", DropboxAppKey); Preferences.Set("dbx.path", DropboxPath);
        Preferences.Set("g.id", GoogleClientId); Preferences.Set("g.file", GoogleFileName);
        Preferences.Set("lockAfter", LockAfterSeconds); Preferences.Set("clipClear", ClipboardClearSeconds);
        await SetSecret("gh.token", GitHubToken);
        await SetSecret("dbx.refresh", DropboxRefreshToken);
        await SetSecret("g.secret", GoogleClientSecret);
        await SetSecret("g.refresh", GoogleRefreshToken);
    }

    public (IVaultStorage? Storage, string? Error) CreateStorage() => Provider switch
    {
        ProviderKind.GitHub when GitHubToken != "" && GitHubOwner != "" && GitHubRepo != "" =>
            (new GitHubStorage(GitHubOwner, GitHubRepo, GitHubPath, GitHubBranch, GitHubToken), null),
        ProviderKind.Dropbox when DropboxRefreshToken != "" && DropboxAppKey != "" =>
            (new DropboxStorage(DropboxAppKey, DropboxRefreshToken, DropboxPath), null),
        ProviderKind.GoogleDrive when GoogleRefreshToken != "" && GoogleClientId != "" =>
            (new GoogleDriveStorage(GoogleClientId, GoogleClientSecret, GoogleRefreshToken, GoogleFileName), null),
        ProviderKind.LocalFile => (new LocalFileStorage(Path.Combine(FileSystem.AppDataDirectory, "vault.pwv")), null),
        null => (null, "Choose where your vault is stored."),
        _ => (null, "Storage is not connected. Open storage settings and connect again."),
    };

    /// <summary>Encrypted offline copy in app-private storage, one per storage location.</summary>
    public string CachePath
    {
        get
        {
            var location = Provider switch
            {
                ProviderKind.GitHub => $"gh:{GitHubOwner}/{GitHubRepo}@{GitHubBranch}:{GitHubPath}",
                ProviderKind.Dropbox => $"dbx:{DropboxAppKey}:{DropboxPath}",
                ProviderKind.GoogleDrive => $"gd:{GoogleClientId}:{GoogleFileName}",
                _ => "file:local",
            };
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(location.ToLowerInvariant())))[..16];
            return Path.Combine(FileSystem.AppDataDirectory, "cache", $"{id}.json");
        }
    }

    private static async Task<string> Secret(string key)
    {
        try { return await SecureStorage.Default.GetAsync(key) ?? ""; }
        catch (Exception) { return ""; }   // Keystore key lost (e.g. restored to a new phone): user reconnects
    }

    private static async Task SetSecret(string key, string value)
    {
        if (value == "") SecureStorage.Default.Remove(key);
        else await SecureStorage.Default.SetAsync(key, value);
    }
}
