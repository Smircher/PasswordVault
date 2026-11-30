using Android.Security.Keystore;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using AndroidX.Fragment.App;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Profiles;
using PasswordVault.Core.Sync;

namespace PasswordVault.Mobile.Services;

/// <summary>
/// Fingerprint / face unlock. The vault key is encrypted with an AES key that lives in the Android Keystore
/// (in secure hardware where available) and can only be used right after a strong biometric check.
/// Enrolling a new fingerprint or face permanently invalidates that key, so a newly added biometric cannot unlock the vault.
/// </summary>
public static class BiometricUnlock
{
    private const string Alias = "passwordvault.quickunlock.v1";
    // One Keystore key for all vaults; each vault stores its own wrapped key under VaultProfile.QuickUnlockKey.
    private const string Transformation = "AES/GCM/NoPadding";

    private static int Strong => BiometricManager.Authenticators.BiometricStrong;

    /// <summary>The device has strong biometrics set up (fingerprint, or face on phones where face counts as strong).</summary>
    public static bool IsAvailable =>
        BiometricManager.From(Platform.AppContext).CanAuthenticate(Strong) == BiometricManager.BiometricSuccess;

    public static async Task<QuickUnlockRecord?> LoadAsync(VaultProfile v)
    {
        try { return QuickUnlockRecord.FromJson(await SecureStorage.Default.GetAsync(v.QuickUnlockKey)); }
        catch (Exception) { return null; }
    }

    /// <summary>Turns biometric unlock off for one vault. The shared Keystore key is deleted once no vault uses it.</summary>
    public static async Task DisableAsync(VaultProfile v)
    {
        SecureStorage.Default.Remove(v.QuickUnlockKey);
        foreach (var x in Profiles.Store.Vaults)
            if (x.Id != v.Id && await Profiles.Secrets.GetAsync(x.QuickUnlockKey) != "") return;   // another vault still uses the key
        DeleteKey();
    }

    /// <summary>The Keystore key became unusable (biometrics changed): every vault's record is useless now.</summary>
    public static void DisableAll()
    {
        foreach (var x in Profiles.Store.Vaults) SecureStorage.Default.Remove(x.QuickUnlockKey);
        DeleteKey();
    }

    private static void DeleteKey()
    {
        try
        {
            var ks = KeyStore.GetInstance("AndroidKeyStore")!;
            ks.Load(null);
            if (ks.ContainsAlias(Alias)) ks.DeleteEntry(Alias);
        }
        catch (Exception) { }
    }

    /// <summary>Asks for a biometric, then stores the vault key wrapped by the Keystore key. False if the user cancelled.</summary>
    public static async Task<bool> EnableAsync(VaultProfile v, byte[] vaultKey, byte[] vaultSalt)
    {
        var cipher = Cipher.GetInstance(Transformation)!;
        try
        {
            if (!KeyExists()) CreateKey();
            cipher.Init(CipherMode.EncryptMode, GetKey());
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            DisableAll();   // biometrics changed since the key was made: start over
            CreateKey();
            cipher.Init(CipherMode.EncryptMode, GetKey());
        }
        var authed = await AuthenticateAsync(cipher, "Turn on fingerprint unlock", $"Confirm it's you to save the key for \"{v.Name}\" on this phone.");
        if (authed is null) return false;

        var wrapped = authed.DoFinal(vaultKey)!;
        var record = new QuickUnlockRecord
        {
            Salt = Convert.ToBase64String(vaultSalt),
            Nonce = Convert.ToBase64String(authed.GetIV()!),
            WrappedKey = Convert.ToBase64String(wrapped),
            LastPasswordUnlockUtc = DateTimeOffset.UtcNow,
        };
        await SecureStorage.Default.SetAsync(v.QuickUnlockKey, record.ToJson());
        return true;
    }

    /// <summary>Records a master-password unlock (resets the 14-day reminder).</summary>
    public static async Task TouchPasswordUnlockAsync(VaultProfile v, QuickUnlockRecord record)
    {
        record.LastPasswordUnlockUtc = DateTimeOffset.UtcNow;
        await SecureStorage.Default.SetAsync(v.QuickUnlockKey, record.ToJson());
    }

    /// <summary>Shows the biometric prompt and returns the vault key, or null if the user chose the master password instead.</summary>
    public static async Task<byte[]?> UnlockAsync(VaultProfile v, QuickUnlockRecord record)
    {
        var cipher = Cipher.GetInstance(Transformation)!;
        try
        {
            cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(128, Convert.FromBase64String(record.Nonce)));
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            DisableAll();
            throw new QuickUnlockUnavailableException("A fingerprint or face was added or removed on this phone, so biometric unlock was turned off. Unlock with your master password and turn it on again.");
        }
        catch (Exception ex) when (ex is UnrecoverableKeyException or KeyStoreException or InvalidKeyException or NullReferenceException)
        {
            await DisableAsync(v);
            throw new QuickUnlockUnavailableException("Biometric unlock is no longer set up on this phone. Unlock with your master password.");
        }

        var authed = await AuthenticateAsync(cipher, $"Unlock \"{v.Name}\"", null);
        return authed?.DoFinal(Convert.FromBase64String(record.WrappedKey));
    }

    private static void CreateKey()
    {
        var spec = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .SetKeySize(256)!
            .SetUserAuthenticationRequired(true)!
            .SetInvalidatedByBiometricEnrollment(true)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            spec.SetUserAuthenticationParameters(0, (int)KeyPropertiesAuthType.BiometricStrong);   // every use needs a fresh biometric
        var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        gen.Init(spec.Build());
        gen.GenerateKey();
    }

    private static bool KeyExists()
    {
        var ks = KeyStore.GetInstance("AndroidKeyStore")!;
        ks.Load(null);
        return ks.ContainsAlias(Alias);
    }

    private static IKey GetKey()
    {
        var ks = KeyStore.GetInstance("AndroidKeyStore")!;
        ks.Load(null);
        return ks.GetKey(Alias, null) ?? throw new KeyStoreException("Quick unlock key missing");
    }

    private static Task<Cipher?> AuthenticateAsync(Cipher cipher, string title, string? subtitle)
    {
        var tcs = new TaskCompletionSource<Cipher?>();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var activity = (FragmentActivity)Platform.CurrentActivity!;
                var prompt = new BiometricPrompt(activity, ContextCompat.GetMainExecutor(activity), new Callback(tcs));
                var info = new BiometricPrompt.PromptInfo.Builder()
                    .SetTitle(title)
                    .SetNegativeButtonText("Use master password")
                    .SetAllowedAuthenticators(Strong);
                if (subtitle is not null) info.SetSubtitle(subtitle);
                prompt.Authenticate(info.Build(), new BiometricPrompt.CryptoObject(cipher));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private sealed class Callback(TaskCompletionSource<Cipher?> tcs) : BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) =>
            tcs.TrySetResult(result.CryptoObject?.Cipher);

        // Cancelled, "Use master password", too many attempts, etc.
        public override void OnAuthenticationError(int errorCode, Java.Lang.ICharSequence errString) => tcs.TrySetResult(null);

        // A single non-matching finger: the system prompt stays open and lets the user retry.
        public override void OnAuthenticationFailed() { }
    }
}

public sealed class QuickUnlockUnavailableException(string message) : Exception(message);
