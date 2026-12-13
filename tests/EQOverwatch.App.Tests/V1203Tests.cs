using System.IO;
using Xunit;

namespace EQOverwatch.App.Tests;

public class V1203Tests
{
    private static string Source(params string[] parts)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "src", "EQOverwatch.App", "MainWindow.xaml")))
        {
            dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("repo not found");
        }

        return File.ReadAllText(Path.Combine(new[] { dir, "src", "EQOverwatch.App" }.Concat(parts).ToArray()));
    }

    [Fact]
    public void Tab_pages_are_seen_by_screen_readers()
    {
        // WPF hands a tab's page to screen readers only through the template part with this name.
        Assert.Contains("x:Name=\"PART_SelectedContentHost\" ContentSource=\"SelectedContent\"", Source("Themes", "ModernStyles.xaml"));
    }

    [Fact]
    public void Busiest_times_has_an_hour_label_every_three_hours()
    {
        string xaml = Source("MainWindow.xaml");
        foreach (string hour in new[] { "12a", "3a", "6a", "9a", "12p", "3p", "6p", "9p" })
        {
            Assert.Contains($"Text=\"{hour}\"", xaml);
        }
    }
}
