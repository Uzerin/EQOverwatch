using System.Windows;
using System.Windows.Input;
using EQOverwatch.App.Help;

namespace EQOverwatch.App;

/// <summary>Instructions for every tab of the app, in tabs and sub tabs that match the main window's.</summary>
public partial class HelpWindow : Window
{
    private readonly IReadOnlyList<HelpTab> _tabs;

    public HelpWindow()
    {
        _tabs = HelpPages.Load();
        InitializeComponent();
        DataContext = _tabs;
        Interop.DarkWindowChrome.Apply(this, resizable: true);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>Shows the page for a tab and sub tab of the main window (the tab's own page, or Getting Started, when there is none).</summary>
    public void ShowPage(string? tab, string? page)
    {
        HelpTab? helpTab = _tabs.FirstOrDefault(t => tab is not null && t.Name.Equals(tab, StringComparison.OrdinalIgnoreCase)) ?? _tabs.FirstOrDefault();
        if (helpTab is null)
        {
            return;
        }

        // A tab with a page of its own name (Encounter DPS) opens on that overview page.
        helpTab.SelectedPage = helpTab.Page(helpTab.Name) ?? (page is null ? null : helpTab.Page(page)) ?? helpTab.Pages.FirstOrDefault();
        Tabs.SelectedItem = helpTab;
    }
}
