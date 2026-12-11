using System.Text.Json;
using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.16.0: Help in Search everything and on the phone view.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Search_finds_help_sections_last_and_opens_their_page()
    {
        using var h = new Harness();
        (string? Tab, string? Page) opened = (null, null);
        h.Vm.ShowHelpRequested += (tab, page) => opened = (tab, page);

        IReadOnlyList<SearchHit> hits = h.Vm.SearchEverything("Buy and Sell");

        SearchHit help = Assert.Single(hits, x => x.Kind == "Help" && x.Text == "Buy and Sell");
        Assert.Equal("Loot › Drop Table", help.Detail);
        Assert.Equal("Help", hits[^1].Kind);
        help.Open();
        Assert.Equal(("Loot", "Drop Table"), opened);
    }

    [Fact]
    public void Phone_help_lists_the_help_tabs()
    {
        using var h = new Harness();
        string json = JsonSerializer.Serialize(h.Vm.PhoneSection("help", new Dictionary<string, string>(), DateTime.UtcNow));
        Assert.Contains("\"Getting Started\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Buy and Sell\"", json, StringComparison.Ordinal);
    }
}
