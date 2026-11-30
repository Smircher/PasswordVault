using PasswordVault.Core.Storage;

namespace PasswordVault.App;

/// <summary>Choose and connect the place the encrypted vault is stored.</summary>
internal sealed class StorageForm : Form
{
    private readonly AppSettings _s;
    private readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Panel _host = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(12, 0, 12, 4), ForeColor = Color.DimGray };

    // GitHub
    private readonly TextBox _ghOwner = new(), _ghRepo = new(), _ghPath = new(), _ghBranch = new(),
        _ghToken = new() { UseSystemPasswordChar = true };
    // Dropbox
    private readonly TextBox _dbxKey = new(), _dbxPath = new();
    private string? _dbxRefresh;
    // Google
    private readonly TextBox _gId = new(), _gSecret = new() { UseSystemPasswordChar = true }, _gFile = new();
    private string? _gRefresh;
    // Local
    private readonly TextBox _localPath = new();

    public AppSettings Result => _s;

    public StorageForm(AppSettings current)
    {
        _s = current.Clone();
        Text = "Vault storage";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        // Fixed size that fits the screen; long setup guides scroll inside instead of pushing buttons off-screen.
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 800);
        ClientSize = new Size(Math.Min(660, work.Width - 40), Math.Min(820, work.Height - 60));

        _kind.Items.AddRange(["GitHub (private repository)", "Dropbox", "Google Drive", "Local file only (no cloud)"]);
        _kind.SelectedIndex = (int)(_s.Provider ?? ProviderKind.GitHub);
        _kind.SelectedIndexChanged += (_, _) => ShowPanel();

        _ghOwner.Text = _s.GitHubOwner; _ghRepo.Text = _s.GitHubRepo; _ghPath.Text = _s.GitHubPath; _ghBranch.Text = _s.GitHubBranch;
        _ghToken.PlaceholderText = _s.GitHubTokenProtected is null ? "github_pat_..." : "(saved – leave blank to keep)";
        _dbxKey.Text = _s.DropboxAppKey; _dbxPath.Text = _s.DropboxPath;
        _gId.Text = _s.GoogleClientId; _gFile.Text = _s.GoogleFileName;
        _gSecret.PlaceholderText = _s.GoogleClientSecretProtected is null ? "" : "(saved – leave blank to keep)";
        _localPath.Text = _s.LocalPath;

        var top = Ui.Grid();
        top.Dock = DockStyle.Top;
        Ui.Row(top, "Store vault in:", _kind);
        top.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DimGray,
            Text = "Your vault is encrypted on this computer before upload. The provider only ever receives ciphertext.",
        });
        top.SetColumnSpan(top.Controls[^1], 2);

        var save = Ui.Button("Save", async (_, _) => await SaveAsync());
        var cancel = Ui.Button("Cancel", result: DialogResult.Cancel);
        CancelButton = cancel;

        Controls.Add(_host);
        Controls.Add(top);
        Controls.Add(_status);
        // A bottom-docked label does not auto-size its height, so measure the wrapped text for the window width.
        var noticeFont = new Font(Ui.Base.FontFamily, 8.25f);
        var noticeHeight = TextRenderer.MeasureText(SetupGuides.Disclaimer, noticeFont, new Size(ClientSize.Width - 24, 0),
            TextFormatFlags.WordBreak).Height + 10;
        Controls.Add(new Label
        {
            Text = SetupGuides.Disclaimer, Dock = DockStyle.Bottom, Height = noticeHeight,
            ForeColor = Color.DimGray, Font = noticeFont, Padding = new Padding(12, 6, 12, 0),
        });
        Controls.Add(Ui.Buttons(cancel, save));
        ShowPanel();
    }

    private void ShowPanel()
    {
        _host.Controls.Clear();
        var g = Ui.Grid(3);
        _status.Text = "";
        switch ((ProviderKind)_kind.SelectedIndex)
        {
            case ProviderKind.GitHub:
                Guide(g, SetupGuides.GitHub);
                Ui.Row(g, "Owner (user or org):", _ghOwner, 2);
                Ui.Row(g, "Private repository:", _ghRepo, 2);
                Ui.Row(g, "File path in repo:", _ghPath, 2);
                Ui.Row(g, "Branch:", _ghBranch, 2);
                Ui.Row(g, "Access token:", _ghToken, 2);
                Note(g, SetupGuides.GitHub.OtherDevices);
                break;
            case ProviderKind.Dropbox:
                Guide(g, SetupGuides.Dropbox);
                Ui.Row(g, "App key:", _dbxKey, 2);
                Ui.Row(g, "File path:", _dbxPath, 2);
                g.Controls.Add(new Label());
                g.Controls.Add(Ui.Button(_s.DropboxRefreshTokenProtected is null ? "Connect Dropbox…" : "Reconnect Dropbox…",
                    async (_, _) => await ConnectDropboxAsync()));
                g.Controls.Add(new Label());
                Note(g, SetupGuides.Dropbox.OtherDevices);
                break;
            case ProviderKind.GoogleDrive:
                Guide(g, SetupGuides.GoogleDrive);
                Ui.Row(g, "OAuth client ID:", _gId, 2);
                Ui.Row(g, "Client secret:", _gSecret, 2);
                Ui.Row(g, "File name in Drive:", _gFile, 2);
                g.Controls.Add(new Label());
                g.Controls.Add(Ui.Button(_s.GoogleRefreshTokenProtected is null ? "Connect Google Drive…" : "Reconnect Google Drive…",
                    async (_, _) => await ConnectGoogleAsync()));
                g.Controls.Add(new Label());
                Note(g, SetupGuides.GoogleDrive.OtherDevices);
                break;
            case ProviderKind.LocalFile:
                Guide(g, SetupGuides.LocalFile);
                Ui.Row(g, "Vault file:", _localPath);
                g.Controls.Add(Ui.Button("Browse…", (_, _) =>
                {
                    using var d = new SaveFileDialog { Filter = "Password vault (*.pwv)|*.pwv", FileName = _localPath.Text, OverwritePrompt = false };
                    if (d.ShowDialog(this) == DialogResult.OK) _localPath.Text = d.FileName;
                }));
                Note(g, "Tip: putting this file in a folder synced by OneDrive/Dropbox/Drive desktop also works, but conflicts are then handled by that client, not by Password Vault.");
                break;
        }
        g.Dock = DockStyle.Top;   // let the panel scroll rather than squeeze the grid
        _host.Controls.Add(g);
        _host.AutoScrollPosition = Point.Empty;
    }

    /// <summary>Numbered setup steps, each with a link to the right web page where one is needed.</summary>
    private static void Guide(TableLayoutPanel g, SetupGuide guide)
    {
        var box = new GroupBox { Text = "How to set this up", AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8), Margin = new Padding(3, 0, 3, 10) };
        var steps = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var intro = new Label { Text = guide.Intro, AutoSize = true, MaximumSize = new Size(500, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 4, 3, 6) };
        steps.Controls.Add(intro);
        steps.SetColumnSpan(intro, 2);

        for (var i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            steps.Controls.Add(new Label
            {
                Text = $"{i + 1}.", AutoSize = true, Font = new Font(Ui.Base, FontStyle.Bold), Margin = new Padding(3, 4, 2, 0),
            });
            var cell = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            cell.Controls.Add(new Label { Text = step.Text, AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(3, 4, 3, 0) });
            if (step.Url is { } url)
            {
                var link = new LinkLabel { Text = $"{step.LinkText ?? "Open"} ↗", AutoSize = true, Margin = new Padding(3, 2, 3, 0) };
                link.LinkClicked += (_, _) => Ui.OpenBrowser(url);
                cell.Controls.Add(link);
            }
            steps.Controls.Add(cell);
        }
        box.Controls.Add(steps);
        g.Controls.Add(box);
        g.SetColumnSpan(box, 3);
    }

    private static void Note(TableLayoutPanel g, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var l = new Label { Text = text, AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 10, 3, 3) };
        g.Controls.Add(l);
        g.SetColumnSpan(l, 3);
    }
    private async Task ConnectDropboxAsync()
    {
        var key = _dbxKey.Text.Trim();
        if (key == "") { MessageBox.Show(this, "Enter your Dropbox app key first."); return; }
        var pkce = PkcePair.Create();
        Ui.OpenBrowser(DropboxStorage.GetAuthorizeUrl(key, pkce));
        var code = Ui.Prompt(this, "Connect Dropbox", "Approve access in the browser, then paste the code Dropbox shows:");
        if (string.IsNullOrWhiteSpace(code)) return;
        try
        {
            UseWaitCursor = true;
            _dbxRefresh = await DropboxStorage.ExchangeCodeAsync(key, code, pkce);
            _status.Text = "✔ Dropbox connected.";
        }
        catch (Exception ex) { Ui.Error(this, ex); }
        finally { UseWaitCursor = false; }
    }

    private async Task ConnectGoogleAsync()
    {
        var id = _gId.Text.Trim();
        var secret = _gSecret.Text.Trim() is { Length: > 0 } s ? s : AppSettings.Unprotect(_s.GoogleClientSecretProtected);
        if (id == "" || secret == "") { MessageBox.Show(this, "Enter the OAuth client ID and client secret first."); return; }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            _status.Text = "Waiting for you to approve access in the browser…";
            Enabled = false;
            _gRefresh = await GoogleDriveStorage.AuthorizeAsync(id, secret, Ui.OpenBrowser, cts.Token);
            _status.Text = "✔ Google Drive connected.";
        }
        catch (OperationCanceledException) { _status.Text = "Timed out waiting for Google sign-in."; }
        catch (Exception ex) { _status.Text = ""; Ui.Error(this, ex); }
        finally { Enabled = true; Activate(); }
    }

    private async Task SaveAsync()
    {
        var kind = (ProviderKind)_kind.SelectedIndex;
        _s.Provider = kind;
        switch (kind)
        {
            case ProviderKind.GitHub:
                _s.GitHubOwner = _ghOwner.Text.Trim(); _s.GitHubRepo = _ghRepo.Text.Trim();
                _s.GitHubPath = _ghPath.Text.Trim() is { Length: > 0 } p ? p : "vault.pwv";
                _s.GitHubBranch = _ghBranch.Text.Trim() is { Length: > 0 } b ? b : "main";
                if (_ghToken.Text.Trim() != "") _s.GitHubTokenProtected = AppSettings.Protect(_ghToken.Text.Trim());
                break;
            case ProviderKind.Dropbox:
                _s.DropboxAppKey = _dbxKey.Text.Trim();
                _s.DropboxPath = _dbxPath.Text.Trim() is { Length: > 0 } dp ? dp : "/vault.pwv";
                if (_dbxRefresh is not null) _s.DropboxRefreshTokenProtected = AppSettings.Protect(_dbxRefresh);
                break;
            case ProviderKind.GoogleDrive:
                _s.GoogleClientId = _gId.Text.Trim();
                if (_gSecret.Text.Trim() != "") _s.GoogleClientSecretProtected = AppSettings.Protect(_gSecret.Text.Trim());
                _s.GoogleFileName = _gFile.Text.Trim() is { Length: > 0 } fn ? fn : "vault.pwv";
                if (_gRefresh is not null) _s.GoogleRefreshTokenProtected = AppSettings.Protect(_gRefresh);
                break;
            case ProviderKind.LocalFile:
                _s.LocalPath = _localPath.Text.Trim();
                break;
        }

        var (storage, error) = _s.CreateStorage();
        if (storage is null) { MessageBox.Show(this, error, Text); return; }

        // Check the connection now rather than at unlock time.
        try
        {
            UseWaitCursor = true; Enabled = false;
            _status.Text = "Checking connection…";
            if (storage is GitHubStorage gh && await gh.VerifyAsync() is { } warning &&
                MessageBox.Show(this, warning + "\n\nContinue anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            await storage.DownloadAsync();
        }
        catch (Exception ex) { Ui.Error(this, ex); return; }
        finally { UseWaitCursor = false; Enabled = true; _status.Text = ""; }

        _s.Save();
        DialogResult = DialogResult.OK;
    }
}
