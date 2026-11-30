using System.Security.Cryptography;

namespace PasswordVault.Core.Storage;

/// <summary>A vault file on disk (also usable with a folder synced by a desktop client). Revision = SHA-256 of the bytes.</summary>
public sealed class LocalFileStorage(string path) : IVaultStorage
{
    public string Path { get; } = path;
    public string DisplayName => $"Local file: {Path}";

    public async Task<RemoteBlob?> DownloadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(Path)) return null;
        var data = await File.ReadAllBytesAsync(Path, ct);
        return new RemoteBlob(data, Hash(data));
    }

    public async Task<string> UploadAsync(byte[] data, string? expectedRevision, CancellationToken ct = default)
    {
        if (File.Exists(Path))
        {
            var current = Hash(await File.ReadAllBytesAsync(Path, ct));
            if (expectedRevision != current) throw new StorageConflictException();
        }
        else if (expectedRevision is not null)
        {
            throw new StorageConflictException("The vault file was deleted or moved.");
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        await AtomicFile.WriteAsync(Path, data, ct);
        return Hash(data);
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}

internal static class AtomicFile
{
    /// <summary>Write to a temp file then rename, so a crash never leaves a half-written vault.</summary>
    public static async Task WriteAsync(string path, byte[] data, CancellationToken ct)
    {
        var tmp = path + ".tmp";
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await fs.WriteAsync(data, ct);
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Synchronous variant. Never block on the async one: that deadlocks on a UI thread.</summary>
    public static void Write(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            fs.Write(data);
        File.Move(tmp, path, overwrite: true);
    }
}
