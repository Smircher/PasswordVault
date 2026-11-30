using Android.Security.Keystore;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using AndroidX.Fragment.App;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using PasswordVault.Core.Crypto;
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
    private const string RecordKey = "quick.record";
    private const string Transformation = "AES/GCM/NoPadding";

    private static int Strong => BiometricManager.Authenticators.BiometricStrong;

    /// <summary>The device has strong biometrics set up (fingerprint, or face on phones where face counts as strong).</summary>
    public static bool IsAvailable =>
        BiometricManager.From(Platform.AppContext).CanAuthenticate(Strong) == BiometricManager.BiometricSuccess;

    public static async Task<QuickUnlockRecord?> LoadAsync()
    {
        try { return QuickUnlockRecord.FromJson(await SecureStorage.Default.GetAsync(RecordKey)); }
        catch (Exception) { return null; }
    }

    public static void Disable()
    {
        SecureStorage.Default.Remove(RecordKey);
        try
        {
            var ks = KeyStore.GetInstance("AndroidKeyStore")!;
            ks.Load(null);
            if (ks.ContainsAlias(Alias)) ks.DeleteEntry(Alias);
        }
        catch (Exception) { }
    }

    /// <summary>Asks for a biometric, then stores the vault key wrapped by the Keystore key. False if the user cancelled.</summary>
    public static async Task<bool> EnableAsync(byte[] vaultKey, byte[] vaultSalt)
    {
        Disable();
        CreateKey();
        var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.EncryptMode, GetKey());
        var authed = await AuthenticateAsync(cipher, "Turn on fingerprint or face unlock", "Confirm it's you to save your vault key on this phone.");
        if (authed is null) { Disable(); return false; }

        var wrapped = authed.DoFinal(vaultKey)!;
        var record = new QuickUnlockRecord
        {
            Salt = Convert.ToBase64String(vaultSalt),
            Nonce = Convert.ToBase64String(authed.GetIV()!),
            WrappedKey = Convert.ToBase64String(wrapped),
            LastPasswordUnlockUtc = DateTimeOffset.UtcNow,
        };
        await SecureStorage.Default.SetAsync(RecordKey, record.ToJson());
        return true;
    }

    /// <summary>Records a master-password unlock (resets the 14-day reminder).</summary>
    public static async Task TouchPasswordUnlockAsync(QuickUnlockRecord record)
    {
        record.LastPasswordUnlockUtc = DateTimeOffset.UtcNow;
        await SecureStorage.Default.SetAsync(RecordKey, record.ToJson());
    }

    /// <summary>Shows the biometric prompt and returns the vault key, or null if the user chose the master password instead.</summary>
    public static async Task<byte[]?> UnlockAsync(QuickUnlockRecord record)
    {
        var cipher = Cipher.GetInstance(Transformation)!;
        try
        {
            cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(128, Convert.FromBase64String(record.Nonce)));
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            Disable();
            throw new QuickUnlockUnavailableException("A fingerprint or face was added or removed on this phone, so biometric unlock was turned off. Unlock with your master password and turn it on again.");
        }
        catch (Exception ex) when (ex is UnrecoverableKeyException or KeyStoreException or InvalidKeyException or NullReferenceException)
        {
            Disable();
            throw new QuickUnlockUnavailableException("Biometric unlock is no longer set up on this phone. Unlock with your master password.");
        }

        var authed = await AuthenticateAsync(cipher, "Unlock Password Vault", null);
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
