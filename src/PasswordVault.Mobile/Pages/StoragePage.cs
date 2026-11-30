using PasswordVault.Core.Storage;

namespace PasswordVault.Mobile.Pages;

/// <summary>Choose and connect where the encrypted vault is stored. Must point at the same place as your PC.</summary>
public sealed class StoragePage : ContentPage
{
    private readonly MobileSettings _s;
    private readonly Func<MobileSettings, Task> _onSaved;
    private readonly Picker _kind = new() { Title = "Store vault in" };
    private readonly VerticalStackLayout _fields = new() { Spacing = 2 };
    private readonly Label _status = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { IsRunning = false, Color = Ui.Accent };

    private readonly Entry _ghOwner = Ui.Field("user or organisation"), _ghRepo = Ui.Field("private repository"),
        _ghPath = Ui.Field("vault.pwv"), _ghBranch = Ui.Field("main"), _ghToken = Ui.Field("github_pat_…", secret: true);
    private readonly Entry _dbxKey = Ui.Field("App key"), _dbxPath = Ui.Field("/vault.pwv");
    private readonly Entry _gId = Ui.Field("…apps.googleusercontent.com"), _gSecret = Ui.Field("client secret", secret: true),
        _gFile = Ui.Field("vault.pwv");

    public StoragePage(MobileSettings settings, Func<MobileSettings, Task> onSaved)
    {
        _s = settings; _onSaved = onSaved;
        Title = "Vault storage";

        foreach (var k in new[] { "GitHub (private repository)", "Dropbox", "Google Drive", "This phone only (no sync)" })
            _kind.Items.Add(k);
        _kind.SelectedIndex = (int)(_s.Provider ?? ProviderKind.GitHub);
        _kind.SelectedIndexChanged += (_, _) => ShowFields();

        _ghOwner.Text = _s.GitHubOwner; _ghRepo.Text = _s.GitHubRepo; _ghPath.Text = _s.GitHubPath; _ghBranch.Text = _s.GitHubBranch;
        if (_s.GitHubToken != "") _ghToken.Placeholder = "(saved – leave blank to keep)";
        _dbxKey.Text = _s.DropboxAppKey; _dbxPath.Text = _s.DropboxPath;
        _gId.Text = _s.GoogleClientId; _gFile.Text = _s.GoogleFileName;
        if (_s.GoogleClientSecret != "") _gSecret.Placeholder = "(saved – leave blank to keep)";

        this.Scroll(
            Ui.Help("Your vault is encrypted on this phone before upload; the provider only stores ciphertext. " +
                    "To use the same vault as your PC, enter the same repository / path / file name."),
            Ui.Caption("Store vault in"), _kind,
            _fields,
            _busy, _status,
            Ui.Primary("Save", SaveAsync));
        ShowFields();
    }

    private ProviderKind Kind => (ProviderKind)_kind.SelectedIndex;

    private void ShowFields()
    {
        _fields.Clear();
        _status.Text = "";
        switch (Kind)
        {
            case ProviderKind.GitHub:
                Add("Owner", _ghOwner); Add("Repository", _ghRepo); Add("File path in repo", _ghPath); Add("Branch", _ghBranch);
                Add("Access token", _ghToken);
                _fields.Add(Ui.Help("Fine-grained token with access to only this repository, permission Contents: Read and write. " +
                                    "Tip: create a separate token for the phone so you can revoke it on its own."));
                break;
            case ProviderKind.Dropbox:
                Add("App key", _dbxKey); Add("File path", _dbxPath);
                _fields.Add(Ui.Secondary(_s.DropboxRefreshToken == "" ? "Connect Dropbox" : "Reconnect Dropbox", ConnectDropboxAsync));
                _fields.Add(Ui.Help("Use the same Dropbox app key as on your PC (App folder access, files.content.read/write)."));
                break;
            case ProviderKind.GoogleDrive:
                Add("OAuth client ID", _gId); Add("Client secret", _gSecret); Add("File name in Drive", _gFile);
                _fields.Add(Ui.Secondary(_s.GoogleRefreshToken == "" ? "Connect Google Drive" : "Reconnect Google Drive", ConnectGoogleAsync));
                _fields.Add(Ui.Help("Use the same 'Desktop app' OAuth client as on your PC. Google only lets the app see files it created."));
                break;
            case ProviderKind.LocalFile:
                _fields.Add(Ui.Help("The vault stays in this app's private storage and is not synced. Uninstalling the app deletes it."));
                break;
        }

        void Add(string caption, View v) { _fields.Add(Ui.Caption(caption)); _fields.Add(v); }
    }

    private async Task ConnectDropboxAsync()
    {
        var key = _dbxKey.Text?.Trim() ?? "";
        if (key == "") { _status.Text = "Enter the Dropbox app key first."; return; }
        var pkce = PkcePair.Create();
        await Browser.Default.OpenAsync(DropboxStorage.GetAuthorizeUrl(key, pkce), BrowserLaunchMode.SystemPreferred);
        var code = await DisplayPromptAsync("Connect Dropbox", "Approve access in the browser, then paste the code Dropbox shows:");
        if (string.IsNullOrWhiteSpace(code)) return;
        await Busy(async () =>
        {
            _s.DropboxRefreshToken = await DropboxStorage.ExchangeCodeAsync(key, code, pkce);
            _status.Text = "✔ Dropbox connected.";
        });
    }

    private async Task ConnectGoogleAsync()
    {
        var id = _gId.Text?.Trim() ?? "";
        var secret = _gSecret.Text?.Trim() is { Length: > 0 } s ? s : _s.GoogleClientSecret;
        if (id == "" || secret == "") { _status.Text = "Enter the client ID and secret first."; return; }
        _s.GoogleClientSecret = secret;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _status.Text = "Approve access in the browser, then come back to this app.";
        await Busy(async () =>
        {
            _s.GoogleRefreshToken = await GoogleDriveStorage.AuthorizeAsync(id, secret,
                url => MainThread.BeginInvokeOnMainThread(() => Browser.Default.OpenAsync(url, BrowserLaunchMode.External)), cts.Token);
            _status.Text = "✔ Google Drive connected.";
        });
    }

    private async Task SaveAsync()
    {
        _s.Provider = Kind;
        switch (Kind)
        {
            case ProviderKind.GitHub:
                _s.GitHubOwner = T(_ghOwner); _s.GitHubRepo = T(_ghRepo);
                _s.GitHubPath = T(_ghPath) is { Length: > 0 } p ? p : "vault.pwv";
                _s.GitHubBranch = T(_ghBranch) is { Length: > 0 } b ? b : "main";
                if (T(_ghToken) != "") _s.GitHubToken = T(_ghToken);
                break;
            case ProviderKind.Dropbox:
                _s.DropboxAppKey = T(_dbxKey);
                _s.DropboxPath = T(_dbxPath) is { Length: > 0 } dp ? dp : "/vault.pwv";
                break;
            case ProviderKind.GoogleDrive:
                _s.GoogleClientId = T(_gId);
                if (T(_gSecret) != "") _s.GoogleClientSecret = T(_gSecret);
                _s.GoogleFileName = T(_gFile) is { Length: > 0 } fn ? fn : "vault.pwv";
                break;
        }

        var (storage, error) = _s.CreateStorage();
        if (storage is null) { _status.Text = error; return; }

        await Busy(async () =>
        {
            _status.Text = "Checking connection…";
            if (storage is GitHubStorage gh && await gh.VerifyAsync() is { } warning &&
                !await DisplayAlertAsync("Public repository", warning, "Use anyway", "Cancel"))
            {
                _status.Text = ""; return;
            }
            await storage.DownloadAsync();
            await _s.SaveAsync();
            _ghToken.Text = _gSecret.Text = "";
            await _onSaved(_s);
        });
    }

    private async Task Busy(Func<Task> work)
    {
        _busy.IsRunning = true; IsEnabled = false;
        try { await work(); }
        catch (OperationCanceledException) { _status.Text = "Timed out."; }
        catch (Exception ex) { _status.Text = Ui.Describe(ex); }
        finally { _busy.IsRunning = false; IsEnabled = true; }
    }

    private static string T(Entry e) => e.Text?.Trim() ?? "";
}
