using PasswordVault.Core.Model;
using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>The unlocked vault: searchable list of entries, add/sync/lock.</summary>
public sealed class VaultPage : ContentPage
{
    private readonly VaultSession _session;
    private readonly VaultProfile _vault;
    private readonly SearchBar _search = new() { Placeholder = "Search" };
    private readonly CollectionView _list = new() { SelectionMode = SelectionMode.None };
    private readonly Label _status = new() { FontSize = 12, Padding = new Thickness(16, 6), LineBreakMode = LineBreakMode.TailTruncation };
    private readonly RefreshView _refresh = new();

    public bool Busy { get; private set; }
    public bool LockPending { get; set; }

    public VaultPage(VaultSession session, SyncResult openResult, VaultProfile vault)
    {
        _session = session; _vault = vault;
        Title = vault.Name;

        ToolbarItems.Add(new ToolbarItem("Add", null, async () => await EditAsync(null)));
        ToolbarItems.Add(new ToolbarItem("Lock", null, App.Lock));
        ToolbarItems.Add(new ToolbarItem("Sync now", null, async () => await RunAsync(() => _session.RefreshAsync())) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Change master password", null, async () => await ChangeMasterAsync()) { Order = ToolbarItemOrder.Secondary });
        if (BiometricUnlock.IsAvailable)
            ToolbarItems.Add(new ToolbarItem("Fingerprint unlock…", null, async () => await ToggleBiometricAsync()) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Copy vault to another storage…", null, async () => await CopyAsync()) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Switch vault", null, App.Lock) { Order = ToolbarItemOrder.Secondary });

        _list.ItemTemplate = new DataTemplate(() =>
        {
            var title = new Label { FontSize = 17 };
            title.SetBinding(Label.TextProperty, nameof(VaultEntry.Title));
            var user = new Label { FontSize = 13 }.Fg(Ui.Muted);
            user.SetBinding(Label.TextProperty, nameof(VaultEntry.Username));
            var copy = Ui.TextButton("Copy", 13); copy.VerticalOptions = LayoutOptions.Center;
            copy.Clicked += async (s, args) =>
            {
                if (((Button)s!).BindingContext is VaultEntry e && e.Password != "")
                {
                    _ = SecureClipboard.CopyAsync(e.Password, Profiles.ClipboardClearSeconds);
                    _status.Text = $"Password copied – clears in {Profiles.ClipboardClearSeconds}s.";
                }
            };
            var row = new Grid { Padding = new Thickness(16, 10, 8, 10), ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
            row.Add(new VerticalStackLayout { Children = { title, user } }, 0, 0);
            row.Add(copy, 1, 0);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (s, _) => { if (((View)s!).BindingContext is VaultEntry e) await EditAsync(e); };
            row.GestureRecognizers.Add(tap);
            return row;
        });
        _list.EmptyView = new Label { Text = "No entries yet. Tap Add to create one.", HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 40) }.Fg(Ui.Muted);

        _search.TextChanged += (_, _) => Populate();
        _refresh.Content = _list;
        _refresh.Command = new Command(async () => { await RunAsync(() => _session.RefreshAsync()); _refresh.IsRefreshing = false; });

        var layout = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        layout.Add(_search, 0, 0);
        layout.Add(_refresh, 0, 1);
        layout.Add(_status, 0, 2);
        Content = layout;

        ShowResult(openResult);
        Populate();
    }

    private void Populate()
    {
        var q = _search.Text?.Trim() ?? "";
        _list.ItemsSource = _session.Data.Live
            .Where(e => q == "" || Match(e.Title) || Match(e.Username) || Match(e.Url) || Match(e.Category) || Match(e.Notes))
            .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private async Task EditAsync(VaultEntry? existing)
    {
        if (Busy) return;
        var isNew = existing is null;
        await Navigation.PushAsync(new EntryPage(existing ?? new VaultEntry(), isNew, Profiles.ClipboardClearSeconds,
            save: async e =>
            {
                var i = _session.Data.Entries.FindIndex(x => x.Id == e.Id);
                if (i >= 0) _session.Data.Entries[i] = e; else _session.Data.Entries.Add(e);
                await RunAsync(() => _session.SaveAsync());
            },
            delete: isNew ? null : async e =>
            {
                _session.Data.Entries.Find(x => x.Id == e.Id)?.MarkDeleted();
                await RunAsync(() => _session.SaveAsync());
            }));
    }

    /// <summary>One sync at a time; handles every outcome. A lock requested meanwhile waits until it finishes.</summary>
    private async Task RunAsync(Func<Task<SyncResult>> op)
    {
        if (Busy) return;
        Busy = true;
        _status.Text = "Syncing…";
        try { ShowResult(await op()); }
        catch (MasterPasswordChangedException ex)
        {
            var pw = await PasswordPromptPage.ShowAsync(Navigation, "Master password changed", ex.Message);
            if (pw is not null)
            {
                try { ShowResult(await _session.AdoptRemotePasswordAsync(pw)); }
                catch (Exception inner) { _status.Text = "Not synced."; await Ui.Error(this, inner); }
            }
        }
        catch (StorageAuthException ex)
        {
            _status.Text = "Not synced – reconnect storage. Changes are saved on this phone.";
            await Ui.Error(this, ex);
        }
        catch (Exception ex)
        {
            _status.Text = "Not synced – changes are saved on this phone.";
            await Ui.Error(this, ex);
        }
        finally
        {
            Busy = false;
            if (LockPending) App.Lock();
            else { Populate(); await DropOutdatedBiometricAsync(); }
        }
    }

    private void ShowResult(SyncResult r)
    {
        _status.Text = r.Message;
        _status.Fg(r.State == SyncState.Synced ? Ui.Good : Ui.Warn);
    }

    private async Task ChangeMasterAsync()
    {
        var pw = await PasswordPromptPage.ShowAsync(Navigation, "Change master password",
            "Enter a new master password (12+ characters). Your other devices will ask for it on their next sync.", confirm: true);
        if (pw is not null) await RunAsync(() => _session.ChangeMasterPasswordAsync(pw));
    }

    private async Task ToggleBiometricAsync()
    {
        var record = await BiometricUnlock.LoadAsync(_vault);
        if (record is not null)
        {
            if (await DisplayAlertAsync("Fingerprint unlock", $"Fingerprint unlock is on for \"{_vault.Name}\" on this phone.", "Turn off", "Keep on"))
            {
                await BiometricUnlock.DisableAsync(_vault);
                _status.Text = "Fingerprint unlock turned off.";
            }
            return;
        }
        if (!await DisplayAlertAsync("Fingerprint unlock",
                "Unlock this vault with your fingerprint instead of typing the master password. The vault key is kept in this phone's " +
                "secure hardware and only released after a fingerprint check. Adding a new fingerprint turns this off automatically. " +
                "Your master password is still needed every 14 days.", "Turn on", "Cancel")) return;
        try
        {
            _status.Text = await UnlockPage.EnableBiometricAsync(_vault, _session) ? "Fingerprint unlock turned on." : "Fingerprint unlock not turned on.";
        }
        catch (Exception ex) { await Ui.Error(this, ex); }
    }

    /// <summary>If the vault key changed (master password changed here or on another device), a saved fingerprint key no longer fits.</summary>
    private async Task DropOutdatedBiometricAsync()
    {
        var record = await BiometricUnlock.LoadAsync(_vault);
        if (record is not null && !record.SaltBytes.AsSpan().SequenceEqual(_session.KeySalt))
        {
            await BiometricUnlock.DisableAsync(_vault);
            await DisplayAlertAsync("Fingerprint unlock",
                "The master password changed, so fingerprint unlock was turned off. You can turn it on again from the menu.", "OK");
        }
    }

    /// <summary>
    /// Copy the vault to another storage and verify the copy; then either use the copy from now on, or keep it as a
    /// backup only. The original file is never touched.
    /// </summary>
    private Task CopyAsync() =>
        Navigation.PushAsync(new VaultEditPage(VaultEditMode.Copy, _vault, async (target, useCopy) =>
        {
            var (storage, error) = await StorageFactory.CreateAsync(target, Profiles.Store, Profiles.Secrets);
            if (storage is null) { await DisplayAlertAsync("Copy vault", error ?? "Storage unavailable.", "OK"); return; }
            if (Busy) return;
            Busy = true;
            _status.Text = "Copying vault…";
            try
            {
                if (target.Kind == ProviderKind.LocalFile) Directory.CreateDirectory(Path.GetDirectoryName(target.LocalPath)!);
                var result = await _session.CopyToAsync(storage, useCopy);
                if (useCopy)
                {
                    _vault.SetLocationFrom(target);       // same vault id: offline copy and fingerprint unlock carry over
                    if (Profiles.Store.Vault(_vault.Id) is { } stored && !ReferenceEquals(stored, _vault)) stored.SetLocationFrom(target);
                    Profiles.Save();
                }
                await Navigation.PopAsync();
                ShowResult(result);
                await DisplayAlertAsync(useCopy ? "Vault copied" : "Backup saved", result.Message +
                    (useCopy ? "" : "\n\nTo open the backup later, use Manage vaults → Add vault with the same location and master password."), "OK");
            }
            catch (Exception ex)
            {
                _status.Text = "Not copied – nothing was changed.";
                await Ui.Error(this, ex);
            }
            finally
            {
                Busy = false;
                if (LockPending) App.Lock();
            }
        }));
}