using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>Restricted raid instances: "Ready" to the Agent of Change, his answer, then the zone; everyone seen there is in the raid.</summary>
public class InstanceRaidTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 18, 57, 28);
    private const string Agent = "Agent of Change says, 'Your life is in your own hands.'";

    private static PartyTracker EnterVexThal()
    {
        var party = new PartyTracker();
        party.Observe("Tanky", "Plethora says, 'Ready'", T0.AddSeconds(-1));
        party.Observe("Tanky", "You say, 'Ready'", T0);
        party.Observe("Tanky", "You say, 'Place'", T0);
        party.Observe("Tanky", Agent, T0);
        party.Observe("Tanky", "You say, 'Location'", T0);
        party.Observe("Tanky", "LOADING, PLEASE WAIT...", T0.AddSeconds(2));
        party.Observe("Tanky", "You have entered Vex Thal.", T0.AddSeconds(15));
        return party;
    }

    [Fact]
    public void Everyone_seen_in_the_instance_joins_the_raid()
    {
        PartyTracker party = EnterVexThal();
        DateTime t = T0.AddSeconds(30);
        Assert.True(party.IsKnown);
        party.Observe("Tanky", "Hefty rolled a 460 on Shissar Blood.", t);
        party.Observe("Tanky", "Matsrus won the need roll on 1 item(s): Velium Gemmed Rune with a roll of 944.", t);
        party.Observe("Tanky", "--Wies has looted a Shissar Blood from Eom Senshali Xakra Set's corpse.--", t);
        party.Observe("Tanky", "Oodles says, 'Leave'", t);
        party.Observe("Tanky", "Toppinoff tells the raid,  'rez INC << Fluffmaster >>'", t);
        party.ObserveAttack("Gabantik", "a shissar", t);
        party.ObserveAttack("Slashy", "a shissar", t);
        party.ObserveSeen("Bleedy", t);
        party.ObserveHeal("Healbot", "Bleedy", t);
        foreach (string name in new[] { "Hefty", "Matsrus", "Wies", "Oodles", "Toppinoff", "Gabantik", "Slashy", "Bleedy", "Healbot" })
        {
            Assert.True(party.IsMember(name, t), name);
        }

        Assert.False(party.IsMember("Plethora", t)); // said ready before we zoned in
        party.Observe("Tanky", "You have entered The Plane of Mischief.", t.AddMinutes(30)); // zoning doesn't end it
        party.ObserveAttack("Later", "a gnome", t.AddMinutes(31));
        Assert.True(party.IsMember("Hefty", t.AddMinutes(31)));
        Assert.True(party.IsMember("Later", t.AddMinutes(31)));
    }

    [Theory]
    [InlineData("You were removed from the raid.")]
    [InlineData("Your raid was disbanded.")]
    [InlineData("You have left the raid.")]
    public void Leaving_the_raid_ends_it(string line)
    {
        PartyTracker party = EnterVexThal();
        DateTime t = T0.AddMinutes(5);
        party.ObserveAttack("Slashy", "a shissar", t);
        party.Observe("Tanky", line, t.AddSeconds(1));
        Assert.False(party.IsMember("Slashy", t.AddSeconds(2)));
        party.ObserveAttack("Stranger", "a shissar", t.AddSeconds(3));
        Assert.False(party.IsMember("Stranger", t.AddSeconds(3)));
    }

    [Fact]
    public void Camping_out_ends_it_but_an_abandoned_camp_does_not()
    {
        PartyTracker party = EnterVexThal();
        DateTime t = T0.AddMinutes(5);
        party.ObserveAttack("Slashy", "a shissar", t);
        party.Observe("Tanky", "It will take you about 30 seconds to prepare your camp.", t);
        party.Observe("Tanky", "It will take about 5 more seconds to prepare your camp.", t.AddSeconds(25));
        party.Observe("Tanky", "You abandon your preparations to camp.", t.AddSeconds(27));
        party.Observe("Tanky", "Slashy says, 'still here'", t.AddSeconds(40));
        Assert.True(party.IsMember("Slashy", t.AddSeconds(40)));

        party.Observe("Tanky", "It will take about 5 more seconds to prepare your camp.", t.AddSeconds(60));
        party.Observe("Tanky", "Welcome to EverQuest!", t.AddHours(2)); // the next login
        Assert.False(party.IsMember("Slashy", t.AddHours(2)));
    }

    [Fact]
    public void Someone_elses_ready_or_a_late_zone_is_not_an_instance()
    {
        var party = new PartyTracker();
        party.Observe("Tanky", "Plethora says, 'Ready'", T0);
        party.Observe("Tanky", Agent, T0);
        party.Observe("Tanky", "You have entered Vex Thal.", T0.AddSeconds(10));
        party.ObserveAttack("Slashy", "a shissar", T0.AddSeconds(20));
        Assert.False(party.IsMember("Slashy", T0.AddSeconds(20)));

        party.Observe("Tanky", "You say, 'ready'", T0.AddMinutes(1));
        party.Observe("Tanky", Agent, T0.AddMinutes(1));
        party.Observe("Tanky", "You have entered Vex Thal.", T0.AddMinutes(3)); // too long after the Agent
        party.ObserveAttack("Slashy", "a shissar", T0.AddMinutes(4));
        Assert.False(party.IsMember("Slashy", T0.AddMinutes(4)));
    }

    [Fact]
    public void The_instance_is_saved_and_loaded()
    {
        PartyTracker party = EnterVexThal();
        var copy = new PartyTracker();
        copy.Load(party.Save());
        DateTime t = T0.AddMinutes(1);
        copy.ObserveAttack("Slashy", "a shissar", t);
        Assert.True(copy.IsMember("Slashy", t));
    }

    [Fact]
    public void The_parse_shows_unknown_pets_and_players_seen_in_the_instance()
    {
        var tracker = new DpsTrackerService { OnlyParty = true };
        tracker.Party.Observe("Tanky", "You have joined the group.", T0.AddMinutes(-5));
        foreach ((string line, DateTime at) in new[]
                 {
                     ("You say, 'Ready'", T0), (Agent, T0), ("You have entered Vex Thal.", T0.AddSeconds(15)),
                 })
        {
            tracker.Party.Observe("Tanky", line, at);
        }

        Assert.True(tracker.Party.IsKnown);
        tracker.Party.ObserveAttack("Jonarer", "a shissar", T0.AddSeconds(20));
        Assert.True(tracker.Party.IsMember("Jonarer", T0.AddSeconds(20)));
    }
}
