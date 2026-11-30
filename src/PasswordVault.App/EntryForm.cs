using PasswordVault.Core.Crypto;
using PasswordVault.Core.Model;

namespace PasswordVault.App;

/// <summary>Add or edit one entry. Works on a copy; the caller applies it on OK.</summary>
internal sealed class EntryForm : Form
{
    private readonly TextBox _title = new() { Name = "EntryTitle" }, _user = new() { Name = "EntryUsername" }, _url = new() { Name = "EntryUrl" },
        _pw = new() { Name = "EntryPassword", UseSystemPasswordChar = true, Font = new Font("Consolas", 10.5f) },
        _notes = new() { Name = "EntryNotes", Multiline = true, Height = 110, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    private readonly ComboBox _category = new() { Name = "EntryCategory" };
    private readonly NumericUpDown _len = new() { Minimum = 8, Maximum = 128, Value = 20, Width = 60 };
    private readonly CheckBox _symbols = new() { Text = "Symbols", Checked = true, AutoSize = true };
    private readonly Label _strength = new() { AutoSize = true, ForeColor = Color.DimGray };

    public VaultEntry Entry { get; }

    public EntryForm(VaultEntry entry, IEnumerable<string> categories, bool isNew)
    {
        Entry = entry.Clone();
        Text = isNew ? "Add entry" : $"Edit – {entry.Title}";
        Font = Ui.Base;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(520, 0);

        _title.Text = Entry.Title; _user.Text = Entry.Username; _pw.Text = Entry.Password;
        _url.Text = Entry.Url; _notes.Text = Entry.Notes; _category.Text = Entry.Category;
        _category.Items.AddRange(categories.Where(c => c != "").Distinct().Order().ToArray<object>());

        var g = Ui.Grid();
        Ui.Row(g, "Title:", _title);
        Ui.Row(g, "Username:", _user);
        Ui.Row(g, "Password:", _pw);

        var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        var show = new CheckBox { Text = "Show", AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
        show.CheckedChanged += (_, _) => _pw.UseSystemPasswordChar = !show.Checked;
        tools.Controls.Add(show);
        tools.Controls.Add(Ui.Button("Generate", (_, _) => Generate()));
        tools.Controls.Add(new Label { Text = "Length", AutoSize = true, Margin = new Padding(8, 8, 3, 3) });
        tools.Controls.Add(_len);
        _symbols.Margin = new Padding(8, 6, 3, 3);
        tools.Controls.Add(_symbols);
        g.Controls.Add(new Label());
        g.Controls.Add(tools);
        g.Controls.Add(new Label());
        g.Controls.Add(_strength);

        Ui.Row(g, "URL:", _url);
        Ui.Row(g, "Category:", _category);
        Ui.Row(g, "Notes:", _notes);

        var ok = Ui.Button("Save", (_, _) => Accept());
        var cancel = Ui.Button("Cancel", result: DialogResult.Cancel);
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(g);
        Controls.Add(Ui.Buttons(cancel, ok));

        _pw.TextChanged += (_, _) => UpdateStrength();
        UpdateStrength();
        if (isNew && Entry.Password == "") Generate();
    }

    private void Generate()
    {
        var o = new GeneratorOptions((int)_len.Value, Symbols: _symbols.Checked);
        _pw.Text = PasswordGenerator.Generate(o);
        _strength.Text = $"Generated: ~{PasswordGenerator.EntropyBits(o):0} bits of entropy";
    }

    private void UpdateStrength()
    {
        // Rough estimate for typed passwords: character-pool size × length (optimistic for human-chosen passwords).
        var p = _pw.Text;
        var pool = (p.Any(char.IsLower) ? 26 : 0) + (p.Any(char.IsUpper) ? 26 : 0) + (p.Any(char.IsDigit) ? 10 : 0) +
                   (p.Any(c => !char.IsLetterOrDigit(c)) ? 32 : 0);
        var bits = pool == 0 ? 0 : p.Length * Math.Log2(pool);
        var label = bits switch { < 40 => "weak", < 64 => "fair", < 90 => "strong", _ => "very strong" };
        _strength.Text = p.Length == 0 ? "" : $"Strength: {label} (≤{bits:0} bits)";
        _strength.ForeColor = bits < 40 ? Color.Firebrick : bits < 64 ? Color.DarkGoldenrod : Color.SeaGreen;
    }

    private void Accept()
    {
        if (_title.Text.Trim() == "") { Dialogs.Info(this, "Give the entry a title."); _title.Focus(); return; }
        var changed = Entry.Title != _title.Text.Trim() || Entry.Username != _user.Text || Entry.Password != _pw.Text ||
                      Entry.Url != _url.Text.Trim() || Entry.Category != _category.Text.Trim() || Entry.Notes != _notes.Text;
        Entry.Title = _title.Text.Trim(); Entry.Username = _user.Text; Entry.Password = _pw.Text;
        Entry.Url = _url.Text.Trim(); Entry.Category = _category.Text.Trim(); Entry.Notes = _notes.Text;
        if (changed) Entry.ModifiedUtc = DateTimeOffset.UtcNow;
        DialogResult = changed ? DialogResult.OK : DialogResult.Cancel;
    }
}
