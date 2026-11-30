using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>
/// Connect (or reconnect / rename / remove) a cloud account. The account is saved the moment the connection
/// succeeds, so leaving the page can never silently discard a connection.
/// </summary>
public sealed class AccountPage : ContentPage
{
    private readonly StorageAccount _account;
    private readonly bool _isNew;
    private readonly Func<StorageAccount, Task> _onSaved;
    private readonly Entry _name = Ui.Field("Account name");
    private readonly Entry _token = Ui.Field("github_pat_…", secret: true);
    private readonly Entry _appKey = Ui.Field("App key");
    private readonly Entry _clientId = Ui.Field("…apps.googleusercontent.com");
    private readonly Entry _clientSecret = Ui.Field("Client secret", secret: true);
    private readonly Label _status = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent };

    public AccountPage(StorageAccount? existing, ProviderKind kind, Func<StorageAccount, Task> onSaved)
    {
        _isNew = existing is null;
        _account = existing ?? new StorageAccount { Kind = kind, Name = Profiles.Store.SuggestAccountName(kind) };
        _onSaved = onSaved;
        Title = _isNew ? $"Connect {StorageAccount.KindName(kind)}" : _account.Name;

        _name.Text = _account.Name;
        _appKey.Text = _account.DropboxAppKey;
        _clientId.Text = _account.GoogleClientId;

        var stack = new List<View> { Ui.Caption("Account name"), _name };
        switch (_account.Kind)
        {
            case ProviderKind.GitHub:
                stack.Add(GuideView.Build(SetupGuides.GitHub));
                stack.Add(Ui.Caption("Access token"));
                stack.Add(_token);
                if (!_isNew) _token.Placeholder = "(saved – enter a new token to replace it)";
                stack.Add(Ui.Primary("Save account", SaveGitHubAsync));
                break;
            case ProviderKind.Dropbox:
                stack.Add(GuideView.Build(SetupGuides.Dropbox));
                stack.Add(Ui.Caption("App key"));
                stack.Add(_appKey);
                stack.Add(Ui.Primary(_isNew ? "Connect Dropbox" : "Reconnect Dropbox", ConnectDropboxAsync));
                break;
            case ProviderKind.GoogleDrive:
                stack.Add(GuideView.Build(SetupGuides.GoogleDrive));
                stack.Add(Ui.Caption("OAuth client ID"));
                stack.Add(_clientId);
                stack.Add(Ui.Caption("Client secret"));
                stack.Add(_clientSecret);
                if (!_isNew) _clientSecret.Placeholder = "(saved – leave blank to keep)";
                stack.Add(Ui.Primary(_isNew ? "Connect Google Drive" : "Reconnect Google Drive", ConnectGoogleAsync));
                break;
        }
        stack.Add(_busy);
        stack.Add(_status);
        if (!_isNew)
        {
            stack.Add(Ui.Secondary("Rename", RenameAsync));
            stack.Add(Ui.Secondary("Remove account from this phone", RemoveAsync));
        }
        var guide = _account.Kind switch { ProviderKind.GitHub => SetupGuides.GitHub, ProviderKind.Dropbox => SetupGuides.Dropbox, _ => SetupGuides.GoogleDrive };
        if (guide.OtherDevices is { } other) stack.Add(Ui.Help(other));
        stack.Add(new Label { Text = SetupGuides.Disclaimer, FontSize = 12, Margin = new Thickness(0, 16, 0, 0) }.Fg(Ui.Muted));
        this.Scroll(stack.ToArray());
    }

    private async Task SaveGitHubAsync()
    {
        var token = _token.Text?.Trim() ?? "";
        if (token == "" && _isNew) { _status.Text = "Paste the access token first."; return; }
        await Busy(async () =>
        {
            if (token != "")
            {
                _status.Text = "Checking the token…";
                var login = await GitHubStorage.GetLoginAsync(token);
                if (_isNew && (_name.Text?.Trim() ?? "") == _account.Name && login != "") _name.Text = $"GitHub ({login})";
                await Profiles.Secrets.SetAsync(_account.TokenKey, token);
            }
            await FinishAsync("✔ GitHub account saved.");
        });
    }

    private async Task ConnectDropboxAsync()
    {
        var key = _appKey.Text?.Trim() ?? "";
        if (key == "") { _status.Text = "Enter the Dropbox app key first."; return; }
        var pkce = PkcePair.Create();
        await Browser.Default.OpenAsync(DropboxStorage.GetAuthorizeUrl(key, pkce), BrowserLaunchMode.SystemPreferred);
        var code = await DisplayPromptAsync("Connect Dropbox", "Approve access in the browser, then paste the code Dropbox shows:");
        if (string.IsNullOrWhiteSpace(code)) { _status.Text = "Not connected."; return; }
        await Busy(async () =>
        {
            var refresh = await DropboxStorage.ExchangeCodeAsync(key, code, pkce);
            _account.DropboxAppKey = key;
            await Profiles.Secrets.SetAsync(_account.TokenKey, refresh);
            await FinishAsync("✔ Dropbox connected and saved.");
        });
    }

    private async Task ConnectGoogleAsync()
    {
        var id = _clientId.Text?.Trim() ?? "";
        var secret = _clientSecret.Text?.Trim() is { Length: > 0 } s ? s : await Profiles.Secrets.GetAsync(_account.ClientSecretKey);
        if (id == "" || secret == "") { _status.Text = "Enter the client ID and secret first."; return; }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _status.Text = "Approve access in the browser, then come back to this app.";
        await Busy(async () =>
        {
            var refresh = await GoogleDriveStorage.AuthorizeAsync(id, secret,
                url => MainThread.BeginInvokeOnMainThread(() => Browser.Default.OpenAsync(url, BrowserLaunchMode.External)), cts.Token);
            _account.GoogleClientId = id;
            await Profiles.Secrets.SetAsync(_account.ClientSecretKey, secret);
            await Profiles.Secrets.SetAsync(_account.TokenKey, refresh);
            await FinishAsync("✔ Google Drive connected and saved.");
        });
    }

    /// <summary>Saves the account immediately and returns to the caller.</summary>
    private async Task FinishAsync(string message)
    {
        _account.Name = _name.Text?.Trim() is { Length: > 0 } n ? n : _account.Name;
        if (_isNew) Profiles.Store.Accounts.Add(_account);
        Profiles.Save();
        _token.Text = _clientSecret.Text = "";
        _status.Text = message;
        await _onSaved(_account);
    }

    private async Task RenameAsync()
    {
        var name = _name.Text?.Trim() ?? "";
        if (name == "") return;
        _account.Name = name;
        Profiles.Save();
        Title = name;
        _status.Text = "✔ Renamed.";
        await Task.CompletedTask;
    }

    private async Task RemoveAsync()
    {
        var used = Profiles.Store.VaultsUsing(_account).Select(v => v.Name).ToList();
        if (used.Count > 0)
        {
            await DisplayAlertAsync("Account in use", $"These vaults use this account: {string.Join(", ", used)}. Move or remove them first.", "OK");
            return;
        }
        if (!await DisplayAlertAsync("Remove account", $"Remove \"{_account.Name}\" from this phone? Nothing is deleted from {StorageAccount.KindName(_account.Kind)}.", "Remove", "Cancel")) return;
        Profiles.RemoveAccount(_account);
        await Navigation.PopAsync();
    }

    private async Task Busy(Func<Task> work)
    {
        _busy.IsRunning = true; IsEnabled = false;
        try { await work(); }
        catch (OperationCanceledException) { _status.Text = "Timed out."; }
        catch (Exception ex) { _status.Text = Ui.Describe(ex); }
        finally { _busy.IsRunning = false; IsEnabled = true; }
    }
}
