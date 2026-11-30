using PasswordVault.Core.Crypto;
using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>Pick a vault, then unlock it (or create it, if its location is still empty).</summary>
public sealed class UnlockPage : ContentPage
{
    private const int MinMasterLength = 12;
    private VaultProfile? _vault;
    private IVaultStorage? _storage;
    private bool _creating;
    private int _detectVersion;   // ignores results of an older detect after the user switched vaults

    private readonly Picker _picker = new() { Title = "Vault", FontSize = 18 };
    private readonly Label _heading = new() { FontSize = 24, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 16, 0, 0) };
    private readonly Label _where = new Label { FontSize = 13, Margin = new Thickness(0, 4, 0, 16) }.Fg(Ui.Muted);
    private readonly Entry _pw = Ui.Field("Master password", secret: true);
    private readonly Entry _confirm = Ui.Field("Confirm master password", secret: true);
    private readonly Label _hint = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent };
    private readonly Button _go;
    private readonly Button _bio;
    private readonly Button _firstVault;
    private QuickUnlockRecord? _record;
    private bool _autoPrompted;          // the one automatic fingerprint prompt has been used (or is not wanted)
    private bool _promptForNextVault;    // the user just picked a vault: ask for its fingerprint
    private bool _fillingPicker;         // ignore selection events we cause ourselves

    /// <param name="autoPrompt">
    /// True when the app was just opened or locked itself (inactivity): ask for the fingerprint straight away.
    /// False after the user pressed Lock / Switch vault: show the vault list and wait.
    /// </param>
    public UnlockPage(bool autoPrompt)
    {
        _autoPrompted = !autoPrompt;
        Title = "Password Vault";
        NavigationPage.SetHasNavigationBar(this, false);
        _go = Ui.Primary("Unlock", GoAsync);
        _bio = Ui.Secondary("Unlock with fingerprint", BiometricAsync);
        _bio.IsVisible = false;
        _firstVault = Ui.Primary("Add your first vault", () => ManageAsync());
        _pw.Completed += async (_, _) => { if (_creating) _confirm.Focus(); else await GoAsync(); };
        _confirm.Completed += async (_, _) => await GoAsync();
        _picker.SelectedIndexChanged += async (_, _) =>
        {
            if (_fillingPicker || _picker.SelectedIndex < 0 || _picker.SelectedIndex >= Profiles.Store.Vaults.Count) return;
            var chosen = Profiles.Store.Vaults[_picker.SelectedIndex];
            if (chosen.Id == _vault?.Id) return;
            _promptForNextVault = true;   // an explicit choice: ask for that vault's fingerprint
            await SelectAsync(chosen);
        };

        this.Scroll(
            new Image { Source = "logo.png", HeightRequest = 80, WidthRequest = 80, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 32, 0, 8) },
            _picker, _heading, _where,
            _pw, _confirm, _busy, _hint, _go, _bio, _firstVault,
            Ui.Secondary("Manage vaults", () => ManageAsync()));
        Appearing += async (_, _) => await ReloadAsync();
    }

    /// <summary>Shows the vault list again (after managing vaults) and selects the last used one.</summary>
    private async Task ReloadAsync(VaultProfile? select = null)
    {
        var vaults = Profiles.Store.Vaults;
        var hasVaults = vaults.Count > 0;
        _picker.IsVisible = _pw.IsVisible = _go.IsVisible = hasVaults;
        _firstVault.IsVisible = !hasVaults;
        if (!hasVaults)
        {
            _vault = null; _storage = null;
            _heading.Text = "Welcome";
            _where.Text = "";
            _confirm.IsVisible = _bio.IsVisible = false;
            _hint.Text = "Add a vault to get started. You can keep it on GitHub, Dropbox or only on this phone.";
            return;
        }
        var target = select ?? Profiles.Store.Vault(_vault?.Id) ?? Profiles.Store.LastVault!;
        _fillingPicker = true;
        try
        {
            _picker.ItemsSource = vaults.Select(v => v.Name).ToList();
            _picker.SelectedIndex = vaults.IndexOf(target);
        }
        finally { _fillingPicker = false; }
        if (target.Id != _vault?.Id || _storage is null || select is not null) await SelectAsync(target);
    }

    private async Task SelectAsync(VaultProfile v)
    {
        _vault = v;
        _record = null;
        _bio.IsVisible = false;
        _pw.Text = _confirm.Text = "";
        Profiles.Store.LastVaultId = v.Id;
        Profiles.Save();
        await DetectAsync();
    }

    private async Task DetectAsync()
    {
        if (_vault is not { } v) return;
        var version = ++_detectVersion;
        SetBusy(true, "Connecting…");
        _heading.Text = v.Name;
        _where.Text = v.Location;
        (_storage, var error) = await StorageFactory.CreateAsync(v, Profiles.Store, Profiles.Secrets);
        if (_storage is null) { SetBusy(false, error ?? ""); _go.IsEnabled = false; return; }
        try
        {
            var exists = await VaultSession.ExistsAsync(_storage, Profiles.CachePath(v));
            if (version != _detectVersion) return;
            _creating = !exists;
            _heading.Text = _creating ? $"Create \"{v.Name}\"" : v.Name;
            _go.Text = _creating ? "Create vault" : "Unlock";
            _confirm.IsVisible = _creating;
            SetBusy(false, _creating
                ? $"No vault file there yet. Choose a master password of at least {MinMasterLength} characters for this vault. " +
                  "It cannot be recovered. (If this vault already exists on another device, check the location matches.)"
                : "");
            _go.IsEnabled = true;
            if (!_creating && await PrepareBiometricAsync()) return;
            _pw.Focus();
        }
        catch (Exception ex) { if (version == _detectVersion) { SetBusy(false, Ui.Describe(ex)); _go.IsEnabled = false; } }
    }

    private async Task GoAsync()
    {
        if (_storage is null || _vault is null || _busy.IsRunning) return;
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
                session = await VaultSession.CreateAsync(_storage, Profiles.CachePath(_vault), pw);
                result = new SyncResult(SyncState.Synced, $"Created \"{_vault.Name}\".");
            }
            else
            {
                (session, result) = await VaultSession.OpenAsync(_storage, Profiles.CachePath(_vault), pw);
            }
            _pw.Text = _confirm.Text = "";
            SetBusy(false, "");
            await AfterPasswordUnlockAsync(_vault, session);
            App.ShowVault(session, result, _vault);
        }
        catch (VaultAuthenticationException) { SetBusy(false, "Wrong master password."); _pw.Text = ""; _pw.Focus(); }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
    }

    /// <summary>Shows the fingerprint option if it is set up for this vault; prompts automatically once. True if it prompted.</summary>
    private async Task<bool> PrepareBiometricAsync()
    {
        _record = BiometricUnlock.IsAvailable && _vault is not null ? await BiometricUnlock.LoadAsync(_vault) : null;
        _bio.IsVisible = false;
        if (_record is null) return false;
        if (_record.PasswordDue(DateTimeOffset.UtcNow))
        {
            _hint.Text = "Please enter your master password – it's required every 14 days so you don't forget it.";
            return false;
        }
        _bio.IsVisible = true;
        var prompt = _promptForNextVault || !_autoPrompted;
        _promptForNextVault = false;
        _autoPrompted = true;
        if (!prompt) return false;
        await BiometricAsync();
        return true;
    }

    private async Task BiometricAsync()
    {
        if (_storage is null || _vault is null || _record is null || _busy.IsRunning) return;
        var vault = _vault;
        SetBusy(true, "Waiting for fingerprint…");
        byte[]? key = null;
        try
        {
            key = await BiometricUnlock.UnlockAsync(vault, _record);
            if (key is null) { SetBusy(false, ""); _pw.Focus(); return; }   // user chose the master password
            SetBusy(true, "Unlocking…");
            var (session, result) = await VaultSession.OpenWithKeyAsync(_storage, Profiles.CachePath(vault), key, _record.SaltBytes);
            SetBusy(false, "");
            App.ShowVault(session, result, vault);
        }
        catch (Exception ex) when (ex is QuickUnlockOutdatedException or QuickUnlockUnavailableException)
        {
            await BiometricUnlock.DisableAsync(vault);
            _record = null; _bio.IsVisible = false;
            SetBusy(false, ex.Message);
            _pw.Focus();
        }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
        finally { if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>After a master-password unlock: refresh the 14-day reminder, or offer fingerprint unlock once per vault.</summary>
    private async Task AfterPasswordUnlockAsync(VaultProfile vault, VaultSession session)
    {
        try
        {
            if (!BiometricUnlock.IsAvailable) return;
            var record = await BiometricUnlock.LoadAsync(vault);
            if (record is not null)
            {
                if (record.SaltBytes.AsSpan().SequenceEqual(session.KeySalt)) { await BiometricUnlock.TouchPasswordUnlockAsync(vault, record); return; }
                await BiometricUnlock.DisableAsync(vault);   // saved for an older master password
            }
            var offeredKey = $"quick.offered.{vault.Id}";
            if (Preferences.Get(offeredKey, false)) return;
            Preferences.Set(offeredKey, true);
            if (!await DisplayAlertAsync("Faster unlock",
                    $"Use your fingerprint to unlock \"{vault.Name}\" next time? Your master password is still needed every 14 days.",
                    "Turn on", "Not now")) return;
            await EnableBiometricAsync(vault, session);
        }
        catch (Exception ex) { await DisplayAlertAsync("Fingerprint unlock", Ui.Describe(ex), "OK"); }
    }

    internal static async Task<bool> EnableBiometricAsync(VaultProfile vault, VaultSession session)
    {
        var key = session.ExportKey();
        try { return await BiometricUnlock.EnableAsync(vault, key, session.KeySalt); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    private Task ManageAsync() =>
        Navigation.PushAsync(new ManagePage(async chosen =>
        {
            await Navigation.PopToRootAsync();
            if (chosen is not null) await ReloadAsync(chosen);
        }));

    private void SetBusy(bool busy, string hint)
    {
        _busy.IsRunning = busy;
        _pw.IsEnabled = _confirm.IsEnabled = _go.IsEnabled = _bio.IsEnabled = _picker.IsEnabled = !busy;
        _hint.Text = hint;
    }
}
