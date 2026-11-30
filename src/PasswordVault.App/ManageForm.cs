using PasswordVault.Core.Profiles;

namespace PasswordVault.App;

/// <summary>This PC's vaults and connected accounts.</summary>
internal sealed class ManageForm : Form
{
    private readonly AppSettings _settings;
    private readonly ListView _vaults = List(("Vault", 170), ("Stored in", 390));
    private readonly ListView _accounts = List(("Account", 220), ("Type", 120), ("Vaults", 80));

    /// <summary>A vault the user just added (to select it on the unlock screen).</summary>
    public VaultProfile? AddedVault { get; private set; }

    public ManageForm(AppSettings settings)
    {
        _settings = settings;
        Text = "Manage vaults";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(640, 560);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(Heading("Vaults"));
        layout.Controls.Add(_vaults);
        layout.Controls.Add(Row(Ui.Button("Add vault…", (_, _) => AddVault()), Ui.Button("Edit / remove…", (_, _) => EditVault())));
        layout.Controls.Add(Heading("Accounts"));
        layout.Controls.Add(new Label { Text = "Connect GitHub, Dropbox or Google Drive once, then keep any number of vaults on it.", AutoSize = true, ForeColor = Color.DimGray });
        layout.Controls.Add(_accounts);
        layout.Controls.Add(Row(Ui.Button("Connect account…", (_, _) => ConnectAccount()), Ui.Button("Reconnect / rename…", (_, _) => EditAccount()),
            Ui.Button("Remove…", (_, _) => RemoveAccount())));

        _vaults.DoubleClick += (_, _) => EditVault();
        _accounts.DoubleClick += (_, _) => EditAccount();

        var close = Ui.Button("Close", result: DialogResult.OK);
        AcceptButton = CancelButton = close;
        Controls.Add(layout);
        Controls.Add(Ui.Buttons(close));
        Refresh2();
    }

    private static ListView List(params (string Title, int Width)[] columns)
    {
        var l = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill };
        foreach (var (t, w) in columns) l.Columns.Add(t, w);
        return l;
    }

    private static Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font(Ui.Base, FontStyle.Bold), Margin = new Padding(0, 8, 0, 4) };

    private static FlowLayoutPanel Row(params Control[] c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        p.Controls.AddRange(c);
        return p;
    }

    private void Refresh2()
    {
        _vaults.Items.Clear();
        foreach (var v in _settings.Profiles.Vaults) _vaults.Items.Add(new ListViewItem([v.Name, v.Location]) { Tag = v });
        _accounts.Items.Clear();
        foreach (var a in _settings.Profiles.Accounts)
            _accounts.Items.Add(new ListViewItem([a.Name, StorageAccount.KindName(a.Kind), _settings.Profiles.VaultsUsing(a).Count().ToString()]) { Tag = a });
    }

    private void AddVault()
    {
        using var f = new VaultEditForm(_settings, VaultEditMode.Add, null);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        AddedVault = f.Result;
        DialogResult = DialogResult.OK;   // go straight to unlocking / creating it
    }

    private void EditVault()
    {
        if (_vaults.SelectedItems.Count != 1) { MessageBox.Show(this, "Select a vault first."); return; }
        using var f = new VaultEditForm(_settings, VaultEditMode.Edit, (VaultProfile)_vaults.SelectedItems[0].Tag!);
        f.ShowDialog(this);
        Refresh2();
    }

    internal static ProviderKind? AskProvider(IWin32Window owner)
    {
        ProviderKind? chosen = null;
        using var f = new Form
        {
            Text = "Connect an account", Font = Ui.Base, Icon = Ui.AppIcon, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        var p = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(12), FlowDirection = FlowDirection.TopDown };
        p.Controls.Add(new Label { Text = "Which service?", AutoSize = true });
        foreach (var k in new[] { ProviderKind.GitHub, ProviderKind.Dropbox, ProviderKind.GoogleDrive })
        {
            var kind = k;
            p.Controls.Add(Ui.Button(StorageAccount.KindName(k), (_, _) => { chosen = kind; f.DialogResult = DialogResult.OK; }));
        }
        f.Controls.Add(p);
        return f.ShowDialog(owner) == DialogResult.OK ? chosen : null;
    }

    private void ConnectAccount()
    {
        if (AskProvider(this) is not { } kind) return;
        using var f = new AccountForm(_settings, null, kind);
        f.ShowDialog(this);
        Refresh2();
    }

    private StorageAccount? SelectedAccount() =>
        _accounts.SelectedItems.Count == 1 ? (StorageAccount)_accounts.SelectedItems[0].Tag! : null;

    private void EditAccount()
    {
        if (SelectedAccount() is not { } a) { MessageBox.Show(this, "Select an account first."); return; }
        using var f = new AccountForm(_settings, a, a.Kind);
        f.ShowDialog(this);
        Refresh2();
    }

    private void RemoveAccount()
    {
        if (SelectedAccount() is not { } a) { MessageBox.Show(this, "Select an account first."); return; }
        var used = _settings.Profiles.VaultsUsing(a).Select(v => v.Name).ToList();
        if (used.Count > 0) { MessageBox.Show(this, $"These vaults use this account: {string.Join(", ", used)}. Move or remove them first.", "Account in use"); return; }
        if (MessageBox.Show(this, $"Remove \"{a.Name}\" from this PC? Nothing is deleted from {StorageAccount.KindName(a.Kind)}.", "Remove account",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _settings.RemoveAccount(a);
        Refresh2();
    }
}
