using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PasswordVault.Core.Crypto;

/// <summary>
/// What a device stores to unlock without the master password: the vault key, encrypted ("wrapped") under a key that
/// only the device's secure hardware can use after a biometric / Windows Hello check. Never contains the master password.
/// </summary>
public sealed class QuickUnlockRecord
{
    /// <summary>Re-ask for the master password at least this often so it is not forgotten.</summary>
    public static readonly TimeSpan PasswordReminder = TimeSpan.FromDays(14);

    public string Salt { get; set; } = "";          // vault salt the key belongs to (base64)
    public string Nonce { get; set; } = "";         // IV/nonce used to wrap (base64)
    public string WrappedKey { get; set; } = "";    // wrapped vault key (+ tag) (base64)
    public DateTimeOffset LastPasswordUnlockUtc { get; set; }

    public byte[] SaltBytes => Convert.FromBase64String(Salt);

    public bool PasswordDue(DateTimeOffset now) => now - LastPasswordUnlockUtc > PasswordReminder;

    public string ToJson() => JsonSerializer.Serialize(this);

    public static QuickUnlockRecord? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<QuickUnlockRecord>(json); }
        catch (JsonException) { return null; }
    }

    // ---- Software wrapping, for platforms that hand us a secret (Windows Hello) rather than a hardware cipher ----

    private static readonly byte[] WrapInfo = Encoding.UTF8.GetBytes("PasswordVault quick unlock v1");

    /// <summary>Wraps <paramref name="vaultKey"/> under a key derived (HKDF-SHA256) from <paramref name="secret"/>.</summary>
    public static QuickUnlockRecord Wrap(byte[] vaultKey, byte[] vaultSalt, byte[] secret, DateTimeOffset now)
    {
        var wrapKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, vaultSalt, WrapInfo);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var output = new byte[vaultKey.Length + 16];
            using (var gcm = new AesGcm(wrapKey, 16))
                gcm.Encrypt(nonce, vaultKey, output.AsSpan(0, vaultKey.Length), output.AsSpan(vaultKey.Length), vaultSalt);
            return new QuickUnlockRecord
            {
                Salt = Convert.ToBase64String(vaultSalt), Nonce = Convert.ToBase64String(nonce),
                WrappedKey = Convert.ToBase64String(output), LastPasswordUnlockUtc = now,
            };
        }
        finally { CryptographicOperations.ZeroMemory(wrapKey); }
    }

    /// <summary>Returns the vault key, or null if <paramref name="secret"/> does not match (e.g. the platform key was reset).</summary>
    public byte[]? Unwrap(byte[] secret)
    {
        var salt = SaltBytes;
        var wrapKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, WrapInfo);
        try
        {
            var input = Convert.FromBase64String(WrappedKey);
            if (input.Length <= 16) return null;
            var key = new byte[input.Length - 16];
            using var gcm = new AesGcm(wrapKey, 16);
            gcm.Decrypt(Convert.FromBase64String(Nonce), input.AsSpan(0, key.Length), input.AsSpan(key.Length), key, salt);
            return key;
        }
        catch (Exception ex) when (ex is AuthenticationTagMismatchException or FormatException) { return null; }
        finally { CryptographicOperations.ZeroMemory(wrapKey); }
    }
}
