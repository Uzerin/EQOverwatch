using EQOverwatch.App.Services;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.ResourceHunter;
using Xunit;

namespace EQOverwatch.App.Tests;

public sealed class V180AppTests
{
    [Fact]
    public void The_bonus_popup_lists_every_bonus_whose_levels_fit()
    {
        var zones = new[]
        {
            new ResourceZoneBonus("Upper Ruins", ResourceBonus.Loot, ResourceBonusSource.Website, 0, 50, 60),
            new ResourceZoneBonus("High Hold", ResourceBonus.Experience, ResourceBonusSource.Website, 0, 55, 60),
            new ResourceZoneBonus("Low Meadow", ResourceBonus.Aa, ResourceBonusSource.Website, 0, 10, 20),
            new ResourceZoneBonus("Quiet Vale", ResourceBonus.None, ResourceBonusSource.Website, 0, 50, 60),
            new ResourceZoneBonus("Odd Pass", ResourceBonus.Skill, ResourceBonusSource.Shared, 1),
        };

        List<BonusAlertZone> fits = MainViewModel.BonusesFor(zones, 58);
        Assert.Equal(new[] { "High Hold", "Upper Ruins" }, fits.Select(z => z.Zone));
    }

    [Fact]
    public void Gate_rates_read_like_the_preview()
    {
        Assert.Equal("—", MainViewModel.GateRate(0, 0, withCounts: true));
        Assert.EndsWith("%", MainViewModel.GateRate(46, 3, withCounts: false), StringComparison.Ordinal);
        Assert.StartsWith("3 / 46 (", MainViewModel.GateRate(46, 3, withCounts: true), StringComparison.Ordinal);
    }
}
