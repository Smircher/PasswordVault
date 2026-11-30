namespace PasswordVault.Mobile.Pages;

/// <summary>Modal masked-password prompt (MAUI's built-in prompt cannot hide input).</summary>
public sealed class PasswordPromptPage : ContentPage
{
    private readonly TaskCompletionSource<string?> _result = new();

    private PasswordPromptPage(string title, string message, bool confirm)
    {
        Title = title;
        var pw = Ui.Field("Password", secret: true);
        var pw2 = Ui.Field("Type it again", secret: true);
        pw2.IsVisible = confirm;
        var hint = Ui.Help("");
        this.Scroll(
            new Label { Text = title, FontSize = 20, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 24, 0, 8) },
            Ui.Help(message), pw, pw2, hint,
            Ui.Primary("OK", async () =>
            {
                if (confirm && (pw.Text ?? "").Length < 12) { hint.Text = "Use at least 12 characters."; return; }
                if (confirm && pw.Text != pw2.Text) { hint.Text = "The passwords do not match."; return; }
                await Close(pw.Text);
            }),
            Ui.Secondary("Cancel", () => Close(null)));
        Appearing += (_, _) => pw.Focus();
    }

    protected override bool OnBackButtonPressed() { _ = Close(null); return true; }

    private async Task Close(string? value)
    {
        if (_result.Task.IsCompleted) return;
        await Navigation.PopModalAsync();
        _result.TrySetResult(string.IsNullOrEmpty(value) ? null : value);
    }

    public static async Task<string?> ShowAsync(INavigation nav, string title, string message, bool confirm = false)
    {
        var page = new PasswordPromptPage(title, message, confirm);
        await nav.PushModalAsync(new NavigationPage(page) { BarBackgroundColor = Ui.Accent, BarTextColor = Colors.White });
        return await page._result.Task;
    }
}
