using System.Text;
using System.Text.Json.Nodes;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;

namespace PasswordVault.Tests;

public class CryptoTests
{
    private static VaultData Sample() => new()
    {
        Entries = { new VaultEntry { Title = "Bank", Username = "alice", Password = "s3cr3t-πß", Notes = "multi\nline" } },
    };

    [Fact]
    public void RoundTrip_PreservesEntries()
    {
        var kdf = KdfParams.CreateDefault();
        var key = VaultCrypto.DeriveKey("correct horse battery staple", kdf);
        var file = VaultCrypto.Encrypt(Sample(), key, kdf);

        var back = VaultCrypto.Decrypt(file, VaultCrypto.DeriveKey("correct horse battery staple", VaultCrypto.ReadKdf(file)));
        var e = Assert.Single(back.Entries);
        Assert.Equal("s3cr3t-πß", e.Password);
        Assert.Equal("multi\nline", e.Notes);
    }

    [Fact]
    public void File_DoesNotContainPlaintext()
    {
        var kdf = KdfParams.CreateDefault();
        var file = VaultCrypto.Encrypt(Sample(), VaultCrypto.DeriveKey("pw-123456789012", kdf), kdf);
        var text = Encoding.UTF8.GetString(file);
        Assert.DoesNotContain("alice", text);
        Assert.DoesNotContain("Bank", text);
    }

    [Fact]
    public void WrongPassword_Throws()
    {
        var kdf = KdfParams.CreateDefault();
        var file = VaultCrypto.Encrypt(Sample(), VaultCrypto.DeriveKey("right password", kdf), kdf);
        Assert.Throws<VaultAuthenticationException>(() =>
            VaultCrypto.Decrypt(file, VaultCrypto.DeriveKey("wrong password", VaultCrypto.ReadKdf(file))));
    }

    [Fact]
    public void TamperedHeader_FailsAuthentication()
    {
        // Lowering the KDF cost in the clear-text header must not go unnoticed (it is bound as AAD).
        var kdf = KdfParams.CreateDefault();
        var key = VaultCrypto.DeriveKey("pw-123456789012", kdf);
        var json = JsonNode.Parse(VaultCrypto.Encrypt(Sample(), key, kdf))!;
        json["Kdf"]!["Iterations"] = kdf.Iterations + 1;
        var tampered = Encoding.UTF8.GetBytes(json.ToJsonString());
        Assert.Throws<VaultAuthenticationException>(() => VaultCrypto.Decrypt(tampered, key));
    }

    [Fact]
    public void TamperedCiphertext_FailsAuthentication()
    {
        var kdf = KdfParams.CreateDefault();
        var key = VaultCrypto.DeriveKey("pw-123456789012", kdf);
        var json = JsonNode.Parse(VaultCrypto.Encrypt(Sample(), key, kdf))!;
        var ct = Convert.FromBase64String(json["Ciphertext"]!.GetValue<string>());
        ct[0] ^= 1;
        json["Ciphertext"] = Convert.ToBase64String(ct);
        Assert.Throws<VaultAuthenticationException>(() => VaultCrypto.Decrypt(Encoding.UTF8.GetBytes(json.ToJsonString()), key));
    }

    [Theory]
    [InlineData(1024, 3)]          // too little memory (downgrade)
    [InlineData(65536, 1)]         // too few passes
    [InlineData(8 * 1024 * 1024, 3)] // absurd memory (DoS)
    public void OutOfRangeKdf_IsRejected(int memKiB, int iterations)
    {
        var kdf = KdfParams.CreateDefault();
        var json = JsonNode.Parse(VaultCrypto.Encrypt(Sample(), VaultCrypto.DeriveKey("pw-123456789012", kdf), kdf))!;
        json["Kdf"]!["MemoryKiB"] = memKiB;
        json["Kdf"]!["Iterations"] = iterations;
        Assert.Throws<VaultFormatException>(() => VaultCrypto.ReadKdf(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [Fact]
    public void NotAVault_IsRejected() =>
        Assert.Throws<VaultFormatException>(() => VaultCrypto.ReadKdf("hello"u8.ToArray()));

    [Fact]
    public void EachEncryption_UsesFreshNonce()
    {
        var kdf = KdfParams.CreateDefault();
        var key = VaultCrypto.DeriveKey("pw-123456789012", kdf);
        var a = JsonNode.Parse(VaultCrypto.Encrypt(Sample(), key, kdf))!["Nonce"]!.GetValue<string>();
        var b = JsonNode.Parse(VaultCrypto.Encrypt(Sample(), key, kdf))!["Nonce"]!.GetValue<string>();
        Assert.NotEqual(a, b);
    }
}

public class GeneratorTests
{
    [Fact]
    public void Generate_HasLengthAndEveryClass()
    {
        for (var i = 0; i < 200; i++)
        {
            var p = PasswordGenerator.Generate(new GeneratorOptions(12));
            Assert.Equal(12, p.Length);
            Assert.Contains(p, char.IsUpper);
            Assert.Contains(p, char.IsLower);
            Assert.Contains(p, char.IsDigit);
            Assert.Contains(p, c => !char.IsLetterOrDigit(c));
        }
    }

    [Fact]
    public void Generate_RespectsExclusions()
    {
        var p = PasswordGenerator.Generate(new GeneratorOptions(200, Symbols: false, AvoidAmbiguous: true));
        Assert.All(p, c => Assert.True(char.IsLetterOrDigit(c) && !"Il1O0o".Contains(c)));
    }

    [Fact]
    public void Generate_NoClasses_Throws() =>
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Generate(new GeneratorOptions(20, false, false, false, false)));

    [Fact]
    public void Entropy_IsReasonable() =>
        Assert.InRange(PasswordGenerator.EntropyBits(new GeneratorOptions(20)), 120, 135);
}
