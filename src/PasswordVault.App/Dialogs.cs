namespace PasswordVault.App;

internal enum DialogKind { Info, Question, Warning, Error }

/// <summary>
/// The app's own popup windows, used instead of Windows' MessageBox / TaskDialog. They are ordinary WinForms
/// windows with ordinary buttons, so they look like the rest of the app and can be driven by UI Automation in tests.
/// </summary>
internal static class Dialogs
{
    /// <summary>Shows a message with the given buttons. Returns the clicked button's text, or null if the window was closed.</summary>
    public static string? Ask(IWin32Window? owner, string title, string message, string[] buttons,
        DialogKind kind = DialogKind.Info, int defaultButton = 0)
    {
        using var f = NewWindow(title);
        var body = Body(kind, message);
        string? chosen = null;
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        // RightToLeft: add in reverse so the buttons read left-to-right in the order given.
        for (var i = buttons.Length - 1; i >= 0; i--)
        {
            var text = buttons[i];
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(90, 30), AccessibleName = text };
            b.Click += (_, _) => { chosen = text; f.DialogResult = DialogResult.OK; };
            row.Controls.Add(b);
            if (i == defaultButton) f.AcceptButton = b;
            if (text is "Cancel" or "No" or "Close" or "Not now" || (buttons.Length == 1)) f.CancelButton = b;
        }
        f.Controls.Add(body);
        f.Controls.Add(row);
        f.Shown += (_, _) => (f.AcceptButton as Control)?.Focus();
        f.ShowDialog(owner);
        return chosen;
    }

    public static void Info(IWin32Window? owner, string message, string title = "Password Vault", DialogKind kind = DialogKind.Info) =>
        Ask(owner, title, message, ["OK"], kind);

    public static bool Confirm(IWin32Window? owner, string title, string message, string yes = "OK", string no = "Cancel",
        DialogKind kind = DialogKind.Question, bool defaultToNo = false) =>
        Ask(owner, title, message, [yes, no], kind, defaultToNo ? 1 : 0) == yes;

    public static void Error(IWin32Window? owner, string message) => Info(owner, message, "Password Vault", DialogKind.Error);

    /// <summary>
    /// A choice between a few options, each a large button with a one-line explanation under it, plus Cancel.
    /// Returns the index of the chosen option, or -1 for Cancel / closed.
    /// </summary>
    public static int Choose(IWin32Window? owner, string title, string heading, string text, params (string Label, string Description)[] options)
    {
        using var f = NewWindow(title);
        var result = -1;
        var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16, 12, 16, 4) };
        stack.Controls.Add(new Label { Text = heading, AutoSize = true, MaximumSize = new Size(480, 0), Font = new Font(Ui.Base.FontFamily, 11f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 6) });
        stack.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 10) });
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var (label, description) = options[i];
            var b = new Button
            {
                Text = "→  " + label, AccessibleName = label, AutoSize = false, Size = new Size(480, 34), TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Ui.Base.FontFamily, 10.5f), Margin = new Padding(0, 4, 0, 0),
            };
            b.Click += (_, _) => { result = index; f.DialogResult = DialogResult.OK; };
            stack.Controls.Add(b);
            stack.Controls.Add(new Label { Text = description, AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Color.DimGray, Margin = new Padding(28, 2, 0, 8) });
        }
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(90, 30), DialogResult = DialogResult.Cancel, AccessibleName = "Cancel" };
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        row.Controls.Add(cancel);
        f.CancelButton = cancel;
        f.Controls.Add(stack);
        f.Controls.Add(row);
        f.ShowDialog(owner);
        return result;
    }

    private static Form NewWindow(string title) => new()
    {
        Text = title, AccessibleName = title, Font = Ui.Base, Icon = Ui.AppIcon, ShowInTaskbar = false,
        StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
        MaximizeBox = false, MinimizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(360, 0),
    };

    private static Control Body(DialogKind kind, string message)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Padding = new Padding(16, 16, 16, 8) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var icon = kind switch
        {
            DialogKind.Warning => SystemIcons.Warning, DialogKind.Error => SystemIcons.Error,
            DialogKind.Question => SystemIcons.Question, _ => SystemIcons.Information,
        };
        grid.Controls.Add(new PictureBox { Image = icon.ToBitmap(), SizeMode = PictureBoxSizeMode.AutoSize, Margin = new Padding(0, 0, 12, 0) });
        grid.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 4, 0, 4), AccessibleName = message });
        return grid;
    }
}
