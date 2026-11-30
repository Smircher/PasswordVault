using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;

namespace PasswordVault.Mobile;

/// <summary>Helpers for building pages in code.</summary>
internal static class Ui
{
    /// <summary>Filled buttons and the title bar; white text on it reads well in both themes.</summary>
    public static readonly Color Accent = Color.FromArgb("#3C5A99");

    /// <summary>A colour for light theme and one for dark theme; applied with <see cref="Themed"/> so it follows theme changes live.</summary>
    public readonly record struct Pair(Color Light, Color Dark)
    {
        public Pair(string light, string dark) : this(Color.FromArgb(light), Color.FromArgb(dark)) { }
    }

    // Each pair keeps at least 4.5:1 contrast on its theme's background (white / #1F1F1F).
    public static readonly Pair Link = new("#3C5A99", "#9DB8F2");        // links, outline buttons, text buttons
    public static readonly Pair Muted = new("#5F6672", "#A9B0BC");       // captions, help text
    public static readonly Pair Panel = new("#F5F7FB", "#232A36");       // guide box background
    public static readonly Pair PanelEdge = new("#D6DCE8", "#3D4759");
    public static readonly Pair Good = new("#1F7A47", "#6FD19A");
    public static readonly Pair Warn = new("#8A5A00", "#E8C15A");
    public static readonly Pair Bad = new("#B3261E", "#F28B82");

    public static void Themed(this BindableObject o, BindableProperty p, Pair c) => o.SetAppThemeColor(p, c.Light, c.Dark);

    public static T Fg<T>(this T label, Pair c) where T : Label { label.Themed(Label.TextColorProperty, c); return label; }

    /// <summary>Transparent button whose text (and optional border) uses the link colour.</summary>
    public static Button TextButton(string text, double fontSize = 14, bool border = false)
    {
        var b = new Button { Text = text, FontSize = fontSize, BackgroundColor = Colors.Transparent, Padding = new Thickness(10, 0) };
        b.Themed(Button.TextColorProperty, Link);
        if (border) { b.Themed(Button.BorderColorProperty, Link); b.BorderWidth = 1; }
        return b;
    }

    public static Label Caption(string text) => new Label { Text = text, FontSize = 13, Margin = new Thickness(0, 12, 0, 2) }.Fg(Muted);

    public static Label Help(string text) => new Label { Text = text, FontSize = 13, Margin = new Thickness(0, 4, 0, 0) }.Fg(Muted);

    public static Entry Field(string placeholder = "", bool secret = false, Keyboard? keyboard = null) => new()
    {
        Placeholder = placeholder, IsPassword = secret, Keyboard = keyboard ?? Keyboard.Plain,
        IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,   // keep secrets out of keyboard learning
    };

    public static Button Primary(string text, Func<Task> click)
    {
        var b = new Button { Text = text, BackgroundColor = Accent, TextColor = Colors.White, Margin = new Thickness(0, 16, 0, 0) };
        b.Clicked += async (_, _) => await click();
        return b;
    }

    public static Button Secondary(string text, Func<Task> click)
    {
        var b = TextButton(text, border: true);
        b.Margin = new Thickness(0, 8, 0, 0);
        b.Clicked += async (_, _) => await click();
        return b;
    }

    public static ContentPage Scroll(this ContentPage page, params View[] children)
    {
        var stack = new VerticalStackLayout { Padding = new Thickness(20, 12, 20, 32), Spacing = 2 };
        foreach (var c in children) stack.Add(c);
        page.Content = new ScrollView { Content = stack };
        return page;
    }

    public static string Describe(Exception ex) => ex switch
    {
        VaultAuthenticationException => "Wrong master password.",
        HttpRequestException => "Could not reach the storage service. Check your internet connection.",
        StorageAuthException or StorageException or VaultFormatException => ex.Message,
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };

    public static Task Error(Page page, Exception ex) => page.DisplayAlertAsync("Password Vault", Describe(ex), "OK");
}
