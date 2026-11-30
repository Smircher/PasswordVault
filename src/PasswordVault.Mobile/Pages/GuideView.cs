using PasswordVault.Core.Storage;

namespace PasswordVault.Mobile.Pages;

/// <summary>"How to set this up" box: numbered steps, with links that open the right web page.</summary>
internal static class GuideView
{
    public static View Build(SetupGuide guide)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = "How to set this up", FontSize = 16, FontAttributes = FontAttributes.Bold });
        stack.Add(new Label { Text = guide.Intro, FontSize = 13 }.Fg(Ui.Muted));
        for (var i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            var row = new Grid { ColumnDefinitions = { new(new GridLength(24)), new(GridLength.Star) } };
            row.Add(new Label { Text = $"{i + 1}.", FontAttributes = FontAttributes.Bold, FontSize = 14 }, 0, 0);
            var body = new VerticalStackLayout { Spacing = 2 };
            body.Add(new Label { Text = step.Text, FontSize = 14 });
            if (step.Url is { } url)
            {
                var link = new Label
                {
                    Text = $"{step.LinkText ?? "Open"} ↗", FontSize = 14,
                    TextDecorations = TextDecorations.Underline, Padding = new Thickness(0, 4),
                }.Fg(Ui.Link);
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) => await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred);
                link.GestureRecognizers.Add(tap);
                body.Add(link);
            }
            row.Add(body, 1, 0);
            stack.Add(row);
        }
        var box = new Border
        {
            Content = stack, Padding = new Thickness(14, 12), Margin = new Thickness(0, 12, 0, 4),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
        };
        box.Themed(VisualElement.BackgroundColorProperty, Ui.Panel);
        box.Themed(Border.StrokeProperty, Ui.PanelEdge);
        return box;
    }
}
