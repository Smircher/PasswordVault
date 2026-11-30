using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;
using PasswordVault.Core.Storage;

namespace PasswordVault.Core.Sync;

public enum SyncState { Synced, LocalOnly, Offline }

public sealed record SyncResult(SyncState State, string Message, bool MergedRemoteChanges = false);

/// <summary>
/// An unlocked vault. Holds the derived key (never the master password), keeps an encrypted
/// offline copy on disk, and pushes changes to cloud storage, merging when another device got there first.
/// </summary>
public sealed class VaultSession : IDisposable
{
    private IVaultStorage _storage;
    private readonly string _cachePath;
    private byte[] _key;
    private KdfParams _kdf;
    private string? _revision;      // last remote revision this copy is based on
    private bool _pendingUpload;    // local changes not yet in the cloud
    private bool _disposed;

    public VaultData Data { get; private set; }
    public IVaultStorage Storage => _storage;
    public bool HasPendingUpload => _pendingUpload;

    private VaultSession(IVaultStorage storage, string cachePath, byte[] key, KdfParams kdf, VaultData data,
        string? revision, bool pending)
    {
        _storage = storage; _cachePath = cachePath; _key = key; _kdf = kdf;
        Data = data; _revision = revision; _pendingUpload = pending;
    }

    /// <summary>Does a vault already exist (remotely, or in the offline cache)?</summary>
    public static async Task<bool> ExistsAsync(IVaultStorage storage, string cachePath, CancellationToken ct = default)
    {
        try { return await storage.DownloadAsync(ct) is not null; }
        catch (Exception ex) when (IsOffline(ex)) { return File.Exists(cachePath); }
    }

    public static async Task<VaultSession> CreateAsync(IVaultStorage storage, string cachePath, string masterPassword,
        CancellationToken ct = default)
    {
        var kdf = KdfParams.CreateDefault();
        var key = await Task.Run(() => VaultCrypto.DeriveKey(masterPassword, kdf), ct);
        var session = new VaultSession(storage, cachePath, key, kdf, new VaultData(), null, pending: true);
        await session.SaveAsync(ct);
        return session;
    }

    /// <summary>Downloads (or falls back to the offline copy) and decrypts. Throws VaultAuthenticationException on a wrong password.</summary>
    public static Task<(VaultSession Session, SyncResult Result)> OpenAsync(IVaultStorage storage, string cachePath,
        string masterPassword, CancellationToken ct = default) =>
        OpenCoreAsync(storage, cachePath, PasswordKey(masterPassword, ct), ct);

    /// <summary>
    /// Opens with a key saved by quick unlock (biometrics / Windows Hello) instead of the master password.
    /// <paramref name="keySalt"/> is the vault salt the key was saved for; if the vault has since been re-keyed
    /// (master password changed anywhere) this throws <see cref="QuickUnlockOutdatedException"/>.
    /// </summary>
    public static Task<(VaultSession Session, SyncResult Result)> OpenWithKeyAsync(IVaultStorage storage, string cachePath,
        byte[] key, byte[] keySalt, CancellationToken ct = default) =>
        OpenCoreAsync(storage, cachePath, kdf =>
        {
            if (!CryptographicOperations.FixedTimeEquals(kdf.Salt, keySalt)) throw new QuickUnlockOutdatedException();
            return Task.FromResult(key.ToArray());
        }, ct);

    /// <summary>
    /// Copies the vault to <paramref name="target"/> and reads the copy back, decrypting it to prove it is intact.
    /// <paramref name="useCopy"/> true: from now on this vault is used from the target (the original file is left
    /// untouched). False: the copy is only a backup snapshot and the vault keeps being used from where it is.
    /// Never overwrites an existing file at the target.
    /// </summary>
    public async Task<SyncResult> CopyToAsync(IVaultStorage target, bool useCopy, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var blob = VaultCrypto.Encrypt(Data, _key, _kdf);
        try { await target.UploadAsync(blob, expectedRevision: null, ct); }
        catch (StorageConflictException)
        {
            throw new StorageException("There is already a vault file at the new location. Choose a different file name or path.");
        }

        var check = await target.DownloadAsync(ct)
                    ?? throw new StorageException("The copy could not be read back from the new storage, so nothing was changed.");
        VaultData copy;
        try { copy = VaultCrypto.Decrypt(check.Data, _key); }
        catch (Exception ex) when (ex is VaultAuthenticationException or VaultFormatException)
        {
            throw new StorageException("The copy at the new location is damaged, so nothing was changed.", ex);
        }
        if (copy.Entries.Count != Data.Entries.Count)
            throw new StorageException("The copy at the new location does not match, so nothing was changed.");

        var from = _storage.DisplayName;
        if (!useCopy)
            return new SyncResult(SyncState.Synced, $"Backup copy saved to {target.DisplayName}. You're still using the vault at {from}.");

        _storage = target;
        _revision = check.Revision;
        _pendingUpload = false;
        WriteCache(check.Data);
        return new SyncResult(SyncState.Synced, $"Copied to {target.DisplayName} and now using it. The original at {from} was left as it was.");
    }

    /// <summary>A copy of the vault key, for quick unlock to wrap with a hardware-bound key. Caller must wipe it.</summary>
    public byte[] ExportKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _key.ToArray();
    }

    /// <summary>Salt of the current key; identifies which master password a saved quick-unlock key belongs to.</summary>
    public byte[] KeySalt => _kdf.Salt.ToArray();

    private static Func<KdfParams, Task<byte[]>> PasswordKey(string password, CancellationToken ct) =>
        kdf => Task.Run(() => VaultCrypto.DeriveKey(password, kdf), ct);

    private static async Task<(VaultSession Session, SyncResult Result)> OpenCoreAsync(IVaultStorage storage, string cachePath,
        Func<KdfParams, Task<byte[]>> keyFor, CancellationToken ct)
    {
        var cache = OfflineCache.Load(cachePath);
        RemoteBlob? remote;
        try
        {
            remote = await storage.DownloadAsync(ct);
        }
        catch (Exception ex) when (IsOffline(ex) && cache is not null)
        {
            var (k, kdf, d) = await DecryptAsync(cache.Data, keyFor);
            var s = new VaultSession(storage, cachePath, k, kdf, d, cache.Revision, cache.Pending);
            return (s, new SyncResult(SyncState.Offline, "Offline – showing the copy saved on this computer."));
        }

        if (remote is null)
            throw new StorageException("No vault was found in this storage location.");

        var (key, remoteKdf, data) = await DecryptAsync(remote.Data, keyFor);
        var session = new VaultSession(storage, cachePath, key, remoteKdf, data, remote.Revision, pending: false);

        // Unsynced edits made offline last time: fold them in and push.
        if (cache is { Pending: true })
        {
            try
            {
                var cached = VaultCrypto.Decrypt(cache.Data, key);
                session.Data = VaultMerger.Merge(cached, data);
                session._pendingUpload = true;
                var r = await session.SaveAsync(ct);
                return (session, r with { Message = "Uploaded changes made while offline. " + r.Message });
            }
            catch (VaultAuthenticationException)
            {
                // Offline copy was encrypted under an older master password; it cannot be merged with this key.
                return (session, new SyncResult(SyncState.Synced,
                    "Offline changes from an older master password could not be merged and were discarded."));
            }
        }

        session.WriteCache();
        return (session, new SyncResult(SyncState.Synced, $"Synced with {storage.DisplayName}."));
    }

    /// <summary>Encrypts, saves the offline copy, then uploads. Never throws for connectivity problems.</summary>
    public async Task<SyncResult> SaveAsync(CancellationToken ct = default)
    {
        _pendingUpload = true;
        WriteCache();
        var merged = false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);   // never encrypt with a wiped key
            var blob = VaultCrypto.Encrypt(Data, _key, _kdf);
            try
            {
                _revision = await _storage.UploadAsync(blob, _revision, ct);
                _pendingUpload = false;
                WriteCache(blob);
                return new SyncResult(SyncState.Synced,
                    merged ? "Merged changes from another device and synced." : $"Synced with {_storage.DisplayName}.", merged);
            }
            catch (StorageConflictException)
            {
                var remote = await _storage.DownloadAsync(ct);
                if (remote is null) { _revision = null; continue; }   // deleted remotely: recreate
                var remoteKdf = VaultCrypto.ReadKdf(remote.Data);
                if (!remoteKdf.SameAs(_kdf)) throw new MasterPasswordChangedException();
                Data = VaultMerger.Merge(Data, VaultCrypto.Decrypt(remote.Data, _key));
                _revision = remote.Revision;
                merged = true;
                WriteCache();
            }
            catch (Exception ex) when (IsOffline(ex))
            {
                return new SyncResult(SyncState.Offline, "Offline – saved on this computer; will sync when back online.");
            }
        }
        throw new StorageException("Could not sync: the vault keeps changing on another device. Try again.");
    }

    /// <summary>Pulls remote changes without local edits.</summary>
    public async Task<SyncResult> RefreshAsync(CancellationToken ct = default)
    {
        if (_pendingUpload) return await SaveAsync(ct);
        try
        {
            var remote = await _storage.DownloadAsync(ct);
            if (remote is null) return await SaveAsync(ct);
            if (remote.Revision == _revision) return new SyncResult(SyncState.Synced, "Up to date.");
            if (!VaultCrypto.ReadKdf(remote.Data).SameAs(_kdf)) throw new MasterPasswordChangedException();
            Data = VaultMerger.Merge(Data, VaultCrypto.Decrypt(remote.Data, _key));
            _revision = remote.Revision;
            WriteCache();
            return new SyncResult(SyncState.Synced, "Pulled changes from another device.", true);
        }
        catch (Exception ex) when (IsOffline(ex))
        {
            return new SyncResult(SyncState.Offline, "Offline – could not check for changes.");
        }
    }

    /// <summary>Re-encrypts everything under a new master password with a fresh salt.</summary>
    public async Task<SyncResult> ChangeMasterPasswordAsync(string newPassword, CancellationToken ct = default)
    {
        var kdf = KdfParams.CreateDefault();
        var key = await Task.Run(() => VaultCrypto.DeriveKey(newPassword, kdf), ct);
        // Pull first so no other device's changes are lost when the old key stops working.
        await RefreshAsync(ct);
        CryptographicOperations.ZeroMemory(_key);
        _key = key; _kdf = kdf;
        return await SaveAsync(ct);
    }

    /// <summary>
    /// After <see cref="MasterPasswordChangedException"/>: unlock the remote copy with the new password,
    /// merge the edits still held here, and continue under the new key. Nothing local is lost.
    /// </summary>
    public async Task<SyncResult> AdoptRemotePasswordAsync(string newPassword, CancellationToken ct = default)
    {
        var remote = await _storage.DownloadAsync(ct) ?? throw new StorageException("The vault is no longer in cloud storage.");
        var (key, kdf, remoteData) = await DecryptAsync(remote.Data, PasswordKey(newPassword, ct));
        CryptographicOperations.ZeroMemory(_key);
        _key = key; _kdf = kdf;
        Data = VaultMerger.Merge(Data, remoteData);
        _revision = remote.Revision;
        return await SaveAsync(ct);
    }

    public void Dispose()
    {
        _disposed = true;
        CryptographicOperations.ZeroMemory(_key);
        Data = new VaultData();
    }

    private void WriteCache(byte[]? blob = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        blob ??= VaultCrypto.Encrypt(Data, _key, _kdf);
        OfflineCache.Save(_cachePath, new OfflineCache(blob, _revision, _pendingUpload));
    }

    private static async Task<(byte[] Key, KdfParams Kdf, VaultData Data)> DecryptAsync(byte[] file,
        Func<KdfParams, Task<byte[]>> keyFor)
    {
        var kdf = VaultCrypto.ReadKdf(file);
        var key = await keyFor(kdf);
        try { return (key, kdf, VaultCrypto.Decrypt(file, key)); }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
    }

    internal static bool IsOffline(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false } or IOException;
}

/// <summary>Encrypted copy of the vault on this computer, for offline use. Contains only ciphertext.</summary>
internal sealed record OfflineCache(byte[] Data, string? Revision, bool Pending)
{
    public static OfflineCache? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllBytes(path));
            return dto?.Data is null ? null : new OfflineCache(Convert.FromBase64String(dto.Data), dto.Revision, dto.Pending);
        }
        catch (Exception ex) when (ex is JsonException or FormatException) { return null; }
    }

    public static void Save(string path, OfflineCache c)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Dto { Data = Convert.ToBase64String(c.Data), Revision = c.Revision, Pending = c.Pending });
        AtomicFile.Write(path, bytes);
    }

    private sealed class Dto
    {
        public string? Data { get; set; }
        public string? Revision { get; set; }
        public bool Pending { get; set; }
    }
}

/// <summary>Another device re-encrypted the vault under a new master password.</summary>
public sealed class MasterPasswordChangedException()
    : Exception("The master password was changed on another device. Enter the new master password to keep syncing.");
/// <summary>The saved quick-unlock key belongs to an older master password; the user must unlock with the password.</summary>
public sealed class QuickUnlockOutdatedException()
    : Exception("The master password was changed, so quick unlock was turned off. Unlock with your master password, then turn it on again.");