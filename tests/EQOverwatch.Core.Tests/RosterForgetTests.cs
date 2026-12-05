using EQOverwatch.Core.Roster;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>The player list has no size limit; players unseen for 60 days are forgotten, your own characters never.</summary>
public class RosterForgetTests
{
    private static readonly DateTime Day0 = new(2026, 12, 4);

    [Fact]
    public void There_is_no_limit_on_players()
    {
        var roster = new PlayerRoster { Clock = () => Day0 };
        for (int i = 0; i < 6000; i++)
        {
            roster.LearnPlayer("Player" + new string((char)('a' + i % 26), 1) + new string((char)('a' + i / 26 % 26), 1) + new string((char)('a' + i / 676), 1), "Wizard", 60, "frostreaver");
        }

        Assert.True(roster.LearnPlayer("Mortrix", "Necromancer", 60, "frostreaver"));
        Assert.Equal("NEC", roster.GetClassLabel("Mortrix", "frostreaver"));
    }

    [Fact]
    public void Players_unseen_for_60_days_are_forgotten_but_yours_are_kept()
    {
        DateTime today = Day0;
        var roster = new PlayerRoster { Clock = () => today };
        roster.LearnPlayer("Mortrix", "Necromancer", 60, "frostreaver");
        roster.LearnPlayer("Mychar", "Cleric", 60, "frostreaver");
        roster.LearnPet("Gobaner", "Mychar", "frostreaver");
        roster.LearnFromDump(new[] { ("Oldguy", "Wizard", 60, (DateTime?)Day0.AddDays(-90)), ("Newguy", "Rogue", 60, (DateTime?)Day0) }, "frostreaver");

        today = Day0.AddDays(30);
        roster.Touch("Mortrix", "frostreaver", today); // fought in the parse
        Assert.Equal(1, roster.ForgetUnseen((name, _) => name == "Mychar")); // Oldguy: last on 90 days ago
        Assert.Equal(string.Empty, roster.GetClass("Oldguy", "frostreaver"));

        today = Day0.AddDays(75);
        roster.ForgetUnseen((name, _) => name == "Mychar");
        Assert.Equal("Necromancer", roster.GetClass("Mortrix", "frostreaver"));
        Assert.Equal(string.Empty, roster.GetClass("Newguy", "frostreaver"));
        Assert.Equal("Cleric", roster.GetClass("Mychar", "frostreaver"));
        Assert.Equal("Pet", roster.GetClassLabel("Gobaner", "frostreaver"));

        // The day survives a save; an old save without days starts counting today.
        RosterSettings saved = roster.ToSettings();
        Assert.Equal(Day0.AddDays(30), saved.Players.Single(p => p.Name == "Mortrix").LastSeen);
        saved.Players.ForEach(p => p.LastSeen = null);
        saved.Pets.ForEach(p => p.LastSeen = null);
        var reloaded = new PlayerRoster { Clock = () => today };
        reloaded.Load(saved);
        Assert.Equal(0, reloaded.ForgetUnseen((_, _) => false));
    }

    [Fact]
    public void A_who_title_gives_the_class()
    {
        Assert.True(EqClass.TryNormalize("Warlock (Necromancer)", out string cls));
        Assert.Equal("Necromancer", cls);
        Assert.False(EqClass.TryNormalize("Grandmaster", out _));
    }
}
