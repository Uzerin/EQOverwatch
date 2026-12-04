using System.Globalization;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>The parse keeps only your characters' groups and raids, learnt from the log's join, leave and chat lines.</summary>
public class PartyFilterTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0);

    private static string Line(DateTime at, string message) =>
        "[" + at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    private static void Feed(DpsTrackerService tracker, string owner, DateTime at, string message)
    {
        string line = Line(at, message);
        tracker.OnLogOwner(owner);
        if (CombatLineParser.TryParse(line, at, owner, out CombatEvent e))
        {
            tracker.OnCombatEvent(e);
        }
        else
        {
            tracker.OnLogClock(at);
            tracker.OnNonCombatMessage(line.AsSpan(LogLineFormat.MessageOffset));
        }
    }

    [Fact]
    public void Joins_leaves_chat_and_leaders_make_the_group_and_raid()
    {
        var party = new PartyTracker();
        Assert.False(party.IsKnown);

        party.Observe("Stackprime", "Oodles has joined the group.", T0);
        party.Observe("Stackprime", "Ream joined the raid.", T0);
        party.Observe("Stackprime", "Kaelra tells the raid,  'inc'", T0);
        party.Observe("Stackprime", "Myriad is now the leader of your group.", T0);
        Assert.True(party.IsKnown);
        Assert.True(party.IsMember("Oodles", T0));
        Assert.True(party.IsMember("Ream", T0));
        Assert.True(party.IsMember("Kaelra", T0));
        Assert.True(party.IsMember("Myriad", T0));
        Assert.False(party.IsMember("Throwin", T0));

        party.Observe("Stackprime", "Ream has left the raid.Kaelra has left the raid.", T0);
        Assert.False(party.IsMember("Ream", T0));
        Assert.False(party.IsMember("Kaelra", T0));

        party.Observe("Stackprime", "You have been removed from the group.", T0);
        Assert.True(party.IsMember("Oodles", T0)); // moved to another group of the raid: still in the raid

        party.Observe("Stackprime", "Your raid was disbanded.", T0);
        Assert.False(party.IsMember("Oodles", T0));
    }

    [Fact]
    public void A_raid_roster_dump_taken_after_joining_adds_everyone_in_it()
    {
        var party = new PartyTracker();
        party.SetRosters(new[] { (T0.AddMinutes(-30), (IEnumerable<string>)new[] { "Old" }), (T0.AddMinutes(5), new[] { "Bandaids", "Throwin" }) });

        Assert.False(party.IsMember("Bandaids", T0.AddMinutes(10))); // not in a raid
        party.Observe("Stackprime", "You have joined the raid.", T0);
        Assert.True(party.IsMember("Bandaids", T0.AddMinutes(10)));
        Assert.False(party.IsMember("Old", T0.AddMinutes(10))); // dumped before this raid

        party.Observe("Stackprime", "Your raid was disbanded.", T0.AddMinutes(20));
        Assert.False(party.IsMember("Bandaids", T0.AddMinutes(30)));
    }

    [Fact]
    public void A_player_moved_out_of_your_group_inside_a_raid_stays_until_they_leave_the_raid()
    {
        var party = new PartyTracker();
        party.Observe("Stackprime", "You have joined the raid.", T0);
        party.Observe("Stackprime", "Throwin has joined the group.", T0.AddMinutes(1));
        party.Observe("Stackprime", "Throwin has left the group.", T0.AddMinutes(2));
        Assert.True(party.IsMember("Throwin", T0.AddMinutes(3)));

        party.Observe("Stackprime", "Throwin has left the raid.", T0.AddMinutes(4));
        Assert.False(party.IsMember("Throwin", T0.AddMinutes(5)));

        var solo = new PartyTracker(); // outside a raid, leaving the group means gone
        solo.Observe("Stackprime", "Throwin has joined the group.", T0);
        solo.Observe("Stackprime", "Throwin has left the group.", T0.AddMinutes(1));
        Assert.False(solo.IsMember("Throwin", T0.AddMinutes(2)));
    }

    [Fact]
    public void The_state_survives_a_save_and_load()
    {
        var party = new PartyTracker();
        party.Observe("Stackprime", "Oodles has joined the group.", T0);
        var copy = new PartyTracker();
        copy.Load(party.Save());
        Assert.True(copy.IsKnown);
        Assert.True(copy.IsMember("Oodles", T0));
    }

    [Fact]
    public void Heals_and_hits_from_players_outside_the_group_are_left_out()
    {
        var tracker = new LiveDpsTracker { OnlyParty = true };
        tracker.AddKnownPlayer("Abundancei");
        Feed(tracker, "Abundancei", T0, "Kaelra has joined the group.");
        Feed(tracker, "Abundancei", T0.AddSeconds(1), "You slash a gnome for 100 points of damage.");
        Feed(tracker, "Abundancei", T0.AddSeconds(2), "Kaelra slashes a gnome for 50 points of damage.");
        Feed(tracker, "Abundancei", T0.AddSeconds(2), "Throwin slashes a gnome for 70 points of damage.");
        Feed(tracker, "Abundancei", T0.AddSeconds(3), "Kaelra healed you for 300 hit points by Healing.");
        Feed(tracker, "Abundancei", T0.AddSeconds(3), "Throwin healed Bandaids for 400 hit points by Healing.");
        Feed(tracker, "Abundancei", T0.AddSeconds(4), "A gnome has been slain by Abundancei!");

        EncounterSnapshot fight = Assert.Single(tracker.Snapshot.Completed);
        Assert.Equal(150, fight.TotalDamage);
        Assert.DoesNotContain(fight.Participants, p => p.Name == "Throwin");
        Assert.Equal("Kaelra", Assert.Single(fight.HealingRows).Name);
    }

    [Fact]
    public void Everyone_counts_while_no_group_or_raid_line_has_been_seen_or_the_option_is_off()
    {
        foreach (bool onlyParty in new[] { true, false })
        {
            var tracker = new LiveDpsTracker { OnlyParty = onlyParty };
            tracker.AddKnownPlayer("Abundancei");
            if (!onlyParty)
            {
                Feed(tracker, "Abundancei", T0, "Kaelra has joined the group.");
            }

            Feed(tracker, "Abundancei", T0.AddSeconds(1), "You slash a gnome for 100 points of damage.");
            Feed(tracker, "Abundancei", T0.AddSeconds(2), "Throwin slashes a gnome for 70 points of damage.");
            Feed(tracker, "Abundancei", T0.AddSeconds(3), "Throwin healed you for 400 hit points by Healing.");
            Feed(tracker, "Abundancei", T0.AddSeconds(4), "A gnome has been slain by Abundancei!");

            EncounterSnapshot fight = Assert.Single(tracker.Snapshot.Completed);
            Assert.Equal(170, fight.TotalDamage);
            Assert.Equal("Throwin", Assert.Single(fight.HealingRows).Name);
        }
    }
}
