using System.Globalization;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>Joining a group last: the people already in it are filled in from the invite, group lines, shared fights and heals.</summary>
public class GroupFillInTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0);

    private static PartyTracker Joined(string inviter = "Bruiser")
    {
        var party = new PartyTracker();
        party.Observe("Lonely", $"{inviter} invites you to join a group.", T0);
        party.Observe("Lonely", $"You notify {inviter} that you agree to join the group.", T0);
        party.Observe("Lonely", "You have joined the group.", T0);
        return party;
    }

    [Fact]
    public void The_inviter_loot_and_role_lines_fill_in_the_group()
    {
        PartyTracker party = Joined();
        Assert.True(party.IsMember("Bruiser", T0));

        party.Observe("Lonely", "--Slashy has looted a Spider Silk from a giant spider's corpse.--", T0);
        party.Observe("Lonely", "The master looter, Lootah, looted 4 platinum from the corpse (with a bonus).", T0);
        party.Observe("Lonely", "Zappo is now group Main Assist", T0);
        party.Observe("Lonely", "--You have looted a Bone Chip from a skeleton's corpse.--", T0);
        Assert.True(party.IsMember("Slashy", T0));
        Assert.True(party.IsMember("Lootah", T0));
        Assert.True(party.IsMember("Zappo", T0));

        party.Observe("Lonely", "You have been removed from the group.", T0);
        Assert.False(party.IsMember("Bruiser", T0));
        party.Observe("Lonely", "--Slashy has looted a Spider Silk from a giant spider's corpse.--", T0);
        Assert.False(party.IsMember("Slashy", T0)); // not in a group: loot says nothing
    }

    [Fact]
    public void Two_shared_fights_count_but_one_assist_does_not()
    {
        PartyTracker party = Joined();
        party.ObserveAttack("Lonely", "a sand giant", T0);
        party.ObserveAttack("Helper", "a sand giant", T0.AddSeconds(2));
        party.ObserveAttack("Helper", "a sand giant", T0.AddSeconds(4));
        Assert.False(party.IsMember("Helper", T0)); // one fight: an assist

        party.ObserveAttack("Helper", "a desert tarantula", T0.AddMinutes(3));
        party.ObserveAttack("Bruiser", "a desert tarantula", T0.AddMinutes(3).AddSeconds(1)); // the inviter is in the group
        Assert.True(party.IsMember("Helper", T0.AddMinutes(4)));

        // The same mob name after a pause is another fight; too far apart, the shares don't add up.
        party.ObserveAttack("Passer", "a sand giant", T0.AddMinutes(10));
        party.ObserveAttack("Lonely", "a sand giant", T0.AddMinutes(10));
        party.ObserveAttack("Passer", "a sand giant", T0.AddMinutes(40));
        party.ObserveAttack("Lonely", "a sand giant", T0.AddMinutes(40));
        Assert.False(party.IsMember("Passer", T0.AddMinutes(40)));
    }

    [Fact]
    public void Healing_someone_in_the_group_counts_but_not_in_a_raid()
    {
        PartyTracker party = Joined();
        party.ObserveHeal("Healz", "Randomguy", T0);
        Assert.False(party.IsMember("Healz", T0));
        party.ObserveHeal("Healz", "Bruiser", T0);
        Assert.True(party.IsMember("Healz", T0));

        var raid = new PartyTracker();
        raid.Observe("Lonely", "You have joined the group.", T0);
        raid.Observe("Lonely", "You have joined the raid.", T0);
        raid.ObserveHeal("Cleric", "Lonely", T0);
        raid.ObserveAttack("Lonely", "a sand giant", T0);
        raid.ObserveAttack("Warr", "a sand giant", T0);
        raid.ObserveAttack("Lonely", "a scorpion", T0.AddMinutes(1));
        raid.ObserveAttack("Warr", "a scorpion", T0.AddMinutes(1));
        Assert.False(raid.IsMember("Cleric", T0));
        Assert.False(raid.IsMember("Warr", T0.AddMinutes(1)));
    }

    private static void Feed(DpsTrackerService tracker, string owner, DateTime at, string message)
    {
        string line = "[" + at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;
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
    public void The_parse_learns_the_group_from_the_fights()
    {
        var tracker = new DpsTrackerService();
        tracker.OnlyParty = true;
        Feed(tracker, "Lonely", T0, "You have joined the group.");
        Feed(tracker, "Lonely", T0.AddSeconds(1), "You slash a sand giant for 40 points of damage.");
        Feed(tracker, "Lonely", T0.AddSeconds(2), "Helper slashes a sand giant for 30 points of damage.");
        Feed(tracker, "Lonely", T0.AddSeconds(40), "You slash a scorpion for 40 points of damage.");
        Feed(tracker, "Lonely", T0.AddSeconds(41), "Helper slashes a scorpion for 30 points of damage.");
        Assert.True(tracker.Party.IsMember("Helper", T0.AddSeconds(41)));
    }
}
