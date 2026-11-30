using PasswordVault.Core.Crypto;
using PasswordVault.Core.Storage;

namespace PasswordVault.Mobile;

/// <summary>Helpers for building pages in code.</summary>
internal static class Ui
{
    public static readonly Color Accent = Color.FromArgb("#3C5A99");
    public static readonly Color Muted = Color.FromArgb("#6B7280");

    public static Label Caption(string text) => new() { Text = text, FontSize = 13, TextColor = Muted, Margin = new Thickness(0, 12, 0, 2) };

    public static Label Help(string text) => new() { Text = text, FontSize = 13, TextColor = Muted, Margin = new Thickness(0, 4, 0, 0) };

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
        var b = new Button { Text = text, BackgroundColor = Colors.Transparent, TextColor = Accent, BorderColor = Accent, BorderWidth = 1, Margin = new Thickness(0, 8, 0, 0) };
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
