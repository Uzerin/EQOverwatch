using System.IO;
using System.Text.RegularExpressions;
using EQOverwatch.App.Help;
using Xunit;

namespace EQOverwatch.App.Tests;

public class HelpPagesTests
{
    [Fact]
    public void The_page_format_is_read_and_a_tab_named_twice_is_merged()
    {
        IReadOnlyList<HelpTab> tabs = HelpPages.Parse(
            "// a comment\n# Loot\n## Drop Table\n### What it shows\nEach mob\nand its drops.\n### Servers\nKept apart.\n# Maps\n## Maps\n### Map pack\nInstalls it.\n# Loot\n## Posted Loot\n### Posted\nLists.\n");
        Assert.Equal(new[] { "Loot", "Maps" }, tabs.Select(t => t.Name));
        HelpTab loot = tabs[0];
        Assert.Equal(new[] { "Drop Table", "Posted Loot" }, loot.Pages.Select(p => p.Name));
        Assert.Equal(new HelpSection("What it shows", "Each mob and its drops."), loot.Pages[0].Sections[0]);
        Assert.Equal("Drop Table", loot.SelectedPage?.Name);
    }

    [Fact]
    public void Every_tab_and_sub_tab_of_the_main_window_has_a_help_page()
    {
        IReadOnlyList<HelpTab> help = HelpPages.Load();
        Assert.Equal("Getting Started", help[0].Name);
        Assert.All(help.SelectMany(t => t.Pages), p => Assert.NotEmpty(p.Sections));

        var missing = new List<string>();
        List<(string Tab, string? Page)> tabs = MainWindowTabs();
        Assert.True(tabs.Count > 30 && tabs.Contains(("Logs", "Chat")) && tabs.Contains(("Encounter DPS", "Damage Taken")));
        foreach ((string tab, string? page) in tabs)
        {
            HelpTab? helpTab = help.FirstOrDefault(t => t.Name == tab);
            if (helpTab is null)
            {
                missing.Add(tab);
            }
            else if (page is not null && helpTab.Page(page) is null)
            {
                missing.Add(tab + " / " + page);
            }
        }

        Assert.True(missing.Count == 0, "No Help page for: " + string.Join(", ", missing));
    }

    /// <summary>The main window's tabs and their sub tabs (one level down), from MainWindow.xaml.</summary>
    private static List<(string Tab, string? Page)> MainWindowTabs()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "src", "EQOverwatch.App", "MainWindow.xaml")))
        {
            dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("MainWindow.xaml not found");
        }

        string xaml = File.ReadAllText(Path.Combine(dir, "src", "EQOverwatch.App", "MainWindow.xaml"));
        var result = new List<(string, string?)>();
        var stack = new List<string>();
        foreach (Match m in Regex.Matches(xaml, @"<(/?)TabItem(?=[\s>/])([^>]*?)(/?)>"))
        {
            if (m.Groups[1].Value == "/")
            {
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            string attrs = m.Groups[2].Value;
            Match name = Regex.Match(attrs, "\\bHeader=\"([^\"{]+)\"");
            if (!name.Success)
            {
                name = Regex.Match(attrs, "AutomationProperties.Name=\"([^\"]+)\"");
            }

            string header = name.Success ? name.Groups[1].Value.Replace("&amp;", "&") : "?";
            if (stack.Count == 0)
            {
                result.Add((header, null));
            }
            else if (stack.Count == 1)
            {
                result.Add((stack[0], header));
            }

            if (m.Groups[3].Value != "/")
            {
                stack.Add(header);
            }
        }

        return result;
    }
}
