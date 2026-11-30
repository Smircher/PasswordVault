using PasswordVault.Core.Profiles;
using PasswordVault.Core.Storage;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

public enum VaultEditMode { Add, Edit, Copy }

/// <summary>
/// Add a vault (new, or one that already exists in the cloud), rename/remove one, or pick where to copy one.
/// A vault's location never changes in place: use Copy (copies, verifies, optionally switches) or remove and add it again.
/// </summary>
public sealed class VaultEditPage : ContentPage
{
    private readonly VaultEditMode _mode;
    private readonly VaultProfile _vault;
    private readonly Func<VaultProfile, bool, Task> _onDone;   // (vault, useCopy) – useCopy only matters for Copy

    private readonly Entry _name = Ui.Field("Vault name");
    private readonly Picker _storage = new() { Title = "Storage" };
    private readonly VerticalStackLayout _locationFields = new() { Spacing = 2 };
    private readonly Entry _ghOwner = Ui.Field("user or organisation"), _ghRepo = Ui.Field("private repository"),
        _ghPath = Ui.Field("vault.pwv"), _ghBranch = Ui.Field("main"), _dbxPath = Ui.Field("/vault.pwv"), _gFile = Ui.Field("vault.pwv");
    private readonly Label _status = Ui.Help("");
    private readonly ActivityIndicator _busy = new() { Color = Ui.Accent };
    private List<(string Label, StorageAccount? Account)> _options = new();

    public VaultEditPage(VaultEditMode mode, VaultProfile? existing, Func<VaultProfile, bool, Task> onDone)
    {
        _mode = mode; _onDone = onDone;
        _vault = existing?.Clone() ?? new VaultProfile { Name = Profiles.Store.SuggestVaultName() };
        Title = mode switch { VaultEditMode.Add => "Add vault", VaultEditMode.Copy => $"Copy \"{_vault.Name}\"", _ => _vault.Name };
        _name.Text = _vault.Name;
        _storage.SelectedIndexChanged += (_, _) => ShowLocationFields();

        var views = new List<View>();
        switch (mode)
        {
            case VaultEditMode.Add:
                views.Add(Ui.Help("Create a new vault, or open one you already made on another device by entering the same storage and location."));
                views.Add(Ui.Caption("Name")); views.Add(_name);
                views.Add(Ui.Caption("Stored in")); views.Add(_storage);
                views.Add(Ui.Secondary("Connect another account", ConnectAccountAsync));
                views.Add(_locationFields);
                views.Add(_busy); views.Add(_status);
                views.Add(Ui.Primary("Add vault", AddAsync));
                break;

            case VaultEditMode.Copy:
                views.Add(Ui.Help($"Currently in: {_vault.Location}\n\nThe vault is copied to the new place and checked. You then choose whether " +
                                  "to use the copy from now on, or keep it only as a backup. Either way the original file stays where it is."));
                views.Add(Ui.Caption("Copy to")); views.Add(_storage);
                views.Add(Ui.Secondary("Connect another account", ConnectAccountAsync));
                views.Add(_locationFields);
                views.Add(_busy); views.Add(_status);
                views.Add(Ui.Primary("Copy vault here", CopyAsync));
                break;

            case VaultEditMode.Edit:
                views.Add(Ui.Caption("Name")); views.Add(_name);
                views.Add(Ui.Caption("Stored in"));
                views.Add(new Label { Text = _vault.Location, FontSize = 14 });
                views.Add(Ui.Help("To store it somewhere else, unlock it and use \"Copy vault to another storage\" in its menu."));
                views.Add(_status);
                views.Add(Ui.Primary("Save name", RenameAsync));
                views.Add(Ui.Secondary("Remove from this phone", RemoveAsync));
                break;
        }
        views.Add(new Label { Text = SetupGuides.Disclaimer, FontSize = 12, Margin = new Thickness(0, 16, 0, 0) }.Fg(Ui.Muted));
        this.Scroll(views.ToArray());
        if (mode != VaultEditMode.Edit) RefreshStorageOptions(null);
    }

    private void RefreshStorageOptions(string? selectAccountId)
    {
        _options = Profiles.Store.Accounts
            .Select(a => ($"{a.Name}", (StorageAccount?)a))
            .Append(("This phone only (no sync)", null))
            .ToList();
        _storage.ItemsSource = _options.Select(o => o.Label).ToList();
        var index = selectAccountId is null ? 0 : _options.FindIndex(o => o.Account?.Id == selectAccountId);
        _storage.SelectedIndex = Math.Max(0, index);
        ShowLocationFields();
    }

    private StorageAccount? SelectedAccount => _storage.SelectedIndex >= 0 && _storage.SelectedIndex < _options.Count ? _options[_storage.SelectedIndex].Account : null;

    private void ShowLocationFields()
    {
        _locationFields.Clear();
        _status.Text = "";
        var a = SelectedAccount;
        switch (a?.Kind)
        {
            case ProviderKind.GitHub:
                Add("Repository owner", _ghOwner); Add("Repository", _ghRepo); Add("File path in repository", _ghPath); Add("Branch", _ghBranch);
                _locationFields.Add(Ui.Help(SetupGuides.GitHubLocationHint));
                if (_ghOwner.Text is null or "" && a.Name.StartsWith("GitHub (") && a.Name.EndsWith(')'))
                    _ghOwner.Text = a.Name["GitHub (".Length..^1];   // default to the account's own username
                break;
            case ProviderKind.Dropbox:
                Add("File path", _dbxPath); _locationFields.Add(Ui.Help(SetupGuides.DropboxLocationHint));
                break;
            case ProviderKind.GoogleDrive:
                Add("File name in Drive", _gFile); _locationFields.Add(Ui.Help(SetupGuides.GoogleDriveLocationHint));
                break;
            default:
                _locationFields.Add(Ui.Help("The vault is kept in this app's private storage and is not synced. Uninstalling the app deletes it."));
                break;
        }
        void Add(string caption, View v) { _locationFields.Add(Ui.Caption(caption)); _locationFields.Add(v); }
    }

    /// <summary>A profile carrying the location chosen on screen (same id/name as the vault being edited).</summary>
    private VaultProfile Candidate()
    {
        var a = SelectedAccount;
        var v = _vault.Clone();
        v.Name = _name.Text?.Trim() ?? "";
        v.Kind = a?.Kind ?? ProviderKind.LocalFile;
        v.AccountId = a?.Id;
        v.GitHubOwner = T(_ghOwner); v.GitHubRepo = T(_ghRepo);
        v.GitHubPath = T(_ghPath) is { Length: > 0 } p ? p : "vault.pwv";
        v.GitHubBranch = T(_ghBranch) is { Length: > 0 } b ? b : "main";
        v.DropboxPath = T(_dbxPath) is { Length: > 0 } d ? d : "/vault.pwv";
        v.GoogleFileName = T(_gFile) is { Length: > 0 } g ? g : "vault.pwv";
        v.LocalPath = v.Kind != ProviderKind.LocalFile ? ""
            : _mode == VaultEditMode.Copy ? Profiles.NewLocalPath($"{v.Id}-copy-{DateTime.Now:yyyyMMdd-HHmmss}")
            : Profiles.NewLocalPath(v.Id);
        return v;
    }

    /// <summary>Checks the location, warns about public repos, and confirms it can be reached. Null if the user should fix something.</summary>
    private async Task<(VaultProfile Profile, IVaultStorage Storage, bool Exists)?> CheckLocationAsync(VaultProfile v)
    {
        if (v.Validate(Profiles.Store) is { } error) { _status.Text = error; return null; }
        if (Profiles.Store.FindSameLocation(v, v.Id) is { } other) { _status.Text = $"\"{other.Name}\" already uses that file."; return null; }
        var (storage, problem) = await StorageFactory.CreateAsync(v, Profiles.Store, Profiles.Secrets);
        if (storage is null) { _status.Text = problem; return null; }
        _status.Text = "Checking the location…";
        if (storage is GitHubStorage gh && await gh.VerifyAsync() is { } warning &&
            !await DisplayAlertAsync("Public repository", warning, "Use anyway", "Cancel"))
        {
            _status.Text = ""; return null;
        }
        var exists = await storage.DownloadAsync() is not null;
        return (v, storage, exists);
    }

    private async Task AddAsync() => await Busy(async () =>
    {
        if (await CheckLocationAsync(Candidate()) is not { } ok) return;
        if (ok.Profile.Kind == ProviderKind.LocalFile) Directory.CreateDirectory(Path.GetDirectoryName(ok.Profile.LocalPath)!);
        Profiles.Store.Vaults.Add(ok.Profile);
        Profiles.Store.LastVaultId = ok.Profile.Id;
        Profiles.Save();
        await _onDone(ok.Profile, false);
    });

    private async Task CopyAsync() => await Busy(async () =>
    {
        var target = Candidate();
        target.Name = _vault.Name;
        if (target.LocationKey(Profiles.Store) == _vault.LocationKey(Profiles.Store)) { _status.Text = "That's where the vault already is."; return; }
        if (await CheckLocationAsync(target) is not { } ok) return;
        if (ok.Exists) { _status.Text = "There is already a vault file there. Choose another file name or path."; return; }
        const string useIt = "Copy and use the copy from now on", backupOnly = "Copy as a backup only";
        var choice = await DisplayActionSheetAsync($"Copy \"{_vault.Name}\" to {target.Location}. The original stays where it is.",
            "Cancel", null, useIt, backupOnly);
        if (choice != useIt && choice != backupOnly) { _status.Text = ""; return; }
        await _onDone(target, choice == useIt);
    });

    private async Task RenameAsync()
    {
        var name = _name.Text?.Trim() ?? "";
        if (name == "") { _status.Text = "Give the vault a name."; return; }
        if (Profiles.Store.Vault(_vault.Id) is { } stored) { stored.Name = name; Profiles.Save(); }
        await _onDone(_vault, false);
    }

    private async Task RemoveAsync()
    {
        if (!await DisplayAlertAsync("Remove vault", $"Remove \"{_vault.Name}\" from this phone?\n\nThe vault file itself is NOT deleted from {_vault.Location}; you can add it again later.",
                "Remove", "Cancel")) return;
        if (Profiles.Store.Vault(_vault.Id) is { } stored) await Profiles.RemoveVaultAsync(stored);
        await _onDone(_vault, false);
    }

    private async Task ConnectAccountAsync()
    {
        var names = StorageAccount.Connectable.Select(StorageAccount.KindName).ToArray();
        var choice = await DisplayActionSheetAsync("Connect an account", "Cancel", null, names);
        var kind = StorageAccount.Connectable.Cast<ProviderKind?>().FirstOrDefault(k => StorageAccount.KindName(k!.Value) == choice);
        if (kind is null) return;
        await Navigation.PushAsync(new AccountPage(null, kind.Value, async a =>
        {
            await Navigation.PopAsync();
            RefreshStorageOptions(a.Id);
        }));
    }

    private async Task Busy(Func<Task> work)
    {
        _busy.IsRunning = true; IsEnabled = false;
        try { await work(); }
        catch (Exception ex) { _status.Text = Ui.Describe(ex); }
        finally { _busy.IsRunning = false; IsEnabled = true; }
    }

    private static string T(Entry e) => e.Text?.Trim() ?? "";
}
