using PasswordVault.Core.Storage;

namespace PasswordVault.App;

/// <summary>"How to set this up" box and small notes, shared by the account and vault forms.</summary>
internal static class GuidePanel
{
    /// <summary>Numbered setup steps with links, added to <paramref name="g"/> spanning all its columns.</summary>
    public static void Add(TableLayoutPanel g, SetupGuide guide)
    {
        var box = new GroupBox { Text = "How to set this up", AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8), Margin = new Padding(3, 0, 3, 10) };
        var steps = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var intro = new Label { Text = guide.Intro, AutoSize = true, MaximumSize = new Size(500, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 4, 3, 6) };
        steps.Controls.Add(intro);
        steps.SetColumnSpan(intro, 2);

        for (var i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            steps.Controls.Add(new Label { Text = $"{i + 1}.", AutoSize = true, Font = new Font(Ui.Base, FontStyle.Bold), Margin = new Padding(3, 4, 2, 0) });
            var cell = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            cell.Controls.Add(new Label { Text = step.Text, AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(3, 4, 3, 0) });
            if (step.Url is { } url)
            {
                var link = new LinkLabel { Text = $"{step.LinkText ?? "Open"} ↗", AutoSize = true, Margin = new Padding(3, 2, 3, 0) };
                link.LinkClicked += (_, _) => Ui.OpenBrowser(url);
                cell.Controls.Add(link);
            }
            steps.Controls.Add(cell);
        }
        box.Controls.Add(steps);
        g.Controls.Add(box);
        g.SetColumnSpan(box, g.ColumnCount);
    }

    public static Label Note(TableLayoutPanel g, string? text, int top = 10)
    {
        var l = new Label { Text = text ?? "", AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DimGray, Margin = new Padding(3, top, 3, 3) };
        g.Controls.Add(l);
        g.SetColumnSpan(l, g.ColumnCount);
        return l;
    }

    /// <summary>Bottom-docked disclaimer; a docked label does not auto-size, so measure it.</summary>
    public static Label Disclaimer(int width)
    {
        var font = new Font(Ui.Base.FontFamily, 8.25f);
        var height = TextRenderer.MeasureText(SetupGuides.Disclaimer, font, new Size(width - 24, 0), TextFormatFlags.WordBreak).Height + 10;
        return new Label
        {
            Text = SetupGuides.Disclaimer, Dock = DockStyle.Bottom, Height = height,
            ForeColor = Color.DimGray, Font = font, Padding = new Padding(12, 6, 12, 0),
        };
    }

    /// <summary>Sets up a fixed-size dialog that scrolls its content instead of growing past the screen.</summary>
    public static Panel ScrollingDialog(Form f, string title, int width = 660, int height = 760)
    {
        f.Text = title;
        f.Font = Ui.Base;
        f.Icon = Ui.AppIcon;
        f.StartPosition = FormStartPosition.CenterParent;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = f.MinimizeBox = false;
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 800);
        f.ClientSize = new Size(Math.Min(width, work.Width - 40), Math.Min(height, work.Height - 60));
        return new Panel { Dock = DockStyle.Fill, AutoScroll = true };
    }
}
