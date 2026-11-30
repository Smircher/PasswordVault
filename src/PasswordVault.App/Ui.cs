using System.Diagnostics;
using System.Runtime.InteropServices;
using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;

namespace PasswordVault.App;

/// <summary>Small helpers for building forms in code.</summary>
internal static class Ui
{
    public static readonly Font Base = new("Segoe UI", 9.75f);

    /// <summary>Sets the control's Name, which UI Automation exposes as its AutomationId (used by the UI test script).</summary>
    public static T Named<T>(this T control, string name) where T : Control { control.Name = name; return control; }

    /// <summary>The exe's own icon (app.ico, set as ApplicationIcon), for window title bars.</summary>
    public static readonly Icon? AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

    public static TableLayoutPanel Grid(int columns = 2)
    {
        var g = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = columns, AutoSize = true, Padding = new Padding(12),
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 1; i < columns; i++) g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / (columns - 1)));
        return g;
    }

    public static T Row<T>(TableLayoutPanel g, string label, T control, int span = 1) where T : Control
    {
        g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) });
        control.Dock = DockStyle.Fill;
        g.Controls.Add(control);
        if (span > 1) g.SetColumnSpan(control, span);
        return control;
    }

    public static FlowLayoutPanel Buttons(params Button[] buttons)
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8),
        };
        p.Controls.AddRange(buttons);
        return p;
    }

    public static Button Button(string text, EventHandler? click = null, DialogResult result = DialogResult.None)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(90, 30), DialogResult = result };   // accessible name follows Text
        if (click is not null) b.Click += Deferred(click);
        return b;
    }

    /// <summary>
    /// Runs a click handler just after the click itself has finished. A handler that opens a popup then never blocks
    /// the click (keeps the UI responsive to accessibility tools and UI Automation tests).
    /// </summary>
    public static EventHandler Deferred(EventHandler handler) => async (s, e) =>
    {
        await Task.Yield();
        handler(s, e);
    };

    public static void Error(IWin32Window? owner, Exception ex) =>
        Dialogs.Error(owner, Describe(ex));

    public static string Describe(Exception ex) => ex switch
    {
        VaultAuthenticationException => "Wrong master password.",
        HttpRequestException => "Could not reach the storage service. Check your internet connection.",
        StorageAuthException or StorageException or VaultFormatException => ex.Message,
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };

    public static void OpenBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Single-field input dialog. Returns null when cancelled.</summary>
    public static string? Prompt(IWin32Window? owner, string title, string label, bool secret = false, string initial = "")
    {
        using var f = new Form
        {
            Text = title, Font = Base, Icon = AppIcon, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        var g = Grid();
        var box = Row(g, label, new TextBox { UseSystemPasswordChar = secret, Text = initial, Width = 320 });
        var ok = Button("OK", result: DialogResult.OK);
        var cancel = Button("Cancel", result: DialogResult.Cancel);
        f.Controls.Add(g);
        f.Controls.Add(Buttons(cancel, ok));
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}

/// <summary>
/// Copies a secret, keeps it out of Windows clipboard history / cloud clipboard,
/// and wipes it after a delay if it is still on the clipboard.
/// </summary>
internal static class SecureClipboard
{
    private static System.Windows.Forms.Timer? _timer;
    private static string? _lastCopied;

    public static void Copy(string text, int clearAfterSeconds)
    {
        if (string.IsNullOrEmpty(text)) return;
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));   // DWORD 0
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));      // DWORD 0
        Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 100);
        _lastCopied = text;

        _timer?.Dispose();
        _timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, clearAfterSeconds) * 1000 };
        _timer.Tick += (_, _) => ClearIfOurs();
        _timer.Start();
    }

    public static void ClearIfOurs()
    {
        _timer?.Dispose(); _timer = null;
        try
        {
            if (_lastCopied is not null && Clipboard.ContainsText() && Clipboard.GetText() == _lastCopied)
                Clipboard.Clear();
        }
        catch (ExternalException) { }   // clipboard busy; nothing more we can do
        _lastCopied = null;
    }
}

/// <summary>Tracks keyboard/mouse activity in the app for auto-lock.</summary>
internal sealed class ActivityFilter : IMessageFilter
{
    public DateTime LastActivity { get; private set; } = DateTime.UtcNow;

    public bool PreFilterMessage(ref Message m)
    {
        // WM_KEYDOWN, WM_SYSKEYDOWN, WM_MOUSEMOVE, WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MOUSEWHEEL
        if (m.Msg is 0x100 or 0x104 or 0x200 or 0x201 or 0x204 or 0x20A) LastActivity = DateTime.UtcNow;
        return false;
    }
}
