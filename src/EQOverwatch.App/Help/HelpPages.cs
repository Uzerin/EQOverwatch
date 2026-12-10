using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EQOverwatch.App.Help;

/// <summary>A section of a Help page: a heading and its text.</summary>
public sealed record HelpSection(string Heading, string Text);

/// <summary>A Help page: one sub tab of the main window (or a tab without sub tabs).</summary>
public sealed record HelpPage(string Name, IReadOnlyList<HelpSection> Sections);

/// <summary>A tab of the Help window: one tab of the main window, with its pages.</summary>
public sealed partial class HelpTab : ObservableObject
{
    public HelpTab(string name, IReadOnlyList<HelpPage> pages)
    {
        Name = name;
        Pages = new ReadOnlyCollection<HelpPage>(pages.ToList());
        _selectedPage = Pages.FirstOrDefault();
    }

    public string Name { get; }

    public ReadOnlyCollection<HelpPage> Pages { get; }

    [ObservableProperty]
    private HelpPage? _selectedPage;

    public HelpPage? Page(string name) => Pages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The Help window's pages, read from Help\HelpPages.txt (built into the app): "# Tab", "## Page", "### Heading" and the text under it.
/// </summary>
public static partial class HelpPages
{
    /// <summary>The pages built into the app, plus any the edition adds.</summary>
    public static IReadOnlyList<HelpTab> Load()
    {
        using Stream? stream = typeof(HelpPages).Assembly.GetManifestResourceStream("EQOverwatch.Help.HelpPages.txt");
        string text = stream is null ? string.Empty : new StreamReader(stream).ReadToEnd();
        AddEditionPages(ref text);
        return Parse(text);
    }

    /// <summary>Lets an edition add or extend pages (in the same format) before they are read.</summary>
    static partial void AddEditionPages(ref string text);

    /// <summary>Reads the page format. A tab named twice is merged, so an edition can add pages to an existing tab.</summary>
    public static IReadOnlyList<HelpTab> Parse(string text)
    {
        var tabs = new List<(string Name, List<(string Name, List<HelpSection> Sections)> Pages)>();
        List<(string Name, List<HelpSection> Sections)>? pages = null;
        List<HelpSection>? sections = null;
        string? heading = null;
        var body = new List<string>();

        void EndSection()
        {
            if (heading is not null && sections is not null)
            {
                sections.Add(new HelpSection(heading, string.Join(" ", body).Trim()));
            }

            heading = null;
            body.Clear();
        }

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                continue; // a comment
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                EndSection();
                heading = line[4..].Trim();
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                EndSection();
                if (pages is null)
                {
                    continue;
                }

                string name = line[3..].Trim();
                var page = pages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (page.Sections is null)
                {
                    page = (name, new List<HelpSection>());
                    pages.Add(page);
                }

                sections = page.Sections;
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                EndSection();
                string name = line[2..].Trim();
                var tab = tabs.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (tab.Pages is null)
                {
                    tab = (name, new List<(string, List<HelpSection>)>());
                    tabs.Add(tab);
                }

                pages = tab.Pages;
                sections = null;
            }
            else if (line.Length > 0 && heading is not null)
            {
                body.Add(line);
            }
        }

        EndSection();
        return tabs.Where(t => t.Pages.Count > 0)
            .Select(t => new HelpTab(t.Name, t.Pages.Select(p => new HelpPage(p.Name, p.Sections)).ToList()))
            .ToList();
    }
}
