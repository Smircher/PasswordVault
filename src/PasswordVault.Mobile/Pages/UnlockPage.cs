using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>Unlock the vault, or create one if the storage location is empty.</summary>
public sealed class UnlockPage : ContentPage
{
    private const int MinMasterLength = 12;
    private MobileSettings _settings;
    private IVaultStorage? _storage;
    private bool _creating;

    private readonly Label _heading = new() { FontSize = 24, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 24, 0, 0) };
    private readonly Label _where = new Label { FontSize = 13, Margin = new Thickness(0, 4, 0, 16) }.Fg(Ui.Muted);
    private readonly Entry _pw = Ui.Field("Master password", secret: true);
    private readonly Entry _confirm = Ui.Field("Confirm master password", secret: true);
    private readonly Label _hint = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent };
    private readonly Button _go;
    private readonly Button _bio;
    private QuickUnlockRecord? _record;
    private bool _autoPrompted;

    public UnlockPage(MobileSettings settings)
    {
        _settings = settings;
        Title = "Password Vault";
        NavigationPage.SetHasNavigationBar(this, false);
        _go = Ui.Primary("Unlock", GoAsync);
        _bio = Ui.Secondary("Unlock with fingerprint or face", BiometricAsync);
        _bio.IsVisible = false;
        _pw.Completed += async (_, _) => { if (_creating) _confirm.Focus(); else await GoAsync(); };
        _confirm.Completed += async (_, _) => await GoAsync();

        this.Scroll(
            new Image { Source = "logo.png", HeightRequest = 96, WidthRequest = 96, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 40, 0, 0) },
            _heading, _where,
            _pw, _confirm, _busy, _hint, _go, _bio,
            Ui.Secondary("Storage settings", ChangeStorageAsync));
        Appearing += async (_, _) => { if (_storage is null) await DetectAsync(); };
    }

    private async Task DetectAsync()
    {
        SetBusy(true, "Connecting…");
        (_storage, var error) = _settings.CreateStorage();
        _where.Text = _storage?.DisplayName ?? error;
        if (_storage is null) { SetBusy(false, ""); _go.IsEnabled = false; return; }
        try
        {
            _creating = !await VaultSession.ExistsAsync(_storage, _settings.CachePath);
            _heading.Text = _creating ? "Create a new vault" : "Unlock your vault";
            _go.Text = _creating ? "Create vault" : "Unlock";
            _confirm.IsVisible = _creating;
            SetBusy(false, _creating
                ? $"No vault found there yet. Choose a master password of at least {MinMasterLength} characters. " +
                  "It cannot be recovered. (If you already have a vault on your PC, check the storage settings match.)"
                : "");
            _go.IsEnabled = true;
            if (!_creating && await PrepareBiometricAsync()) return;
            _pw.Focus();
        }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); _go.IsEnabled = false; }
    }

    private async Task GoAsync()
    {
        if (_storage is null || _busy.IsRunning) return;
        var pw = _pw.Text ?? "";
        if (_creating)
        {
            if (pw.Length < MinMasterLength) { _hint.Text = $"Use at least {MinMasterLength} characters."; return; }
            if (pw != _confirm.Text) { _hint.Text = "The passwords do not match."; return; }
        }
        else if (pw.Length == 0) return;

        SetBusy(true, _creating ? "Creating vault…" : "Unlocking… (deriving key, this takes a few seconds)");
        try
        {
            VaultSession session;
            SyncResult result;
            if (_creating)
            {
                session = await VaultSession.CreateAsync(_storage, _settings.CachePath, pw);
                result = new SyncResult(SyncState.Synced, "Created a new vault.");
            }
            else
            {
                (session, result) = await VaultSession.OpenAsync(_storage, _settings.CachePath, pw);
            }
            _pw.Text = _confirm.Text = "";
            SetBusy(false, "");
            await AfterPasswordUnlockAsync(session);
            App.ShowVault(session, result, _settings);
        }
        catch (VaultAuthenticationException) { SetBusy(false, "Wrong master password."); _pw.Text = ""; _pw.Focus(); }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
    }

    /// <summary>Shows the biometric option if it is set up for this vault; prompts automatically once. True if it prompted.</summary>
    private async Task<bool> PrepareBiometricAsync()
    {
        _record = BiometricUnlock.IsAvailable ? await BiometricUnlock.LoadAsync() : null;
        _bio.IsVisible = false;
        if (_record is null) return false;
        if (_record.PasswordDue(DateTimeOffset.UtcNow))
        {
            _hint.Text = "Please enter your master password – it's required every 14 days so you don't forget it.";
            return false;
        }
        _bio.IsVisible = true;
        if (_autoPrompted) return false;
        _autoPrompted = true;
        await BiometricAsync();
        return true;
    }

    private async Task BiometricAsync()
    {
        if (_storage is null || _record is null || _busy.IsRunning) return;
        SetBusy(true, "Waiting for fingerprint or face…");
        byte[]? key = null;
        try
        {
            key = await BiometricUnlock.UnlockAsync(_record);
            if (key is null) { SetBusy(false, ""); _pw.Focus(); return; }   // user chose the master password
            SetBusy(true, "Unlocking…");
            var (session, result) = await VaultSession.OpenWithKeyAsync(_storage, _settings.CachePath, key, _record.SaltBytes);
            SetBusy(false, "");
            App.ShowVault(session, result, _settings);
        }
        catch (Exception ex) when (ex is QuickUnlockOutdatedException or QuickUnlockUnavailableException)
        {
            BiometricUnlock.Disable();
            _record = null; _bio.IsVisible = false;
            SetBusy(false, ex.Message);
            _pw.Focus();
        }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
        finally { if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>After a master-password unlock: refresh the 14-day reminder, or offer biometric unlock once.</summary>
    private async Task AfterPasswordUnlockAsync(VaultSession session)
    {
        try
        {
            if (!BiometricUnlock.IsAvailable) return;
            var record = await BiometricUnlock.LoadAsync();
            if (record is not null)
            {
                if (record.SaltBytes.AsSpan().SequenceEqual(session.KeySalt)) { await BiometricUnlock.TouchPasswordUnlockAsync(record); return; }
                BiometricUnlock.Disable();   // saved for an older master password
            }
            if (Preferences.Get("quick.offered", false)) return;
            Preferences.Set("quick.offered", true);
            if (!await DisplayAlertAsync("Faster unlock",
                    "Use your fingerprint or face to unlock next time? Your master password is still needed every 14 days.",
                    "Turn on", "Not now")) return;
            await EnableBiometricAsync(session);
        }
        catch (Exception ex) { await DisplayAlertAsync("Biometric unlock", Ui.Describe(ex), "OK"); }
    }

    internal static async Task<bool> EnableBiometricAsync(VaultSession session)
    {
        var key = session.ExportKey();
        try { return await BiometricUnlock.EnableAsync(key, session.KeySalt); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    private async Task ChangeStorageAsync() =>
        await Navigation.PushAsync(new StoragePage(_settings, async s =>
        {
            _settings = s;
            await Navigation.PopAsync();
            await DetectAsync();
        }));

    private void SetBusy(bool busy, string hint)
    {
        _busy.IsRunning = busy;
        _pw.IsEnabled = _confirm.IsEnabled = _go.IsEnabled = _bio.IsEnabled = !busy;
        _hint.Text = hint;
    }
}
