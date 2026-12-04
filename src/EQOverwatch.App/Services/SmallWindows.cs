using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace EQOverwatch.App.Services;

/// <summary>One zone in the bonus pop-up: "Sanctus Seru" and "Experience (55–60)".</summary>
public sealed record BonusAlertZone(string Zone, string Detail);

/// <summary>Small windows built in code: the bonus zone pop-up and plain tables.</summary>
public static class SmallWindows
{
    private static Window Make(string title)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
            MinWidth = 280,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
        };
        window.SetResourceReference(Control.BackgroundProperty, "WindowBgBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        if (Application.Current?.MainWindow is { IsVisible: true } owner && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        return window;
    }

    /// <summary>Today's bonus zones that fit a character who just logged in; clicking a zone calls <paramref name="open"/> with it.</summary>
    public static void ShowBonusAlert(string title, IReadOnlyList<BonusAlertZone> zones, Action<string> open)
    {
        Window window = Make(title);
        window.Topmost = true;
        window.ShowActivated = false;
        var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < zones.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            BonusAlertZone z = zones[i];
            var link = new Hyperlink(new Run(z.Zone)) { ToolTip = "Open it in Resource Hunter" };
            link.Click += (_, _) => open(z.Zone);
            var name = new TextBlock(link) { Margin = new Thickness(0, 2, 16, 2) };
            var detail = new TextBlock { Text = z.Detail, Margin = new Thickness(0, 2, 0, 2) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetRow(name, i);
            Grid.SetRow(detail, i);
            Grid.SetColumn(detail, 1);
            grid.Children.Add(name);
            grid.Children.Add(detail);
        }

        panel.Children.Add(grid);
        var close = new Button { Content = "Close", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => window.Close();
        panel.Children.Add(close);
        window.Content = panel;
        Interop.DarkWindowChrome.Apply(window, resizable: false);
        window.Show();
    }

    /// <summary>A plain table with a line of text above it.</summary>
    public static void ShowTable(string title, string intro, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        Window window = Make(title);
        var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        if (intro.Length > 0)
        {
            var text = new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Margin = new Thickness(0, 0, 0, 10) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            panel.Children.Add(text);
        }

        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        for (int c = 0; c < headers.Count; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (int r = 0; r <= rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] cells = r == 0 ? headers.ToArray() : rows[r - 1];
            for (int c = 0; c < headers.Count && c < cells.Length; c++)
            {
                var cell = new TextBlock
                {
                    Text = cells[c],
                    Margin = new Thickness(0, 2, 18, 2),
                    TextAlignment = c == 0 ? TextAlignment.Left : TextAlignment.Right,
                    HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                };
                if (r == 0)
                {
                    cell.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                }

                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        panel.Children.Add(grid);
        var close = new Button { Content = "Close", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => window.Close();
        panel.Children.Add(close);
        window.Content = panel;
        Interop.DarkWindowChrome.Apply(window, resizable: false);
        window.Show();
    }
}
