using EQOverwatch.Core.Models;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Session;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.30.4: characters who share a name on two servers are kept apart.</summary>
public sealed class V1304Tests
{
    private static readonly DateTime T0 = new(2026, 12, 23, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Ability_and_divine_aura_bars_belong_to_the_server_of_the_log()
    {
        var engine = new TriggerEngineService();
        var abilities = new AbilityTrackerService(engine);
        abilities.SetAbilities(new[] { new TrackedAbilitySetting { Name = "Defensive Discipline", IsEnabled = true, ActiveSeconds = 180, CooldownSeconds = 900 } });
        abilities.OnLine("Alba", "north", "You activate Defensive Discipline.", T0);
        abilities.OnLine("Alba", "south", "You activate Defensive Discipline.", T0.AddSeconds(1)); // not the same use
        Assert.Equal(2, engine.Snapshot.Timers.Count(t => t.Server == "north"));
        Assert.Equal(2, engine.Snapshot.Timers.Count(t => t.Server == "south"));

        abilities.OnLine("Bron", "south", "Alba activates Defensive Discipline.", T0.AddSeconds(2)); // the same use, seen by another log
        Assert.Equal(4, abilities.TimersStarted);

        var auras = new TriggerEngineService();
        var cooldowns = new CooldownTrackerService(auras);
        foreach (string server in new[] { "north", "south" })
        {
            cooldowns.OnLine("Alba", server, "You begin casting Divine Aura.", T0);
        }

        string landed = CooldownTrackerService.DivineAuraLanded;
        cooldowns.OnLine("Alba", "north", landed, T0.AddSeconds(1));
        cooldowns.OnLine("Alba", "south", landed, T0.AddSeconds(1));
        Assert.Equal(new[] { "north", "south" }, auras.Snapshot.Timers.Select(t => t.Server).Order());
        Assert.Single(auras.Snapshot.Timers.Select(t => t.Text).Distinct());
    }

    [Fact]
    public void Groups_are_kept_for_each_server_and_an_older_saved_group_goes_to_the_log_that_carries_on()
    {
        var party = new PartyTracker();
        party.Observe("Alba", "You have joined the group.", T0, "north");
        party.Observe("Alba", "Corwin has joined the group.", T0, "north");
        party.Observe("Alba", "You have joined the group.", T0, "south");

        Assert.True(party.IsMember("Corwin", T0, "north"));
        Assert.False(party.IsMember("Corwin", T0, "south"));
        Assert.Equal((false, false), party.Membership("Corwin", T0, "south"));
        party.ObserveHeal("Dessa", "Corwin", T0, "south");
        Assert.False(party.IsMember("Dessa", T0));

        var again = new PartyTracker();
        again.Load(party.Save());
        Assert.True(again.IsMember("Corwin", T0, "north"));
        Assert.False(again.IsMember("Corwin", T0, "south"));

        var older = new PartyTracker();
        older.Load(new[] { new PartyState { Owner = "Alba", InGroup = true, Group = { "Corwin" } } });
        Assert.True(older.IsMember("Corwin", T0, "north"));
        older.Observe("Alba", "Elric has joined the group.", T0, "north");
        PartyState kept = Assert.Single(older.Save());
        Assert.Equal(("north", 2), (kept.Server, kept.Group.Count));
    }

    [Fact]
    public void A_fight_takes_the_zone_of_the_same_name_on_its_own_server()
    {
        var tracker = new LiveDpsTracker();
        void On(string server, string zone)
        {
            tracker.OnLogServer(server);
            tracker.OnLogOwner("Alba");
            tracker.OnNonCombatMessage($"You have entered {zone}.");
        }

        On("north", "Plane of Fear");
        On("south", "Crushbone");
        tracker.OnLogServer("north");
        tracker.OnLogOwner("Alba");
        tracker.OnCombatEvent(new CombatEvent(T0, CombatEventKind.Damage, "Alba", "a scareling", 100, DamageKind.Melee, "slash"));
        Assert.Equal(("Plane of Fear", "north"), (tracker.Snapshot.Active.Single().Zone, tracker.Snapshot.Active.Single().Server));
    }

    [Fact]
    public void Both_servers_played_in_a_day_have_a_session_and_tells_are_marked_read_by_server()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "eqc-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string north = Path.Combine(dir, "eqlog_Alba_north.txt"), south = Path.Combine(dir, "eqlog_Alba_south.txt");
            File.WriteAllText(north, "[Wed Dec 23 10:00:00 2026] You have entered Crushbone.\r\n[Wed Dec 23 10:04:00 2026] You have slain an orc!\r\n");
            File.WriteAllText(south, "[Wed Dec 23 11:00:00 2026] You have entered Unrest.\r\n[Wed Dec 23 11:02:00 2026] You have slain a ghoul!\r\n");
            var scanner = new DayScanner();
            var now = new DateTime(2026, 12, 23, 12, 0, 0);
            scanner.Update(new[] { (north, "Alba"), (south, "Alba") }, now);
            Assert.Equal(new[] { "north", "south" }, scanner.Sessions(now).Select(s => s.Server));
            Assert.Equal(2, scanner.Week(now).Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        var inbox = new TellInbox();
        inbox.OnLine("Alba", "north", "Corwin tells you, 'hi'", DateTime.UtcNow);
        inbox.OnLine("Alba", "south", "Dessa tells you, 'hello'", DateTime.UtcNow);
        inbox.MarkAllRead("north");
        Assert.Equal("Dessa", Assert.Single(inbox.All(), t => t.IsUnanswered).From);
    }
}
