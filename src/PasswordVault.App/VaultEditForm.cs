using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;

namespace PasswordVault.App;

internal enum VaultEditMode { Add, Edit, Copy }

/// <summary>
/// Add a vault (new, or one that already exists in storage), rename/remove one, or choose where to copy one.
/// A vault's location never changes in place: Copy copies, verifies and optionally switches; otherwise remove and add it again.
/// </summary>
internal sealed class VaultEditForm : Form
{
    private readonly AppSettings _settings;
    private readonly VaultEditMode _mode;
    private readonly VaultProfile _vault;
    private readonly TextBox _name = new();
    private readonly ComboBox _storage = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _ghOwner = new(), _ghRepo = new(), _ghPath = new(), _ghBranch = new(), _dbxPath = new(), _gFile = new(), _local = new();
    private readonly TableLayoutPanel _fields = Ui.Grid(3);
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(12, 4, 12, 4), ForeColor = Color.DimGray };
    private List<StorageAccount?> _options = new();

    /// <summary>Add: the new vault. Copy: a profile carrying the chosen destination. Edit: the vault (possibly removed).</summary>
    public VaultProfile Result { get; private set; }
    public bool Removed { get; private set; }

    /// <summary>Copy: true = use the copy from now on; false = keep it as a backup only.</summary>
    public bool UseCopy { get; private set; }

    public VaultEditForm(AppSettings settings, VaultEditMode mode, VaultProfile? existing)
    {
        _settings = settings; _mode = mode;
        _vault = existing?.Clone() ?? new VaultProfile { Name = settings.Profiles.SuggestVaultName() };
        Result = _vault;
        var host = GuidePanel.ScrollingDialog(this,
            mode switch { VaultEditMode.Add => "Add vault", VaultEditMode.Copy => $"Copy \"{_vault.Name}\"", _ => _vault.Name }, height: 640);

        _name.Text = _vault.Name;
        _ghPath.Text = "vault.pwv"; _ghBranch.Text = "main"; _dbxPath.Text = "/vault.pwv"; _gFile.Text = "vault.pwv";
        _local.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"{SafeFileName(_vault.Name)}.pwv");
        _storage.SelectedIndexChanged += (_, _) => ShowLocationFields();

        var g = Ui.Grid(3);
        g.Dock = DockStyle.Top;
        Button primary;
        switch (mode)
        {
            case VaultEditMode.Add:
                GuidePanel.Note(g, "Create a new vault, or open one you already made on another device by entering the same storage and location.", 0);
                Ui.Row(g, "Name:", _name, 2);
                Ui.Row(g, "Stored in:", _storage);
                g.Controls.Add(Ui.Button("Connect account…", (_, _) => ConnectAccount()));
                primary = Ui.Button("Add vault", async (_, _) => await AddAsync());
                break;
            case VaultEditMode.Copy:
                GuidePanel.Note(g, $"Currently in: {_vault.Location}\n\nThe vault is copied to the new place and checked. You then choose whether to use " +
                                   "the copy from now on, or keep it only as a backup. Either way the original file stays where it is.", 0);
                Ui.Row(g, "Copy to:", _storage);
                g.Controls.Add(Ui.Button("Connect account…", (_, _) => ConnectAccount()));
                primary = Ui.Button("Copy vault here", async (_, _) => await CopyAsync());
                break;
            default:
                Ui.Row(g, "Name:", _name, 2);
                GuidePanel.Note(g, $"Stored in: {_vault.Location}\n\nTo store it somewhere else, unlock it and use Vault ▾ → Copy vault to another storage.");
                primary = Ui.Button("Save name", (_, _) => Rename());
                break;
        }
        _fields.Dock = DockStyle.Top;
        _fields.Padding = new Padding(0);
        g.Controls.Add(_fields);
        g.SetColumnSpan(_fields, 3);
        host.Controls.Add(g);

        var cancel = Ui.Button("Cancel", result: DialogResult.Cancel);
        CancelButton = cancel;
        var buttons = Ui.Buttons(cancel, primary);
        if (mode == VaultEditMode.Edit) buttons.Controls.Add(Ui.Button("Remove from this PC…", async (_, _) => await RemoveAsync()));
        AcceptButton = primary;

        Controls.Add(host);
        Controls.Add(_status);
        if (mode != VaultEditMode.Edit) Controls.Add(GuidePanel.Disclaimer(ClientSize.Width));
        Controls.Add(buttons);
        if (mode != VaultEditMode.Edit) RefreshStorageOptions(null);
    }

    private void RefreshStorageOptions(string? selectAccountId)
    {
        _options = _settings.Profiles.Accounts.Cast<StorageAccount?>().Append(null).ToList();
        _storage.Items.Clear();
        foreach (var a in _options) _storage.Items.Add(a is null ? "This computer only (a file you choose)" : $"{a.Name}");
        var index = selectAccountId is null ? 0 : _options.FindIndex(o => o?.Id == selectAccountId);
        _storage.SelectedIndex = Math.Max(0, index);
    }

    private StorageAccount? SelectedAccount => _storage.SelectedIndex >= 0 && _storage.SelectedIndex < _options.Count ? _options[_storage.SelectedIndex] : null;

    private void ShowLocationFields()
    {
        _fields.SuspendLayout();
        _fields.Controls.Clear();
        _status.Text = "";
        var a = SelectedAccount;
        switch (a?.Kind)
        {
            case ProviderKind.GitHub:
                if (_ghOwner.Text == "" && a.Name.StartsWith("GitHub (") && a.Name.EndsWith(')')) _ghOwner.Text = a.Name["GitHub (".Length..^1];
                Ui.Row(_fields, "Repository owner:", _ghOwner, 2);
                Ui.Row(_fields, "Repository:", _ghRepo, 2);
                Ui.Row(_fields, "File path in repo:", _ghPath, 2);
                Ui.Row(_fields, "Branch:", _ghBranch, 2);
                GuidePanel.Note(_fields, SetupGuides.GitHubLocationHint);
                break;
            case ProviderKind.Dropbox:
                Ui.Row(_fields, "File path:", _dbxPath, 2);
                GuidePanel.Note(_fields, SetupGuides.DropboxLocationHint);
                break;
            case ProviderKind.GoogleDrive:
                Ui.Row(_fields, "File name in Drive:", _gFile, 2);
                GuidePanel.Note(_fields, SetupGuides.GoogleDriveLocationHint);
                break;
            default:
                Ui.Row(_fields, "Vault file:", _local);
                _fields.Controls.Add(Ui.Button("Browse…", (_, _) =>
                {
                    using var d = new SaveFileDialog { Filter = "Password vault (*.pwv)|*.pwv", FileName = _local.Text, OverwritePrompt = false };
                    if (d.ShowDialog(this) == DialogResult.OK) _local.Text = d.FileName;
                }));
                GuidePanel.Note(_fields, "Not synced. Tip: a file in a folder synced by OneDrive/Dropbox/Drive desktop also works, but then that program handles conflicts.");
                break;
        }
        _fields.ResumeLayout();
    }

    private VaultProfile Candidate()
    {
        var a = SelectedAccount;
        var v = _vault.Clone();
        v.Name = _name.Text.Trim();
        v.Kind = a?.Kind ?? ProviderKind.LocalFile;
        v.AccountId = a?.Id;
        v.GitHubOwner = _ghOwner.Text.Trim(); v.GitHubRepo = _ghRepo.Text.Trim();
        v.GitHubPath = _ghPath.Text.Trim() is { Length: > 0 } p ? p : "vault.pwv";
        v.GitHubBranch = _ghBranch.Text.Trim() is { Length: > 0 } b ? b : "main";
        v.DropboxPath = _dbxPath.Text.Trim() is { Length: > 0 } d ? d : "/vault.pwv";
        v.GoogleFileName = _gFile.Text.Trim() is { Length: > 0 } f ? f : "vault.pwv";
        v.LocalPath = v.Kind == ProviderKind.LocalFile ? _local.Text.Trim() : "";
        return v;
    }

    private async Task<(IVaultStorage Storage, bool Exists)?> CheckAsync(VaultProfile v)
    {
        if (v.Validate(_settings.Profiles) is { } error) { _status.Text = error; return null; }
        if (_settings.Profiles.FindSameLocation(v, v.Id) is { } other) { _status.Text = $"\"{other.Name}\" already uses that file."; return null; }
        var (storage, problem) = await StorageFactory.CreateAsync(v, _settings.Profiles, _settings.SecretStore);
        if (storage is null) { _status.Text = problem; return null; }
        _status.Text = "Checking the location…";
        if (storage is GitHubStorage gh && await gh.VerifyAsync() is { } warning &&
            MessageBox.Show(this, warning + "\n\nUse it anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            _status.Text = ""; return null;
        }
        var exists = await storage.DownloadAsync() is not null;
        _status.Text = "";
        return (storage, exists);
    }

    private async Task AddAsync() => await Busy(async () =>
    {
        var v = Candidate();
        if (await CheckAsync(v) is null) return;
        _settings.Profiles.Vaults.Add(v);
        _settings.Profiles.LastVaultId = v.Id;
        _settings.Save();
        Result = v;
        DialogResult = DialogResult.OK;
    });

    private async Task CopyAsync() => await Busy(async () =>
    {
        var target = Candidate();
        target.Name = _vault.Name;
        if (target.LocationKey(_settings.Profiles) == _vault.LocationKey(_settings.Profiles)) { _status.Text = "That's where the vault already is."; return; }
        if (await CheckAsync(target) is not { } ok) return;
        if (ok.Exists) { _status.Text = "There is already a vault file there. Choose another file name or path."; return; }
        var useIt = new TaskDialogCommandLinkButton("Copy and use the copy from now on",
            "The vault is used from the new place; the original file stays where it is.");
        var backup = new TaskDialogCommandLinkButton("Copy as a backup only",
            "Keep using the vault where it is now; the copy is a snapshot you can open later with Add vault.");
        var choice = TaskDialog.ShowDialog(this, new TaskDialogPage
        {
            Caption = "Copy vault",
            Heading = $"Copy \"{_vault.Name}\" to {target.Location}",
            Text = $"The original at {_vault.Location} is not changed.",
            Icon = TaskDialogIcon.Information,
            Buttons = { useIt, backup, TaskDialogButton.Cancel },
        });
        if (choice != useIt && choice != backup) return;
        UseCopy = choice == useIt;
        Result = target;
        DialogResult = DialogResult.OK;
    });

    private void Rename()
    {
        var name = _name.Text.Trim();
        if (name == "") { _status.Text = "Give the vault a name."; return; }
        if (_settings.Profiles.Vault(_vault.Id) is { } stored) { stored.Name = name; _settings.Save(); }
        DialogResult = DialogResult.OK;
    }

    private async Task RemoveAsync()
    {
        if (MessageBox.Show(this, $"Remove \"{_vault.Name}\" from this PC?\n\nThe vault file itself is NOT deleted from {_vault.Location}; you can add it again later.",
                "Remove vault", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        if (_settings.Profiles.Vault(_vault.Id) is { } stored) await _settings.RemoveVaultAsync(stored);
        Removed = true;
        DialogResult = DialogResult.OK;
    }

    private void ConnectAccount()
    {
        var kind = ManageForm.AskProvider(this);
        if (kind is null) return;
        using var f = new AccountForm(_settings, null, kind.Value);
        if (f.ShowDialog(this) == DialogResult.OK) RefreshStorageOptions(f.Account.Id);
    }

    private async Task Busy(Func<Task> work)
    {
        await Task.Yield();   // finish the button click before any dialog opens
        UseWaitCursor = true; Enabled = false;
        try { await work(); }
        catch (Exception ex) { _status.Text = Ui.Describe(ex); }
        finally { UseWaitCursor = false; Enabled = true; }
    }

    private static string SafeFileName(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim() is { Length: > 0 } n ? n : "vault";
}
