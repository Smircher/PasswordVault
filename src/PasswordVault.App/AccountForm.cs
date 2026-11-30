using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;

namespace PasswordVault.App;

/// <summary>
/// Connect (or reconnect / rename) a cloud account. The account is saved the moment the connection succeeds,
/// so closing the window can never silently discard a connection.
/// </summary>
internal sealed class AccountForm : Form
{
    private readonly AppSettings _settings;
    private readonly StorageAccount _account;
    private readonly bool _isNew;
    private readonly TextBox _name = new() { Name = "AccountName" }, _token = new() { Name = "Token", UseSystemPasswordChar = true }, _appKey = new() { Name = "AppKey" },
        _clientId = new() { Name = "ClientId" }, _clientSecret = new() { Name = "ClientSecret", UseSystemPasswordChar = true };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(12, 4, 12, 4), ForeColor = Color.DimGray };

    public StorageAccount Account => _account;

    public AccountForm(AppSettings settings, StorageAccount? existing, ProviderKind kind)
    {
        _settings = settings;
        _isNew = existing is null;
        _account = existing ?? new StorageAccount { Kind = kind, Name = settings.Profiles.SuggestAccountName(kind) };
        var host = GuidePanel.ScrollingDialog(this, _isNew ? $"Connect {StorageAccount.KindName(kind)}" : _account.Name);

        _name.Text = _account.Name;
        _appKey.Text = _account.DropboxAppKey;
        _clientId.Text = _account.GoogleClientId;

        var g = Ui.Grid();
        g.Dock = DockStyle.Top;
        var guide = _account.Kind switch { ProviderKind.GitHub => SetupGuides.GitHub, ProviderKind.Dropbox => SetupGuides.Dropbox, _ => SetupGuides.GoogleDrive };
        GuidePanel.Add(g, guide);
        Ui.Row(g, "Account name:", _name);
        Button action;
        switch (_account.Kind)
        {
            case ProviderKind.GitHub:
                Ui.Row(g, "Access token:", _token);
                _token.PlaceholderText = _isNew ? "github_pat_..." : "(saved – enter a new token to replace it)";
                action = Ui.Button("Save account", async (_, _) => await SaveGitHubAsync());
                break;
            case ProviderKind.Dropbox:
                Ui.Row(g, "App key:", _appKey);
                action = Ui.Button(_isNew ? "Connect Dropbox…" : "Reconnect Dropbox…", async (_, _) => await ConnectDropboxAsync());
                break;
            default:
                Ui.Row(g, "OAuth client ID:", _clientId);
                Ui.Row(g, "Client secret:", _clientSecret);
                if (!_isNew) _clientSecret.PlaceholderText = "(saved – leave blank to keep)";
                action = Ui.Button(_isNew ? "Connect Google Drive…" : "Reconnect Google Drive…", async (_, _) => await ConnectGoogleAsync());
                break;
        }
        g.Controls.Add(new Label());
        g.Controls.Add(action);
        if (guide.OtherDevices is { } other) GuidePanel.Note(g, other);
        host.Controls.Add(g);

        var close = Ui.Button(_isNew ? "Cancel" : "Close", result: DialogResult.Cancel);
        CancelButton = close;
        var buttons = Ui.Buttons(close);
        if (!_isNew) buttons.Controls.Add(Ui.Button("Rename", (_, _) => Rename()));

        Controls.Add(host);
        Controls.Add(_status);
        Controls.Add(GuidePanel.Disclaimer(ClientSize.Width));
        Controls.Add(buttons);
    }

    private async Task SaveGitHubAsync()
    {
        var token = _token.Text.Trim();
        if (token == "" && _isNew) { _status.Text = "Paste the access token first."; return; }
        await Busy(async () =>
        {
            if (token != "")
            {
                _status.Text = "Checking the token…";
                var login = await GitHubStorage.GetLoginAsync(token);
                if (_isNew && _name.Text.Trim() == _account.Name && login != "") _name.Text = $"GitHub ({login})";
                await _settings.SecretStore.SetAsync(_account.TokenKey, token);
            }
            Finish();
        });
    }

    private async Task ConnectDropboxAsync()
    {
        var key = _appKey.Text.Trim();
        if (key == "") { _status.Text = "Enter the Dropbox app key first."; return; }
        var pkce = PkcePair.Create();
        Ui.OpenBrowser(DropboxStorage.GetAuthorizeUrl(key, pkce));
        var code = Ui.Prompt(this, "Connect Dropbox", "Approve access in the browser, then paste the code Dropbox shows:");
        if (string.IsNullOrWhiteSpace(code)) { _status.Text = "Not connected."; return; }
        await Busy(async () =>
        {
            var refresh = await DropboxStorage.ExchangeCodeAsync(key, code, pkce);
            _account.DropboxAppKey = key;
            await _settings.SecretStore.SetAsync(_account.TokenKey, refresh);
            Finish();
        });
    }

    private async Task ConnectGoogleAsync()
    {
        var id = _clientId.Text.Trim();
        var secret = _clientSecret.Text.Trim() is { Length: > 0 } s ? s : await _settings.SecretStore.GetAsync(_account.ClientSecretKey);
        if (id == "" || secret == "") { _status.Text = "Enter the OAuth client ID and client secret first."; return; }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _status.Text = "Waiting for you to approve access in the browser…";
        await Busy(async () =>
        {
            var refresh = await GoogleDriveStorage.AuthorizeAsync(id, secret, Ui.OpenBrowser, cts.Token);
            _account.GoogleClientId = id;
            await _settings.SecretStore.SetAsync(_account.ClientSecretKey, secret);
            await _settings.SecretStore.SetAsync(_account.TokenKey, refresh);
            Finish();
        });
    }

    /// <summary>Saves the account immediately and closes.</summary>
    private void Finish()
    {
        _account.Name = _name.Text.Trim() is { Length: > 0 } n ? n : _account.Name;
        if (_isNew) _settings.Profiles.Accounts.Add(_account);
        _settings.Save();
        _token.Clear(); _clientSecret.Clear();
        DialogResult = DialogResult.OK;
    }

    private void Rename()
    {
        var name = _name.Text.Trim();
        if (name == "") return;
        _account.Name = name;
        _settings.Save();
        Text = name;
        _status.Text = "✔ Renamed.";
    }

    private async Task Busy(Func<Task> work)
    {
        UseWaitCursor = true; Enabled = false;
        try { await work(); }
        catch (OperationCanceledException) { _status.Text = "Timed out waiting for sign-in."; }
        catch (Exception ex) { _status.Text = Ui.Describe(ex); }
        finally { UseWaitCursor = false; Enabled = true; Activate(); }
    }
}
