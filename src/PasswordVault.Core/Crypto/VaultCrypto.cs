using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;
using PasswordVault.Core.Model;

namespace PasswordVault.Core.Crypto;

/// <summary>Argon2id parameters stored in the clear in the vault header.</summary>
public sealed record KdfParams(int MemoryKiB, int Iterations, int Parallelism, byte[] Salt)
{
    public const int SaltSize = 16;

    /// <summary>OWASP-recommended Argon2id baseline, raised: 64 MiB, 3 passes, 4 lanes.</summary>
    public static KdfParams CreateDefault() =>
        new(64 * 1024, 3, 4, RandomNumberGenerator.GetBytes(SaltSize));

    public bool SameAs(KdfParams other) =>
        MemoryKiB == other.MemoryKiB && Iterations == other.Iterations &&
        Parallelism == other.Parallelism && CryptographicOperations.FixedTimeEquals(Salt, other.Salt);
}

public sealed class VaultFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Wrong master password, or the file was tampered with (GCM cannot tell the two apart).</summary>
public sealed class VaultAuthenticationException() : Exception("Wrong master password, or the vault file has been modified.");

/// <summary>
/// Vault file = JSON envelope. Everything except the ciphertext is bound into the AES-GCM
/// associated data, so KDF parameters cannot be silently downgraded.
/// </summary>
public static class VaultCrypto
{
    public const string Magic = "PWVAULT";
    public const int FormatVersion = 1;
    private const int KeySize = 32, NonceSize = 12, TagSize = 16;

    // Refuse absurd parameters from a hostile file (DoS) or weak ones (downgrade).
    private const int MinMemoryKiB = 19 * 1024, MaxMemoryKiB = 1024 * 1024, MinIterations = 2, MaxIterations = 20;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static byte[] DeriveKey(string password, KdfParams kdf)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var pwBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(pwBytes)
            {
                Salt = kdf.Salt,
                MemorySize = kdf.MemoryKiB,
                Iterations = kdf.Iterations,
                DegreeOfParallelism = kdf.Parallelism,
            };
            return argon.GetBytes(KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pwBytes);
        }
    }

    public static byte[] Encrypt(VaultData data, byte[] key, KdfParams kdf)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagSize];
            using (var gcm = new AesGcm(key, TagSize))
                gcm.Encrypt(nonce, plaintext, ciphertext, tag, Aad(kdf));

            var envelope = new Envelope
            {
                Format = Magic,
                Version = FormatVersion,
                Kdf = new EnvelopeKdf
                {
                    Algorithm = "argon2id",
                    MemoryKiB = kdf.MemoryKiB,
                    Iterations = kdf.Iterations,
                    Parallelism = kdf.Parallelism,
                    Salt = Convert.ToBase64String(kdf.Salt),
                },
                Cipher = "AES-256-GCM",
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(ciphertext),
                Tag = Convert.ToBase64String(tag),
            };
            return JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Reads the clear-text header so the key can be derived before decrypting.</summary>
    public static KdfParams ReadKdf(byte[] file) => ToKdf(Parse(file));

    public static VaultData Decrypt(byte[] file, byte[] key)
    {
        var env = Parse(file);
        var kdf = ToKdf(env);
        byte[] nonce, ciphertext, tag;
        try
        {
            nonce = Convert.FromBase64String(env.Nonce!);
            ciphertext = Convert.FromBase64String(env.Ciphertext!);
            tag = Convert.FromBase64String(env.Tag!);
        }
        catch (FormatException ex) { throw new VaultFormatException("Vault file is corrupt.", ex); }
        if (nonce.Length != NonceSize || tag.Length != TagSize)
            throw new VaultFormatException("Vault file is corrupt.");

        var plaintext = new byte[ciphertext.Length];
        try
        {
            using (var gcm = new AesGcm(key, TagSize))
                gcm.Decrypt(nonce, ciphertext, tag, plaintext, Aad(kdf));
            return JsonSerializer.Deserialize<VaultData>(plaintext, Json) ?? new VaultData();
        }
        catch (AuthenticationTagMismatchException) { throw new VaultAuthenticationException(); }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] Aad(KdfParams kdf) => Encoding.UTF8.GetBytes(
        $"{Magic}|{FormatVersion}|argon2id|{kdf.MemoryKiB}|{kdf.Iterations}|{kdf.Parallelism}|{Convert.ToBase64String(kdf.Salt)}|AES-256-GCM");

    private static Envelope Parse(byte[] file)
    {
        Envelope? env;
        try { env = JsonSerializer.Deserialize<Envelope>(file, Json); }
        catch (JsonException ex) { throw new VaultFormatException("Not a vault file.", ex); }
        if (env is null || env.Format != Magic) throw new VaultFormatException("Not a vault file.");
        if (env.Version != FormatVersion) throw new VaultFormatException($"Unsupported vault version {env.Version}.");
        if (env.Cipher != "AES-256-GCM" || env.Kdf?.Algorithm != "argon2id")
            throw new VaultFormatException("Unsupported vault algorithms.");
        return env;
    }

    private static KdfParams ToKdf(Envelope env)
    {
        var k = env.Kdf!;
        if (k.MemoryKiB is < MinMemoryKiB or > MaxMemoryKiB || k.Iterations is < MinIterations or > MaxIterations ||
            k.Parallelism is < 1 or > 16)
            throw new VaultFormatException("Vault key-derivation parameters are out of the allowed range.");
        byte[] salt;
        try { salt = Convert.FromBase64String(k.Salt ?? ""); }
        catch (FormatException ex) { throw new VaultFormatException("Vault file is corrupt.", ex); }
        if (salt.Length < KdfParams.SaltSize) throw new VaultFormatException("Vault salt is too short.");
        return new KdfParams(k.MemoryKiB, k.Iterations, k.Parallelism, salt);
    }

    private sealed class Envelope
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public EnvelopeKdf? Kdf { get; set; }
        public string? Cipher { get; set; }
        public string? Nonce { get; set; }
        public string? Ciphertext { get; set; }
        public string? Tag { get; set; }
    }

    private sealed class EnvelopeKdf
    {
        public string? Algorithm { get; set; }
        public int MemoryKiB { get; set; }
        public int Iterations { get; set; }
        public int Parallelism { get; set; }
        public string? Salt { get; set; }
    }
}
