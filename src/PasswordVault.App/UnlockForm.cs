using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.App;

/// <summary>Unlock an existing vault, or create a new one if the storage location is empty.</summary>
internal sealed class UnlockForm : Form
{
    private const int MinMasterLength = 12;

    private AppSettings _settings;
    private IVaultStorage? _storage;
    private bool _creating;

    private readonly Label _where = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(420, 0) };
    private readonly Label _mode = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly TextBox _pw = new() { UseSystemPasswordChar = true, Width = 300 };
    private readonly TextBox _confirm = new() { UseSystemPasswordChar = true };
    private readonly Label _confirmLabel = new() { Text = "Confirm:", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _hint = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(420, 0) };
    private readonly Button _go;

    public VaultSession? Session { get; private set; }
    public SyncResult? OpenResult { get; private set; }
    public AppSettings Settings => _settings;

    private readonly Button _hello;
    private QuickUnlockRecord? _record;
    private bool _autoPrompted;

    public UnlockForm(AppSettings settings)
    {
        _settings = settings;
        Text = "Password Vault";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var g = Ui.Grid();
        g.Controls.Add(_mode); g.SetColumnSpan(_mode, 2);
        g.Controls.Add(_where); g.SetColumnSpan(_where, 2);
        Ui.Row(g, "Master password:", _pw);
        g.Controls.Add(_confirmLabel);
        _confirm.Dock = DockStyle.Fill;
        g.Controls.Add(_confirm);
        g.Controls.Add(_hint); g.SetColumnSpan(_hint, 2);

        _go = Ui.Button("Unlock", async (_, _) => await GoAsync());
        var storageBtn = Ui.Button("Storage…", async (_, _) => await ChangeStorageAsync());
        _hello = Ui.Button("Windows Hello", async (_, _) => await HelloAsync());
        _hello.Visible = false;
        var quit = Ui.Button("Quit", result: DialogResult.Cancel);
        AcceptButton = _go; CancelButton = quit;

        Controls.Add(g);
        var buttons = Ui.Buttons(_go, quit);
        buttons.Controls.Add(_hello);
        buttons.Controls.Add(storageBtn);
        Controls.Add(buttons);
        Shown += async (_, _) => await DetectAsync();
    }

    private async Task DetectAsync()
    {
        SetBusy(true, "Connecting…");
        (_storage, var error) = _settings.CreateStorage();
        _where.Text = _storage?.DisplayName ?? error;
        if (_storage is null) { SetBusy(false, ""); _go.Enabled = false; return; }
        try
        {
            _creating = !await VaultSession.ExistsAsync(_storage, _settings.CachePath);
            SetMode();
        }
        catch (Exception ex)
        {
            _hint.Text = Ui.Describe(ex);
            _go.Enabled = false;
        }
        finally { SetBusy(false, null); _pw.Focus(); }
        if (_storage is not null && !_creating) await PrepareHelloAsync();
    }

    /// <summary>Shows the Windows Hello option when it is set up for this vault, and prompts automatically once.</summary>
    private async Task PrepareHelloAsync()
    {
        _record = await HelloUnlock.IsAvailableAsync() ? HelloUnlock.Load(_settings) : null;
        _hello.Visible = false;
        if (_record is null) return;
        if (_record.PasswordDue(DateTimeOffset.UtcNow))
        {
            _hint.Text = "Please enter your master password – it's required every 14 days so you don't forget it.";
            return;
        }
        _hello.Visible = true;
        if (_autoPrompted) return;
        _autoPrompted = true;
        await HelloAsync();
    }

    private async Task HelloAsync()
    {
        if (_storage is null || _record is null) return;
        SetBusy(true, "Waiting for Windows Hello…");
        byte[]? key = null;
        try
        {
            key = await HelloUnlock.UnlockAsync(_record);
            if (key is null) { SetBusy(false, ""); _pw.Focus(); return; }   // cancelled: use the password
            SetBusy(true, "Unlocking…");
            (Session, OpenResult) = await VaultSession.OpenWithKeyAsync(_storage, _settings.CachePath, key, _record.SaltBytes);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is QuickUnlockOutdatedException or QuickUnlockFailedException)
        {
            await HelloUnlock.DisableAsync(_settings);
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

    /// <summary>After a master-password unlock: refresh the 14-day reminder, or offer Windows Hello once.</summary>
    private async Task AfterPasswordUnlockAsync(VaultSession session)
    {
        try
        {
            if (!await HelloUnlock.IsAvailableAsync()) return;
            var record = HelloUnlock.Load(_settings);
            if (record is not null)
            {
                if (record.SaltBytes.AsSpan().SequenceEqual(session.KeySalt)) { HelloUnlock.TouchPasswordUnlock(_settings, record); return; }
                await HelloUnlock.DisableAsync(_settings);   // saved for an older master password
            }
            if (_settings.QuickUnlockOffered) return;
            _settings.QuickUnlockOffered = true;
            _settings.Save();
            if (MessageBox.Show(this, "Unlock with Windows Hello (face, fingerprint or PIN) next time?\n\n" +
                                      "Your master password is still needed every 14 days.",
                    "Faster unlock", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await EnableHelloAsync(_settings, session, this);
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    internal static async Task<bool> EnableHelloAsync(AppSettings settings, VaultSession session, IWin32Window owner)
    {
        var key = session.ExportKey();
        try { return await HelloUnlock.EnableAsync(settings, key, session.KeySalt); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    private void SetMode()
    {
        _mode.Text = _creating ? "Create a new vault" : "Unlock your vault";
        _go.Text = _creating ? "Create" : "Unlock";
        _confirm.Visible = _confirmLabel.Visible = _creating;
        _hint.Text = _creating
            ? $"Choose a strong master password (at least {MinMasterLength} characters; a passphrase of 4–6 random words is ideal). " +
              "It cannot be recovered — if you forget it, the vault is lost."
            : "";
        _go.Enabled = true;
    }

    private async Task GoAsync()
    {
        if (_storage is null) return;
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
                Session = await VaultSession.CreateAsync(_storage, _settings.CachePath, pw);
                OpenResult = new SyncResult(SyncState.Synced, $"Created new vault in {_storage.DisplayName}.");
            }
            else
            {
                (Session, OpenResult) = await VaultSession.OpenAsync(_storage, _settings.CachePath, pw);
            }
            _pw.Clear(); _confirm.Clear();
            await AfterPasswordUnlockAsync(Session);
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

    private async Task ChangeStorageAsync()
    {
        using var f = new StorageForm(_settings);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _settings = f.Result;
        await DetectAsync();
    }

    private void SetBusy(bool busy, string? text)
    {
        UseWaitCursor = busy;
        foreach (Control c in Controls) c.Enabled = !busy;
        if (text is not null) _hint.Text = text;
    }
}
