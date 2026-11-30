using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Profiles;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace PasswordVault.App;

/// <summary>
/// Windows Hello quick unlock (face, fingerprint or Hello PIN).
/// Windows Hello holds a private key in the TPM that only signs after the user verifies. We sign a fixed challenge;
/// the signature (RSA PKCS#1 v1.5, deterministic for the same key and data) is turned into a wrapping key for the
/// vault key. Without a successful Hello check there is no signature, so the stored record cannot be unwrapped.
/// </summary>
internal static class HelloUnlock
{
    private const string Account = "PasswordVault.QuickUnlock.v1";
    private static readonly byte[] Challenge = Encoding.UTF8.GetBytes("PasswordVault quick unlock challenge v1");

    public static async Task<bool> IsAvailableAsync()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch (Exception) { return false; }
    }

    public static QuickUnlockRecord? Load(AppSettings s, VaultProfile v) =>
        QuickUnlockRecord.FromJson(s.Secrets.TryGetValue(v.QuickUnlockKey, out var blob) ? AppSettings.Unprotect(blob) : null);

    /// <summary>Uses (or first creates) the Hello key – prompts – then saves this vault's wrapped key. False if cancelled.</summary>
    public static async Task<bool> EnableAsync(AppSettings s, VaultProfile v, byte[] vaultKey, byte[] vaultSalt)
    {
        var secret = await SignAsync(create: true);
        if (secret is null) return false;
        try
        {
            var record = QuickUnlockRecord.Wrap(vaultKey, vaultSalt, secret, DateTimeOffset.UtcNow);
            s.Secrets[v.QuickUnlockKey] = AppSettings.Protect(record.ToJson())!;
            s.Save();
            return true;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    /// <summary>Prompts for Windows Hello and returns the vault key, or null if the user cancelled.</summary>
    public static async Task<byte[]?> UnlockAsync(QuickUnlockRecord record)
    {
        var secret = await SignAsync(create: false);
        if (secret is null) return null;
        try
        {
            return record.Unwrap(secret) ?? throw new QuickUnlockFailedException(
                "Windows Hello was reset on this PC, so Hello unlock was turned off. Unlock with your master password and turn it on again.");
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    public static void TouchPasswordUnlock(AppSettings s, VaultProfile v, QuickUnlockRecord record)
    {
        record.LastPasswordUnlockUtc = DateTimeOffset.UtcNow;
        s.Secrets[v.QuickUnlockKey] = AppSettings.Protect(record.ToJson())!;
        s.Save();
    }

    /// <summary>Turns Hello unlock off for one vault; the Hello key itself is deleted once no vault uses it.</summary>
    public static async Task DisableAsync(AppSettings s, VaultProfile v)
    {
        s.Secrets.Remove(v.QuickUnlockKey);
        s.Save();
        if (s.Profiles.Vaults.Any(x => x.Id != v.Id && s.Secrets.ContainsKey(x.QuickUnlockKey))) return;
        try { await KeyCredentialManager.DeleteAsync(Account); } catch (Exception) { }
    }

    private static async Task<byte[]?> SignAsync(bool create)
    {
        using var focus = new CancellationTokenSource();
        _ = BringHelloToFrontAsync(focus.Token);
        try
        {
            // Never replace an existing Hello key: other vaults' records were wrapped with its signature.
            var opened = await KeyCredentialManager.OpenAsync(Account);
            if (create && opened.Status == KeyCredentialStatus.NotFound)
                opened = await KeyCredentialManager.RequestCreateAsync(Account, KeyCredentialCreationOption.FailIfExists);
            switch (opened.Status)
            {
                case KeyCredentialStatus.Success: break;
                case KeyCredentialStatus.UserCanceled: return null;
                case KeyCredentialStatus.NotFound:
                    throw new QuickUnlockFailedException("The Windows Hello key for Password Vault is gone, so Hello unlock was turned off. Unlock with your master password.");
                default:
                    throw new QuickUnlockFailedException($"Windows Hello is not available ({opened.Status}).");
            }

            var signed = await opened.Credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(Challenge));
            if (signed.Status == KeyCredentialStatus.UserCanceled) return null;
            if (signed.Status != KeyCredentialStatus.Success)
                throw new QuickUnlockFailedException($"Windows Hello could not confirm it's you ({signed.Status}).");
            CryptographicBuffer.CopyToByteArray(signed.Result, out var signature);
            return signature;
        }
        finally { focus.Cancel(); }
    }

    // From a desktop (non-UWP) app the Hello dialog can open behind our window; pull it to the front.
    private static async Task BringHelloToFrontAsync(CancellationToken ct)
    {
        for (var i = 0; i < 40 && !ct.IsCancellationRequested; i++)
        {
            var hwnd = FindWindow("Credential Dialog Xaml Host", null);
            if (hwnd != IntPtr.Zero) { SetForegroundWindow(hwnd); return; }
            try { await Task.Delay(250, ct); } catch (TaskCanceledException) { return; }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
}

internal sealed class QuickUnlockFailedException(string message) : Exception(message);
