using PasswordVault.Core.Profiles;
using Microsoft.Win32;
using PasswordVault.Core.Model;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;

namespace PasswordVault.App;

internal sealed class MainForm : Form
{
    private readonly VaultSession _session;
    private readonly AppSettings _settings;
    private readonly VaultProfile _vault;
    private readonly ActivityFilter _activity = new();
    private readonly System.Windows.Forms.Timer _lockTimer = new() { Interval = 5000 };

    private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search (Ctrl+F)…" };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
    };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _count = new();
    private readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2) };
    private bool _busy;
    private bool _lockPending;

    /// <summary>True when the window closed because of a lock (show the unlock screen again) rather than Quit.</summary>
    public bool LockRequested { get; private set; }

    /// <summary>The app locked itself (inactivity or Windows lock), so Windows Hello may prompt straight away on return.</summary>
    public bool LockedAutomatically { get; private set; }
    private bool _pendingAutomatic;

    public MainForm(VaultSession session, SyncResult openResult, AppSettings settings, VaultProfile vault)
    {
        _session = session; _settings = settings; _vault = vault;
        Text = $"{vault.Name} – Password Vault";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        Size = new Size(940, 600);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _list.Columns.Add("Title", 220); _list.Columns.Add("Username", 200); _list.Columns.Add("URL", 240);
        _list.Columns.Add("Category", 120); _list.Columns.Add("Modified", 130);
        _list.DoubleClick += async (_, _) => await EditAsync();
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _search.TextChanged += (_, _) => Populate();

        _tools.Items.AddRange([
            Tool("➕ Add", async () => await AddAsync(), "Ctrl+N"),
            Tool("✎ Edit", async () => await EditAsync(), "Enter", needsSelection: true),
            Tool("🗑 Delete", async () => await DeleteAsync(), "Del", needsSelection: true),
            new ToolStripSeparator(),
            Tool("Copy username", () => CopyField(e => e.Username), "Ctrl+B", needsSelection: true),
            Tool("Copy password", () => CopyField(e => e.Password), "Ctrl+C", needsSelection: true),
            Tool("Open URL", OpenUrl, "", needsSelection: true),
            new ToolStripSeparator(),
            Tool("⟳ Sync", async () => await SyncAsync(), "F5"),
        ]);
        var menu = new ToolStripDropDownButton("Vault ▾") { Alignment = ToolStripItemAlignment.Right, ShowDropDownArrow = false };
        menu.DropDownItems.Add("Change master password…", null, async (_, _) => await ChangeMasterAsync());
        menu.DropDownItems.Add("Windows Hello unlock…", null, async (_, _) => await ToggleHelloAsync());
        menu.DropDownItems.Add("Copy vault to another storage…", null, async (_, _) => await CopyAsync());
        menu.DropDownItems.Add("Switch vault…", null, (_, _) => Lock());
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add("Lock  (Ctrl+L)", null, (_, _) => Lock());
        menu.DropDownItems.Add("Quit", null, (_, _) => Close());
        _tools.Items.Add(menu);
        _tools.Items.Add(new ToolStripButton("🔒 Lock", null, (_, _) => Lock()) { Alignment = ToolStripItemAlignment.Right });

        var status = new StatusStrip();
        status.Items.AddRange([_status, _count]);

        Controls.Add(_list);
        Controls.Add(_search);
        Controls.Add(_tools);
        Controls.Add(status);

        KeyDown += OnKey;
        Application.AddMessageFilter(_activity);
        _lockTimer.Tick += (_, _) =>
        {
            if (_settings.AutoLockMinutes > 0 && DateTime.UtcNow - _activity.LastActivity > TimeSpan.FromMinutes(_settings.AutoLockMinutes))
                Lock(automatic: true);
        };
        _lockTimer.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;

        ShowResult(openResult);
        Populate();
    }

    private ToolStripButton Tool(string text, Action action, string shortcut, bool needsSelection = false)
    {
        var b = new ToolStripButton(text) { ToolTipText = shortcut == "" ? text : $"{text} ({shortcut})", Tag = needsSelection };
        b.Click += (_, _) => action();
        return b;
    }

    private VaultEntry? Selected => _list.SelectedItems.Count == 1 ? (VaultEntry)_list.SelectedItems[0].Tag! : null;

    private void Populate()
    {
        var keepId = Selected?.Id;
        var q = _search.Text.Trim();
        var items = _session.Data.Live
            .Where(e => q == "" || Match(e.Title) || Match(e.Username) || Match(e.Url) || Match(e.Category) || Match(e.Notes))
            .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase);

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in items)
        {
            var item = new ListViewItem([e.Title, e.Username, e.Url, e.Category, e.ModifiedUtc.LocalDateTime.ToString("g")]) { Tag = e };
            _list.Items.Add(item);
            if (e.Id == keepId) item.Selected = true;
        }
        _list.EndUpdate();
        _count.Text = $"{_list.Items.Count} of {_session.Data.Live.Count()} entries";
        UpdateButtons();

        bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateButtons()
    {
        foreach (ToolStripItem i in _tools.Items)
            if (i.Tag is true) i.Enabled = !_busy && Selected is not null;
            else if (i is ToolStripButton) i.Enabled = !_busy || i.Text == "🔒 Lock";
    }

    private async Task AddAsync()
    {
        using var f = new EntryForm(new VaultEntry(), Categories(), isNew: true);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _session.Data.Entries.Add(f.Entry);
        await SaveAsync();
    }

    private async Task EditAsync()
    {
        if (Selected is not { } e) return;
        using var f = new EntryForm(e, Categories(), isNew: false);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        var i = _session.Data.Entries.FindIndex(x => x.Id == e.Id);
        if (i >= 0) _session.Data.Entries[i] = f.Entry;
        await SaveAsync();
    }

    private async Task DeleteAsync()
    {
        if (Selected is not { } e) return;
        if (MessageBox.Show(this, $"Delete \"{e.Title}\"? This is synced to all your devices.", "Delete entry",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        e.MarkDeleted();
        await SaveAsync();
    }

    private void CopyField(Func<VaultEntry, string> field)
    {
        if (Selected is not { } e) return;
        SecureClipboard.Copy(field(e), _settings.ClipboardClearSeconds);
        _status.Text = $"Copied – clipboard clears in {_settings.ClipboardClearSeconds}s.";
    }

    private void OpenUrl()
    {
        if (Selected is not { } e || e.Url == "") return;
        var url = e.Url.Contains("://") ? e.Url : "https://" + e.Url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Ui.OpenBrowser(u.AbsoluteUri);
        else MessageBox.Show(this, "Only http and https links are opened.");
    }

    private IEnumerable<string> Categories() => _session.Data.Live.Select(e => e.Category);

    private Task SaveAsync() => RunAsync(() => _session.SaveAsync());
    private Task SyncAsync() => RunAsync(() => _session.RefreshAsync());

    /// <summary>Runs one sync operation at a time with the UI disabled, and handles every sync outcome.</summary>
    private async Task RunAsync(Func<Task<SyncResult>> op)
    {
        if (_busy) return;
        _busy = true; _list.Enabled = false; UpdateButtons();
        _status.Text = "Syncing…";
        try
        {
            ShowResult(await op());
        }
        catch (MasterPasswordChangedException ex)
        {
            _status.Text = ex.Message;
            var pw = Ui.Prompt(this, "Master password changed", "The master password was changed on another device.\nEnter the new master password:", secret: true);
            if (pw is not null)
            {
                try { ShowResult(await _session.AdoptRemotePasswordAsync(pw)); }
                catch (Exception inner) { Ui.Error(this, inner); }
            }
        }
        catch (StorageAuthException ex)
        {
            _status.Text = "Not synced – storage needs to be reconnected (changes are saved on this computer).";
            Ui.Error(this, ex);
        }
        catch (Exception ex)
        {
            _status.Text = "Not synced – changes are saved on this computer.";
            Ui.Error(this, ex);
        }
        finally
        {
            _busy = false; _list.Enabled = true;
            if (_lockPending) Lock(_pendingAutomatic);
            else { Populate(); _list.Focus(); await DropOutdatedHelloAsync(); }
        }
    }

    private void ShowResult(SyncResult r)
    {
        _status.Text = r.Message;
        _status.ForeColor = r.State == SyncState.Synced ? Color.SeaGreen : Color.DarkGoldenrod;
    }

    private async Task ChangeMasterAsync()
    {
        var pw = Ui.Prompt(this, "Change master password", "New master password (12+ characters):", secret: true);
        if (pw is null) return;
        if (pw.Length < 12) { MessageBox.Show(this, "Use at least 12 characters."); return; }
        if (Ui.Prompt(this, "Change master password", "Type it again:", secret: true) != pw)
        {
            MessageBox.Show(this, "The passwords do not match."); return;
        }
        await RunAsync(() => _session.ChangeMasterPasswordAsync(pw));
    }

    private async Task ToggleHelloAsync()
    {
        if (!await HelloUnlock.IsAvailableAsync())
        {
            MessageBox.Show(this, "Windows Hello isn't set up on this PC. Set up a Hello PIN, face or fingerprint in Windows Settings → Accounts → Sign-in options first.",
                "Windows Hello unlock", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (HelloUnlock.Load(_settings, _vault) is not null)
        {
            if (MessageBox.Show(this, $"Windows Hello unlock is on for \"{_vault.Name}\" on this PC. Turn it off?", "Windows Hello unlock",
                    MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                await HelloUnlock.DisableAsync(_settings, _vault);
                _status.Text = "Windows Hello unlock turned off.";
            }
            return;
        }
        if (MessageBox.Show(this,
                "Unlock with Windows Hello (face, fingerprint or PIN) instead of typing the master password.\n\n" +
                "The vault key is protected by a Hello key in this PC's security chip and is only released after Hello confirms it's you. " +
                "Your master password is still needed every 14 days.\n\nTurn it on?",
                "Windows Hello unlock", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            _status.Text = await UnlockForm.EnableHelloAsync(_settings, _vault, _session)
                ? "Windows Hello unlock turned on." : "Windows Hello unlock not turned on.";
        }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    /// <summary>If the vault key changed (master password changed here or elsewhere), the saved Hello key no longer fits.</summary>
    private async Task DropOutdatedHelloAsync()
    {
        if (_session.Data is null || IsDisposed) return;
        var record = HelloUnlock.Load(_settings, _vault);
        if (record is not null && !record.SaltBytes.AsSpan().SequenceEqual(_session.KeySalt))
        {
            await HelloUnlock.DisableAsync(_settings, _vault);
            MessageBox.Show(this, "The master password changed, so Windows Hello unlock was turned off. You can turn it on again from the Vault menu.",
                "Windows Hello unlock");
        }
    }

    /// <summary>
    /// Copy the vault to another storage and verify the copy; then either use the copy from now on or keep it as a
    /// backup only. The original file is never touched.
    /// </summary>
    private async Task CopyAsync()
    {
        await Task.Yield();   // let the menu click finish before opening a modal dialog
        using var f = new VaultEditForm(_settings, VaultEditMode.Copy, _vault);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        var target = f.Result;
        var useCopy = f.UseCopy;
        var (storage, error) = await StorageFactory.CreateAsync(target, _settings.Profiles, _settings.SecretStore);
        if (storage is null) { MessageBox.Show(this, error, "Copy vault"); return; }
        if (target.Kind == ProviderKind.LocalFile) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target.LocalPath))!);
        SyncResult? copied = null;
        await RunAsync(async () =>
        {
            copied = await _session.CopyToAsync(storage, useCopy);
            if (useCopy)
            {
                _vault.SetLocationFrom(target);   // same vault id: offline copy and Hello unlock carry over
                if (_settings.Profiles.Vault(_vault.Id) is { } stored && !ReferenceEquals(stored, _vault)) stored.SetLocationFrom(target);
                _settings.Save();
            }
            return copied;
        });
        if (copied is not null)
            MessageBox.Show(this, copied.Message + (useCopy ? "" : "\n\nTo open the backup later, use Manage vaults → Add vault with the same location and master password."),
                useCopy ? "Vault copied" : "Backup saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // In the search box, leave text-editing keys alone (Ctrl+C copies the typed text, Del deletes a character).
        if (_search.Focused && (e is { Control: true, KeyCode: Keys.C or Keys.A or Keys.V or Keys.X or Keys.Z } ||
                                e is { Control: false, KeyCode: Keys.Delete }))
            return;
        var handled = true;
        switch (e)
        {
            case { KeyCode: Keys.Enter or Keys.Down } when _search.Focused:
                if (_list.Items.Count > 0) { _list.Focus(); _list.Items[0].Selected = _list.Items[0].Focused = true; }
                break;
            case { Control: true, KeyCode: Keys.F }: _search.Focus(); _search.SelectAll(); break;
            case { Control: true, KeyCode: Keys.N }: _ = AddAsync(); break;
            case { Control: true, KeyCode: Keys.C }: CopyField(x => x.Password); break;
            case { Control: true, KeyCode: Keys.B }: CopyField(x => x.Username); break;
            case { Control: true, KeyCode: Keys.L }: Lock(); break;
            case { KeyCode: Keys.Enter }: _ = EditAsync(); break;
            case { KeyCode: Keys.Delete }: _ = DeleteAsync(); break;
            case { KeyCode: Keys.F5 }: _ = SyncAsync(); break;
            case { KeyCode: Keys.Escape }: _search.Clear(); _list.Focus(); break;
            default: handled = false; break;
        }
        e.Handled = e.SuppressKeyPress = handled;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            BeginInvoke(() => Lock(automatic: true));
    }

    private void Lock() => Lock(automatic: false);

    private void Lock(bool automatic)
    {
        LockedAutomatically = automatic;
        _pendingAutomatic = automatic;
        if (IsDisposed) return;
        if (_busy) { _lockPending = true; return; }   // finish the sync first; the session key is still in use
        LockRequested = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy && e.CloseReason == CloseReason.UserClosing)
        {
            MessageBox.Show(this, "Please wait for the sync to finish.", Text);
            e.Cancel = true; return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _lockTimer.Dispose();
        Application.RemoveMessageFilter(_activity);
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SecureClipboard.ClearIfOurs();
        _list.Items.Clear();
        _session.Dispose();
        base.OnFormClosed(e);
    }
}
