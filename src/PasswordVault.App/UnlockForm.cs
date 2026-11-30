using PasswordVault.Core.Crypto;
using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.App;

/// <summary>Pick a vault, then unlock it (or create it, if its location is still empty).</summary>
internal sealed class UnlockForm : Form
{
    private const int MinMasterLength = 12;

    private readonly AppSettings _settings;
    private VaultProfile? _vault;
    private IVaultStorage? _storage;
    private bool _creating;
    private int _detectVersion;   // ignore an older detect's result after the user switched vaults
    private bool _loadingList;

    private readonly ComboBox _vaultList = new() { Name = "VaultList", DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly Label _where = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(440, 0) };
    private readonly Label _mode = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly TextBox _pw = new() { Name = "MasterPassword", UseSystemPasswordChar = true, Width = 300 };
    private readonly TextBox _confirm = new() { Name = "ConfirmPassword", UseSystemPasswordChar = true };
    private readonly Label _confirmLabel = new() { Text = "Confirm:", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _hint = new() { Name = "Hint", AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(440, 0) };
    private readonly Button _go;
    private readonly Button _hello;
    private QuickUnlockRecord? _record;
    private bool _autoPrompted;          // the one automatic Hello prompt has been used (or is not wanted)
    private bool _promptForNextVault;    // the user just picked a vault from the list: ask Hello for it

    public VaultSession? Session { get; private set; }
    public SyncResult? OpenResult { get; private set; }
    public VaultProfile? Vault => _vault;

    /// <param name="autoPrompt">True at start-up or after an automatic lock: prompt Windows Hello at once.
    /// False after the user pressed Lock / Switch vault: show the vault list and wait.</param>
    public UnlockForm(AppSettings settings, bool autoPrompt)
    {
        _settings = settings;
        _autoPrompted = !autoPrompt;
        Text = "Password Vault";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(500, 0);

        var g = Ui.Grid();
        Ui.Row(g, "Vault:", _vaultList);
        g.Controls.Add(_mode); g.SetColumnSpan(_mode, 2);
        g.Controls.Add(_where); g.SetColumnSpan(_where, 2);
        Ui.Row(g, "Master password:", _pw);
        g.Controls.Add(_confirmLabel);
        _confirm.Dock = DockStyle.Fill;
        g.Controls.Add(_confirm);
        g.Controls.Add(_hint); g.SetColumnSpan(_hint, 2);

        _go = Ui.Button("Unlock", async (_, _) => await GoAsync());
        _hello = Ui.Button("Windows Hello", async (_, _) => await HelloAsync());
        _hello.Visible = false;
        var manage = Ui.Button("Manage vaults…", async (_, _) => await ManageAsync());
        var quit = Ui.Button("Quit", result: DialogResult.Cancel);
        AcceptButton = _go; CancelButton = quit;
        _vaultList.SelectedIndexChanged += async (_, _) =>
        {
            if (_loadingList || _vaultList.SelectedIndex < 0) return;
            var chosen = _settings.Profiles.Vaults[_vaultList.SelectedIndex];
            if (chosen.Id == _vault?.Id) return;
            _promptForNextVault = true;
            await SelectAsync(chosen);
        };

        Controls.Add(g);
        var buttons = Ui.Buttons(_go, quit);
        buttons.Controls.Add(_hello);
        buttons.Controls.Add(manage);
        Controls.Add(buttons);
        Shown += async (_, _) =>
        {
            if (_settings.Profiles.Vaults.Count == 0) await ManageAsync(firstRun: true);
            else await LoadListAsync(_settings.Profiles.LastVault);
        };
    }

    private async Task LoadListAsync(VaultProfile? select)
    {
        var vaults = _settings.Profiles.Vaults;
        _loadingList = true;
        _vaultList.Items.Clear();
        foreach (var v in vaults) _vaultList.Items.Add(v.Name);
        _loadingList = false;
        if (vaults.Count == 0)
        {
            _vault = null; _storage = null;
            _mode.Text = "No vaults yet";
            _where.Text = "";
            _hint.Text = "Use Manage vaults… to add one.";
            _go.Enabled = _pw.Enabled = false;
            _confirm.Visible = _confirmLabel.Visible = _hello.Visible = false;
            return;
        }
        var target = select is not null ? _settings.Profiles.Vault(select.Id) ?? vaults[0] : vaults[0];
        _loadingList = true;
        _vaultList.SelectedIndex = vaults.IndexOf(target);
        _loadingList = false;
        await SelectAsync(target);
    }

    private async Task SelectAsync(VaultProfile v)
    {
        _vault = v;
        _record = null;
        _hello.Visible = false;
        _pw.Clear(); _confirm.Clear();
        _settings.Profiles.LastVaultId = v.Id;
        _settings.Save();
        await DetectAsync();
    }

    private async Task DetectAsync()
    {
        if (_vault is not { } v) return;
        var version = ++_detectVersion;
        SetBusy(true, "Connecting…");
        _mode.Text = v.Name;
        _where.Text = v.Location;
        (_storage, var error) = await StorageFactory.CreateAsync(v, _settings.Profiles, _settings.SecretStore);
        if (_storage is null) { SetBusy(false, error); _go.Enabled = false; return; }
        try
        {
            var exists = await VaultSession.ExistsAsync(_storage, AppSettings.CachePath(v));
            if (version != _detectVersion) return;
            _creating = !exists;
            _mode.Text = _creating ? $"Create \"{v.Name}\"" : $"Unlock \"{v.Name}\"";
            _go.Text = _creating ? "Create" : "Unlock";
            _confirm.Visible = _confirmLabel.Visible = _creating;
            SetBusy(false, _creating
                ? $"No vault file there yet. Choose a strong master password for this vault (at least {MinMasterLength} characters; " +
                  "4–6 random words is ideal). It cannot be recovered. (If this vault exists on another device, check the location matches.)"
                : "");
            _go.Enabled = _pw.Enabled = true;
            _pw.Focus();
            if (!_creating) await PrepareHelloAsync();
        }
        catch (Exception ex)
        {
            if (version != _detectVersion) return;
            SetBusy(false, Ui.Describe(ex));
            _go.Enabled = false;
        }
    }

    /// <summary>Shows the Windows Hello option when it is set up for this vault, and prompts automatically once.</summary>
    private async Task PrepareHelloAsync()
    {
        _record = _vault is not null && await HelloUnlock.IsAvailableAsync() ? HelloUnlock.Load(_settings, _vault) : null;
        _hello.Visible = false;
        if (_record is null) return;
        if (_record.PasswordDue(DateTimeOffset.UtcNow))
        {
            _hint.Text = "Please enter your master password – it's required every 14 days so you don't forget it.";
            return;
        }
        _hello.Visible = true;
        var prompt = _promptForNextVault || !_autoPrompted;
        _promptForNextVault = false;
        _autoPrompted = true;
        if (prompt) await HelloAsync();
    }

    private async Task HelloAsync()
    {
        if (_storage is null || _vault is null || _record is null) return;
        var vault = _vault;
        SetBusy(true, "Waiting for Windows Hello…");
        byte[]? key = null;
        try
        {
            key = await HelloUnlock.UnlockAsync(_record);
            if (key is null) { SetBusy(false, ""); _pw.Focus(); return; }   // cancelled: use the password
            SetBusy(true, "Unlocking…");
            (Session, OpenResult) = await VaultSession.OpenWithKeyAsync(_storage, AppSettings.CachePath(vault), key, _record.SaltBytes);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is QuickUnlockOutdatedException or QuickUnlockFailedException)
        {
            await HelloUnlock.DisableAsync(_settings, vault);
            _record = null; _hello.Visible = false;
            SetBusy(false, ex.Message);
            _pw.Focus();
        }
        catch (Exception ex) { SetBusy(false, Ui.Describe(ex)); }
        finally
        {
            if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            if (DialogResult != DialogResult.OK) SetBusy(false, null);
        }
    }

    /// <summary>After a master-password unlock: refresh the 14-day reminder, or offer Windows Hello once per vault.</summary>
    private async Task AfterPasswordUnlockAsync(VaultProfile vault, VaultSession session)
    {
        try
        {
            if (!await HelloUnlock.IsAvailableAsync()) return;
            var record = HelloUnlock.Load(_settings, vault);
            if (record is not null)
            {
                if (record.SaltBytes.AsSpan().SequenceEqual(session.KeySalt)) { HelloUnlock.TouchPasswordUnlock(_settings, vault, record); return; }
                await HelloUnlock.DisableAsync(_settings, vault);   // saved for an older master password
            }
            if (!_settings.QuickUnlockOffered.Add(vault.Id)) return;
            _settings.Save();
            if (!Dialogs.Confirm(this, "Faster unlock", $"Unlock \"{vault.Name}\" with Windows Hello (face, fingerprint or PIN) next time?\n\n" +
                                                    "Your master password is still needed every 14 days.", "Turn on", "Not now")) return;
            await EnableHelloAsync(_settings, vault, session);
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    internal static async Task<bool> EnableHelloAsync(AppSettings settings, VaultProfile vault, VaultSession session)
    {
        var key = session.ExportKey();
        try { return await HelloUnlock.EnableAsync(settings, vault, key, session.KeySalt); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    private async Task GoAsync()
    {
        if (_storage is null || _vault is null) return;
        var vault = _vault;
        var pw = _pw.Text;
        if (_creating)
        {
            if (pw.Length < MinMasterLength) { _hint.Text = $"The master password must be at least {MinMasterLength} characters."; return; }
            if (pw != _confirm.Text) { _hint.Text = "The passwords do not match."; return; }
        }
        else if (pw.Length == 0) return;

        SetBusy(true, _creating ? "Creating vault…" : "Unlocking… (deriving key)");
        try
        {
            if (_creating)
            {
                if (vault.Kind == ProviderKind.LocalFile) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(vault.LocalPath))!);
                Session = await VaultSession.CreateAsync(_storage, AppSettings.CachePath(vault), pw);
                OpenResult = new SyncResult(SyncState.Synced, $"Created \"{vault.Name}\" in {_storage.DisplayName}.");
            }
            else
            {
                (Session, OpenResult) = await VaultSession.OpenAsync(_storage, AppSettings.CachePath(vault), pw);
            }
            _pw.Clear(); _confirm.Clear();
            await AfterPasswordUnlockAsync(vault, Session);
            DialogResult = DialogResult.OK;
        }
        catch (VaultAuthenticationException)
        {
            _hint.Text = "Wrong master password.";
            _pw.SelectAll(); _pw.Focus();
        }
        catch (Exception ex) { _hint.Text = Ui.Describe(ex); }
        finally { SetBusy(false, null); }
    }

    private async Task ManageAsync(bool firstRun = false)
    {
        using var f = new ManageForm(_settings);
        if (firstRun) f.Text = "Welcome – add your first vault";
        f.ShowDialog(this);
        await LoadListAsync(f.AddedVault ?? _vault);
    }

    private void SetBusy(bool busy, string? text)
    {
        UseWaitCursor = busy;
        foreach (Control c in Controls) c.Enabled = !busy;
        if (text is not null) _hint.Text = text;
    }
}
