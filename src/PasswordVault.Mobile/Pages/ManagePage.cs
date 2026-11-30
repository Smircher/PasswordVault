using PasswordVault.Core.Profiles;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>Lists this phone's vaults and connected accounts.</summary>
public sealed class ManagePage : ContentPage
{
    private readonly Func<VaultProfile?, Task> _onVaultChosen;
    private readonly VerticalStackLayout _vaults = new() { Spacing = 0 };
    private readonly VerticalStackLayout _accounts = new() { Spacing = 0 };

    public ManagePage(Func<VaultProfile?, Task> onVaultChosen)
    {
        _onVaultChosen = onVaultChosen;
        Title = "Manage vaults";
        this.Scroll(
            Section("Vaults"), _vaults,
            Ui.Primary("Add vault", AddVaultAsync),
            Section("Accounts"),
            Ui.Help("Connect GitHub or Dropbox once, then keep any number of vaults on it."),
            _accounts,
            Ui.Secondary("Connect an account", ConnectAccountAsync));
        Appearing += (_, _) => Refresh();
    }

    private static Label Section(string text) =>
        new() { Text = text, FontSize = 18, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 20, 0, 6) };

    private void Refresh()
    {
        _vaults.Clear();
        foreach (var v in Profiles.Store.Vaults)
            _vaults.Add(Row(v.Name, v.Location, () => Navigation.PushAsync(new VaultEditPage(VaultEditMode.Edit, v, async (_, _) =>
            {
                await Navigation.PopAsync();
                Refresh();
            }))));
        if (Profiles.Store.Vaults.Count == 0) _vaults.Add(Ui.Help("No vaults yet."));

        _accounts.Clear();
        foreach (var a in Profiles.Store.Accounts)
        {
            var count = Profiles.Store.VaultsUsing(a).Count();
            _accounts.Add(Row(a.Name, $"{StorageAccount.KindName(a.Kind)} · {count} vault{(count == 1 ? "" : "s")}",
                () => Navigation.PushAsync(new AccountPage(a, a.Kind, async _ => { await Navigation.PopAsync(); Refresh(); }))));
        }
        if (Profiles.Store.Accounts.Count == 0) _accounts.Add(Ui.Help("No accounts connected."));
    }

    private static View Row(string title, string subtitle, Func<Task> open)
    {
        var grid = new Grid { Padding = new Thickness(0, 10), ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        grid.Add(new VerticalStackLayout
        {
            Children = { new Label { Text = title, FontSize = 16 }, new Label { Text = subtitle, FontSize = 12, LineBreakMode = LineBreakMode.MiddleTruncation }.Fg(Ui.Muted) },
        }, 0, 0);
        grid.Add(new Label { Text = "›", FontSize = 22, VerticalOptions = LayoutOptions.Center }.Fg(Ui.Muted), 1, 0);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await open();
        grid.GestureRecognizers.Add(tap);
        return grid;
    }

    private Task AddVaultAsync() =>
        Navigation.PushAsync(new VaultEditPage(VaultEditMode.Add, null, async (v, _) =>
        {
            await Navigation.PopAsync();
            await _onVaultChosen(v);   // go straight to unlocking / creating it
        }));

    private async Task ConnectAccountAsync()
    {
        var names = StorageAccount.Connectable.Select(StorageAccount.KindName).ToArray();
        var choice = await DisplayActionSheetAsync("Connect an account", "Cancel", null, names);
        var kind = StorageAccount.Connectable.Cast<ProviderKind?>().FirstOrDefault(k => StorageAccount.KindName(k!.Value) == choice);
        if (kind is null) return;
        await Navigation.PushAsync(new AccountPage(null, kind.Value, async _ => { await Navigation.PopAsync(); Refresh(); }));
    }
}
