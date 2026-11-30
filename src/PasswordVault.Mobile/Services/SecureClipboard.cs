namespace PasswordVault.Mobile.Services;

/// <summary>
/// Copies a secret marked as sensitive (Android 13+ hides it from the clipboard preview and keyboard suggestions)
/// and clears it after a delay if it is still on the clipboard.
/// </summary>
public static class SecureClipboard
{
    private static CancellationTokenSource? _pending;

    public static async Task CopyAsync(string text, int clearAfterSeconds)
    {
        if (string.IsNullOrEmpty(text)) return;
#if ANDROID
        var cm = (Android.Content.ClipboardManager)Android.App.Application.Context
            .GetSystemService(Android.Content.Context.ClipboardService)!;
        var clip = Android.Content.ClipData.NewPlainText("Password Vault", text)!;
        var extras = new Android.OS.PersistableBundle();
        extras.PutBoolean("android.content.extra.IS_SENSITIVE", true);   // ClipDescription.EXTRA_IS_SENSITIVE
        clip.Description!.Extras = extras;
        cm.PrimaryClip = clip;
#else
        await Clipboard.Default.SetTextAsync(text);
#endif
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        try { await Task.Delay(TimeSpan.FromSeconds(clearAfterSeconds), cts.Token); }
        catch (TaskCanceledException) { return; }
        await ClearIfOursAsync(text);
    }

    public static async Task ClearIfOursAsync(string? expected = null)
    {
        try
        {
            // In the background Android 10+ hides the clipboard from us (null): clear anyway rather than leave the secret.
            string? current = null;
            try { current = await Clipboard.Default.GetTextAsync(); } catch (Exception) { }
            if (current is not null && expected is not null && current != expected) return;   // user copied something else since
#if ANDROID
            var cm = (Android.Content.ClipboardManager)Android.App.Application.Context
                .GetSystemService(Android.Content.Context.ClipboardService)!;
            if (OperatingSystem.IsAndroidVersionAtLeast(28)) cm.ClearPrimaryClip();
            else cm.PrimaryClip = Android.Content.ClipData.NewPlainText("", "");
#else
            await Clipboard.Default.SetTextAsync(null);
#endif
        }
        catch (Exception) { }   // Android 10+ blocks clipboard reads while in the background; nothing more we can do
    }
}
