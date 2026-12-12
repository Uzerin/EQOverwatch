using EQOverwatch.Core.Roster;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.17.1: every class change is kept.</summary>
public class V1171Tests
{
    [Fact]
    public void Every_class_change_is_kept_and_saved()
    {
        var roster = new PlayerRoster();
        DateTime start = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        roster.LearnPlayer("Testwar", "Warrior", 60, "frostreaver", start);
        for (int i = 1; i <= 100; i++)
        {
            roster.LearnClassAt("Testwar", i % 2 == 0 ? "Warrior" : "Druid", "frostreaver", start.AddHours(i));
        }

        Assert.Equal(101, roster.GetClassHistory("Testwar", "frostreaver").Count);
        Assert.Equal("WAR", roster.GetClassLabel("Testwar", "frostreaver", start.AddMinutes(30)));

        var loaded = new PlayerRoster();
        loaded.Load(PlayerRoster.Sanitize(roster.ToSettings()));
        Assert.Equal(101, loaded.GetClassHistory("Testwar", "frostreaver").Count);
    }

    [Fact]
    public void Settings_from_before_ask_for_the_class_read_again()
    {
        Assert.False(new AppSettings().ClassHistoryUncapped);
    }
}
