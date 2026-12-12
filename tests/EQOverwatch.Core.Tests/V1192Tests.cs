using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1192Tests
{
    private static readonly ScreenRect[] Screens =
    {
        new(0, 0, 3840, 2160),
        new(1548, -1620, 2880, 1620), // above the primary, narrower
    };

    [Fact]
    public void A_window_in_a_gap_between_monitors_moves_onto_the_nearest()
    {
        var gap = new ScreenRect(100, -900, 600, 400); // above the primary, left of the upper monitor
        ScreenRect fit = OverlayPlacement.FitToMonitors(gap, Screens);
        Assert.Equal(new ScreenRect(100, 0, 600, 400), fit);
    }

    [Fact]
    public void A_window_a_monitor_shows_stays_put()
    {
        var shown = new ScreenRect(1700, -1000, 600, 400);
        Assert.Equal(shown, OverlayPlacement.FitToMonitors(shown, Screens));
        var partly = new ScreenRect(3500, 500, 600, 400); // hangs off the right edge but its top bar is visible
        Assert.Equal(partly, OverlayPlacement.FitToMonitors(partly, Screens));
    }

    [Fact]
    public void A_window_bigger_than_its_new_monitor_is_shrunk_to_fit()
    {
        ScreenRect fit = OverlayPlacement.FitToMonitors(new ScreenRect(-6000, 100, 4000, 3000), Screens);
        Assert.Equal(new ScreenRect(0, 0, 3840, 2160), fit);
    }

    [Fact]
    public void The_data_column_says_what_a_zone_still_needs()
    {
        Assert.Equal("Ranked", new ZoneRank("Befallen", 4, true, 100, 50, 3, 5.0).DataText);
        Assert.Equal("2 of 3 players · 0.7 of 5 h", new ZoneRank("Befallen", 4, true, 100, 50, 2, 0.7).DataText);
        Assert.Equal("1.3 of 5 h", new ZoneRank("Befallen", 4, true, 100, 50, 5, 1.3).DataText);
        Assert.Equal("1 of 3 players", new ZoneRank("Befallen", 4, true, 100, 50, 1, 9).DataText);
    }
}
