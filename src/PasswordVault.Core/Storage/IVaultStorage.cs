namespace PasswordVault.Core.Storage;

/// <summary>The encrypted vault bytes plus an opaque provider revision (GitHub sha, Dropbox rev, Drive version...).</summary>
public sealed record RemoteBlob(byte[] Data, string Revision);

/// <summary>
/// Somewhere the encrypted vault file lives. Providers only ever see ciphertext.
/// Uploads are conditional on the revision last seen so two devices cannot silently overwrite each other.
/// </summary>
public interface IVaultStorage
{
    string DisplayName { get; }

    /// <summary>Returns null when no vault exists there yet.</summary>
    Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default);

    /// <summary>
    /// Writes the vault. <paramref name="expectedRevision"/> null means "create; fail if it exists".
    /// Throws <see cref="StorageConflictException"/> when the remote copy changed since that revision.
    /// Returns the new revision.
    /// </summary>
    Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default);
}

public sealed class StorageConflictException(string message = "The vault was changed on another device.") : Exception(message);

/// <summary>Credentials were rejected or revoked; the user has to reconnect the provider.</summary>
public sealed class StorageAuthException(string message) : Exception(message);

/// <summary>Any other provider error, with the provider's message.</summary>
public sealed class StorageException(string message, Exception? inner = null) : Exception(message, inner);
