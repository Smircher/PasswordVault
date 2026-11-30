using PasswordVault.Core.Model;
using PasswordVault.Core.Storage;
using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>The unlocked vault: searchable list of entries, add/sync/lock.</summary>
public sealed class VaultPage : ContentPage
{
    private readonly VaultSession _session;
    private readonly MobileSettings _settings;
    private readonly SearchBar _search = new() { Placeholder = "Search" };
    private readonly CollectionView _list = new() { SelectionMode = SelectionMode.None };
    private readonly Label _status = new() { FontSize = 12, Padding = new Thickness(16, 6), LineBreakMode = LineBreakMode.TailTruncation };
    private readonly RefreshView _refresh = new();

    public bool Busy { get; private set; }
    public bool LockPending { get; set; }

    public VaultPage(VaultSession session, SyncResult openResult, MobileSettings settings)
    {
        _session = session; _settings = settings;
        Title = "Password Vault";

        ToolbarItems.Add(new ToolbarItem("Add", null, async () => await EditAsync(null)));
        ToolbarItems.Add(new ToolbarItem("Lock", null, App.Lock));
        ToolbarItems.Add(new ToolbarItem("Sync now", null, async () => await RunAsync(() => _session.RefreshAsync())) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Change master password", null, async () => await ChangeMasterAsync()) { Order = ToolbarItemOrder.Secondary });
        ToolbarItems.Add(new ToolbarItem("Storage settings", null, async () => await ChangeStorageAsync()) { Order = ToolbarItemOrder.Secondary });

        _list.ItemTemplate = new DataTemplate(() =>
        {
            var title = new Label { FontSize = 17 };
            title.SetBinding(Label.TextProperty, nameof(VaultEntry.Title));
            var user = new Label { FontSize = 13, TextColor = Ui.Muted };
            user.SetBinding(Label.TextProperty, nameof(VaultEntry.Username));
            var copy = new Button { Text = "Copy", FontSize = 13, BackgroundColor = Colors.Transparent, TextColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
            copy.Clicked += async (s, args) =>
            {
                if (((Button)s!).BindingContext is VaultEntry e && e.Password != "")
                {
                    _ = SecureClipboard.CopyAsync(e.Password, _settings.ClipboardClearSeconds);
                    _status.Text = $"Password copied – clears in {_settings.ClipboardClearSeconds}s.";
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
        _list.EmptyView = new Label { Text = "No entries yet. Tap Add to create one.", TextColor = Ui.Muted, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 40) };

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
        await Navigation.PushAsync(new EntryPage(existing ?? new VaultEntry(), isNew, _settings.ClipboardClearSeconds,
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
            if (LockPending) App.Lock(); else Populate();
        }
    }

    private void ShowResult(SyncResult r)
    {
        _status.Text = r.Message;
        _status.TextColor = r.State == SyncState.Synced ? Colors.SeaGreen : Colors.DarkGoldenrod;
    }

    private async Task ChangeMasterAsync()
    {
        var pw = await PasswordPromptPage.ShowAsync(Navigation, "Change master password",
            "Enter a new master password (12+ characters). Your other devices will ask for it on their next sync.", confirm: true);
        if (pw is not null) await RunAsync(() => _session.ChangeMasterPasswordAsync(pw));
    }

    private async Task ChangeStorageAsync()
    {
        if (!await DisplayAlertAsync("Storage settings", "Changing storage locks the vault. Continue?", "Continue", "Cancel")) return;
        App.Lock();
        // The unlock page offers storage settings.
    }
}
