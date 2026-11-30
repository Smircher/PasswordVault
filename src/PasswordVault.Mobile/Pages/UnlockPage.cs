using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.Mobile.Pages;

/// <summary>Unlock the vault, or create one if the storage location is empty.</summary>
public sealed class UnlockPage : ContentPage
{
    private const int MinMasterLength = 12;
    private MobileSettings _settings;
    private IVaultStorage? _storage;
    private bool _creating;

    private readonly Label _heading = new() { FontSize = 24, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 24, 0, 0) };
    private readonly Label _where = new() { FontSize = 13, TextColor = Ui.Muted, Margin = new Thickness(0, 4, 0, 16) };
    private readonly Entry _pw = Ui.Field("Master password", secret: true);
    private readonly Entry _confirm = Ui.Field("Confirm master password", secret: true);
    private readonly Label _hint = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent };
    private readonly Button _go;

    public UnlockPage(MobileSettings settings)
    {
        _settings = settings;
        Title = "Password Vault";
        NavigationPage.SetHasNavigationBar(this, false);
        _go = Ui.Primary("Unlock", GoAsync);
        _pw.Completed += async (_, _) => { if (_creating) _confirm.Focus(); else await GoAsync(); };
        _confirm.Completed += async (_, _) => await GoAsync();

        this.Scroll(
            new Label { Text = "🔐", FontSize = 48, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 40, 0, 0) },
            _heading, _where,
            _pw, _confirm, _busy, _hint, _go,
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
            App.ShowVault(session, result, _settings);
        }
        catch (VaultAuthenticationException) { SetBusy(false, "Wrong master password."); _pw.Text = ""; _pw.Focus(); }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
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
        _pw.IsEnabled = _confirm.IsEnabled = _go.IsEnabled = !busy;
        _hint.Text = hint;
    }
}
