using EQOverwatch.Core.Roster;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.17.0: class changes added and removed by hand in the Class History tab.</summary>
public class V1170Tests
{
    private const string Server = "frostreaver";

    private static DateTime Utc(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static PlayerRoster Cleric()
    {
        var roster = new PlayerRoster { Clock = () => new DateTime(2026, 12, 1), UtcNow = () => Utc(12, 1) };
        roster.LearnPlayer("Testcleric", "Cleric", 60, Server, Utc(9, 2));
        roster.LearnClassAt("Testcleric", "Cleric", Server, Utc(11, 30));
        return roster;
    }

    [Fact]
    public void Added_change_relabels_fights_from_then_until_the_next_change()
    {
        PlayerRoster roster = Cleric();
        Assert.True(roster.AddClassChange("Testcleric", Server, Utc(10, 14, 20), "Shaman"));
        roster.LearnClassAt("Testcleric", "Cleric", Server, Utc(11, 30));

        Assert.Equal("CLR", roster.GetClassLabel("Testcleric", Server, Utc(10, 1)));
        Assert.Equal("SHM", roster.GetClassLabel("Testcleric", Server, Utc(10, 20)));
        Assert.Equal("CLR", roster.GetClassLabel("Testcleric", Server, Utc(12, 1)));
        IReadOnlyList<ClassChange> history = roster.GetClassHistory("Testcleric", Server);
        Assert.Equal(new[] { "Cleric", "Shaman", "Cleric" }, history.Select(c => c.Class));
        Assert.True(history[1].Manual);
    }

    [Fact]
    public void Log_sightings_never_remove_an_added_change()
    {
        PlayerRoster roster = Cleric();
        roster.AddClassChange("Testcleric", Server, Utc(10, 14), "Shaman");
        roster.LearnClassAt("Testcleric", "Shaman", Server, Utc(10, 10)); // same class seen earlier
        roster.LearnClassAt("Testcleric", "Cleric", Server, Utc(9, 1));

        Assert.Contains(roster.GetClassHistory("Testcleric", Server), c => c.Manual && c.At == Utc(10, 14) && c.Class == "Shaman");
        Assert.Equal("SHM", roster.GetClassLabel("Testcleric", Server, Utc(10, 12)));
    }

    [Fact]
    public void Removed_log_change_stays_removed_when_logs_are_read_again()
    {
        PlayerRoster roster = Cleric();
        roster.LearnClassAt("Testcleric", "Wizard", Server, Utc(10, 1));
        Assert.Equal("WIZ", roster.GetClassLabel("Testcleric", Server, Utc(10, 5)));

        Assert.True(roster.RemoveClassChange("Testcleric", Server, Utc(10, 1), "Wizard"));
        roster.LearnClassAt("Testcleric", "Wizard", Server, Utc(10, 1));
        roster.LearnClassAt("Testcleric", "Wizard", Server, Utc(10, 3));
        Assert.Equal("CLR", roster.GetClassLabel("Testcleric", Server, Utc(10, 5)));

        // A wizard seen after the removed run is new information.
        roster.LearnClassAt("Testcleric", "Wizard", Server, Utc(12, 5));
        Assert.Equal("WIZ", roster.GetClassLabel("Testcleric", Server, Utc(12, 6)));
    }

    [Fact]
    public void Added_and_removed_changes_survive_save_and_load()
    {
        PlayerRoster roster = Cleric();
        roster.LearnClassAt("Testcleric", "Wizard", Server, Utc(10, 1));
        roster.RemoveClassChange("Testcleric", Server, Utc(10, 1), "Wizard");
        roster.AddClassChange("Testcleric", Server, Utc(10, 14), "Shaman");

        var loaded = new PlayerRoster();
        loaded.Load(PlayerRoster.Sanitize(roster.ToSettings()));
        loaded.LearnClassAt("Testcleric", "Wizard", Server, Utc(10, 2));

        Assert.Equal(roster.GetClassHistory("Testcleric", Server), loaded.GetClassHistory("Testcleric", Server));
        Assert.Equal("CLR", loaded.GetClassLabel("Testcleric", Server, Utc(10, 5)));
        Assert.Equal("SHM", loaded.GetClassLabel("Testcleric", Server, Utc(10, 20)));
    }

    [Fact]
    public void Adding_a_change_for_an_unknown_character_adds_them()
    {
        var roster = new PlayerRoster();
        Assert.True(roster.AddClassChange("Newtoon", Server, Utc(12, 1), "Bard"));
        Assert.Equal("BRD", roster.GetClassLabel("Newtoon", Server, Utc(12, 2)));
        Assert.False(roster.AddClassChange("Newtoon", Server, Utc(12, 1), "Bard"));
        Assert.False(roster.AddClassChange("Newtoon", Server, Utc(12, 1), "Not a class"));
    }

    [Fact]
    public void Removing_an_added_change_puts_the_log_class_back()
    {
        PlayerRoster roster = Cleric();
        roster.AddClassChange("Testcleric", Server, Utc(10, 14), "Shaman");
        Assert.True(roster.RemoveClassChange("Testcleric", Server, Utc(10, 14), "Shaman"));
        Assert.Equal("CLR", roster.GetClassLabel("Testcleric", Server, Utc(10, 20)));
        Assert.False(roster.RemoveClassChange("Testcleric", Server, Utc(10, 14), "Shaman"));
    }
}
