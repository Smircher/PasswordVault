using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile.Pages;

/// <summary>View, copy from, and edit one entry. Works on a copy; the vault page applies the result.</summary>
public sealed class EntryPage : ContentPage
{
    private readonly VaultEntry _entry;
    private readonly int _clipSeconds;
    private readonly Func<VaultEntry, Task> _save;
    private readonly Func<VaultEntry, Task>? _delete;

    private readonly Entry _title = Ui.Field("Title"), _user = Ui.Field("Username or email", keyboard: Keyboard.Email),
        _pw = Ui.Field("Password", secret: true), _url = Ui.Field("https://…", keyboard: Keyboard.Url), _category = Ui.Field("Category");
    private readonly Editor _notes = new() { Placeholder = "Notes", AutoSize = EditorAutoSizeOption.TextChanges, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
    private readonly Stepper _len = new() { Minimum = 8, Maximum = 64, Increment = 1, Value = 20 };
    private readonly Label _lenLabel = new() { VerticalOptions = LayoutOptions.Center };
    private readonly CheckBox _symbols = new() { IsChecked = true };
    private readonly Label _strength = Ui.Help("");

    public EntryPage(VaultEntry entry, bool isNew, int clipSeconds, Func<VaultEntry, Task> save, Func<VaultEntry, Task>? delete)
    {
        _entry = entry.Clone(); _clipSeconds = clipSeconds; _save = save; _delete = delete;
        Title = isNew ? "New entry" : entry.Title;

        _title.Text = _entry.Title; _user.Text = _entry.Username; _pw.Text = _entry.Password;
        _url.Text = _entry.Url; _category.Text = _entry.Category; _notes.Text = _entry.Notes;
        _pw.FontFamily = "monospace";

        ToolbarItems.Add(new ToolbarItem("Save", null, async () => await SaveAsync()));
        if (_delete is not null)
            ToolbarItems.Add(new ToolbarItem("Delete", null, async () => await DeleteAsync()) { Order = ToolbarItemOrder.Secondary });

        _len.ValueChanged += (_, _) => _lenLabel.Text = $"Length {(int)_len.Value}";
        _lenLabel.Text = $"Length {(int)_len.Value}";
        _pw.TextChanged += (_, _) => UpdateStrength();

        this.Scroll(
            Ui.Caption("Title"), _title,
            Ui.Caption("Username"), WithButtons(_user, ("Copy", () => Copy(_user.Text))),
            Ui.Caption("Password"), WithButtons(_pw,
                ("Show", () => { _pw.IsPassword = !_pw.IsPassword; return Task.CompletedTask; }),
                ("Copy", () => Copy(_pw.Text))),
            _strength,
            new HorizontalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Button { Text = "Generate", Command = new Command(Generate), BackgroundColor = Ui.Accent, TextColor = Colors.White },
                    _lenLabel, _len,
                    _symbols, new Label { Text = "Symbols", VerticalOptions = LayoutOptions.Center },
                },
            },
            Ui.Caption("URL"), WithButtons(_url, ("Open", OpenUrl)),
            Ui.Caption("Category"), _category,
            Ui.Caption("Notes"), _notes);

        UpdateStrength();
        if (isNew && _entry.Password == "") Generate();
    }

    private static Grid WithButtons(View field, params (string Text, Func<Task> Click)[] buttons)
    {
        var g = new Grid { ColumnSpacing = 4 };
        g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        g.Add(field, 0, 0);
        for (var i = 0; i < buttons.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            var (text, click) = buttons[i];
            var b = new Button { Text = text, Padding = new Thickness(10, 0), FontSize = 13, BackgroundColor = Colors.Transparent, TextColor = Ui.Accent };
            b.Clicked += async (_, _) => await click();
            g.Add(b, i + 1, 0);
        }
        return g;
    }

    private async Task Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _ = SecureClipboard.CopyAsync(text, _clipSeconds);
        await DisplayAlertAsync("Copied", $"The clipboard is cleared after {_clipSeconds} seconds.", "OK");
    }

    private Task OpenUrl()
    {
        var url = _url.Text?.Trim() ?? "";
        if (url == "") return Task.CompletedTask;
        if (!url.Contains("://")) url = "https://" + url;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? Browser.Default.OpenAsync(u, BrowserLaunchMode.SystemPreferred)
            : DisplayAlertAsync("Password Vault", "Only http and https links are opened.", "OK");
    }

    private void Generate()
    {
        var o = new GeneratorOptions((int)_len.Value, Symbols: _symbols.IsChecked);
        _pw.Text = PasswordGenerator.Generate(o);
        _strength.Text = $"Generated: ~{PasswordGenerator.EntropyBits(o):0} bits of entropy";
        _strength.TextColor = Colors.SeaGreen;
    }

    private void UpdateStrength()
    {
        var p = _pw.Text ?? "";
        var pool = (p.Any(char.IsLower) ? 26 : 0) + (p.Any(char.IsUpper) ? 26 : 0) + (p.Any(char.IsDigit) ? 10 : 0) +
                   (p.Any(c => !char.IsLetterOrDigit(c)) ? 32 : 0);
        var bits = pool == 0 ? 0 : p.Length * Math.Log2(pool);
        _strength.Text = p.Length == 0 ? "" : $"Strength: {bits switch { < 40 => "weak", < 64 => "fair", < 90 => "strong", _ => "very strong" }} (≤{bits:0} bits)";
        _strength.TextColor = bits < 40 ? Colors.Firebrick : bits < 64 ? Colors.DarkGoldenrod : Colors.SeaGreen;
    }

    private async Task SaveAsync()
    {
        var title = _title.Text?.Trim() ?? "";
        if (title == "") { await DisplayAlertAsync("Password Vault", "Give the entry a title.", "OK"); return; }
        var changed = _entry.Title != title || _entry.Username != (_user.Text ?? "") || _entry.Password != (_pw.Text ?? "") ||
                      _entry.Url != (_url.Text?.Trim() ?? "") || _entry.Category != (_category.Text?.Trim() ?? "") ||
                      _entry.Notes != (_notes.Text ?? "");
        _entry.Title = title; _entry.Username = _user.Text ?? ""; _entry.Password = _pw.Text ?? "";
        _entry.Url = _url.Text?.Trim() ?? ""; _entry.Category = _category.Text?.Trim() ?? ""; _entry.Notes = _notes.Text ?? "";
        await Navigation.PopAsync();
        if (changed)
        {
            _entry.ModifiedUtc = DateTimeOffset.UtcNow;
            await _save(_entry);
        }
    }

    private async Task DeleteAsync()
    {
        if (!await DisplayAlertAsync("Delete entry", $"Delete \"{_entry.Title}\" on all your devices?", "Delete", "Cancel")) return;
        await Navigation.PopAsync();
        await _delete!(_entry);
    }
}
