using System.Globalization;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Roster;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>v1.16.3: class history, spell eras, Research lines and the per-server merchant list.</summary>
public sealed class V1163Tests
{
    private static DateTime Utc(int y, int m, int d) => new(y, m, d, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_class_change_shows_on_later_fights_and_old_fights_keep_the_old_class()
    {
        var roster = new PlayerRoster();
        // read out of order, as a history reload does
        roster.LearnPlayer("Testplayer", "Ranger", 50, "frostreaver", Utc(2026, 12, 8));
        roster.LearnPlayer("Testplayer", "Warrior", 50, "frostreaver", Utc(2026, 11, 28));

        Assert.Equal("RNG", roster.GetClassLabel("Testplayer", "frostreaver"));
        Assert.Equal("WAR", roster.GetClassLabel("Testplayer", "frostreaver", Utc(2026, 12, 2)));
        Assert.Equal("RNG", roster.GetClassLabel("Testplayer", "frostreaver", Utc(2026, 12, 9)));
        Assert.Equal("WAR", roster.GetClassLabel("Testplayer", "frostreaver", Utc(2026, 11, 1))); // before any sighting: the earliest

        // an old guild dump read later doesn't bring the old class back
        roster.LearnFromDump(new[] { ("Testplayer", "Warrior", 50, (DateTime?)null) }, "frostreaver", Utc(2026, 11, 30));
        Assert.Equal("RNG", roster.GetClassLabel("Testplayer", "frostreaver"));
        // nor does an undated sighting
        roster.LearnPlayer("Testplayer", "Warrior", 50, "frostreaver");
        Assert.Equal("RNG", roster.GetClassLabel("Testplayer", "frostreaver"));
    }

    [Fact]
    public void Class_history_survives_saving_and_history_sightings_do_not_count_as_seen_today()
    {
        var roster = new PlayerRoster { Clock = () => new DateTime(2026, 12, 10) };
        roster.LearnFromDump(new[] { ("Testplayer", "Warrior", 50, (DateTime?)new DateTime(2026, 11, 1)) }, "frostreaver", Utc(2026, 11, 1));
        Assert.True(roster.LearnClassAt("Testplayer", "Ranger", "frostreaver", Utc(2026, 12, 5)));
        Assert.False(roster.LearnClassAt("Testplayer", "Ranger", "frostreaver", Utc(2026, 12, 6))); // already a Ranger then
        Assert.False(roster.LearnClassAt("Nobody", "Ranger", "frostreaver", Utc(2026, 12, 6))); // only players already known

        RosterSettings saved = roster.ToSettings();
        Assert.Equal(new DateTime(2026, 11, 1), saved.Players.Single().LastSeen); // not today
        var loaded = new PlayerRoster();
        loaded.Load(saved);
        Assert.Equal("WAR", loaded.GetClassLabel("Testplayer", "frostreaver", Utc(2026, 11, 20)));
        Assert.Equal("RNG", loaded.GetClassLabel("Testplayer", "frostreaver", Utc(2026, 12, 7)));
    }

    [Fact]
    public void Fight_pictures_use_the_class_at_the_fights_start()
    {
        var roster = new PlayerRoster();
        roster.LearnPlayer("Testplayer", "Warrior", 50, "frostreaver", new DateTime(2026, 11, 28, 20, 0, 0));
        roster.LearnPlayer("Testplayer", "Ranger", 50, "frostreaver", new DateTime(2026, 12, 8, 20, 0, 0));
        EncounterSnapshot Fight(DateTime start) => new EncounterSnapshot(1, "a test mob", start, start.AddMinutes(1), 60, 100, false,
            new[] { new ParticipantSnapshot("Testplayer", 100, 100, 1.7, 1.7, 10, 10, 0, 100) }) { Server = "frostreaver" };

        Assert.Equal("WAR", Fight(new DateTime(2026, 12, 1, 21, 0, 0)).WithClassesAt((n, s, t) => roster.GetClassLabel(n, s, t)).Participants[0].Class);
        Assert.Equal("RNG", Fight(new DateTime(2026, 12, 9, 21, 0, 0)).WithClassesAt((n, s, t) => roster.GetClassLabel(n, s, t)).Participants[0].Class);
    }

    [Fact]
    public void Spells_are_hidden_until_the_server_reaches_their_expansion()
    {
        // Frostreaver opened with Classic, Kunark and Velious (expansion 3)
        DateTime now = Utc(2026, 6, 15);
        var sightings = new[]
        {
            new SpellSighting("frostreaver", "Spell: Test Gate", SpellSource.Drop, Utc(2026, 6, 1)),
            new SpellSighting("testserver", "Spell: Test Nuke", SpellSource.Merchant, Utc(2026, 6, 1)), // not a TLP: no expansion
        };
        var shared = new[]
        {
            new SharedSpellEra("Spell: Test Aura", (int)SpellSource.Merchant, 9),
            new SharedSpellEra("Spell: Test Snare", (int)SpellSource.Drop, 1),
            new SharedSpellEra("Spell: Test Snare", (int)SpellSource.Research, 4),
        };

        IReadOnlyDictionary<string, SpellAvailability> map = SpellEras.Build(sightings, shared, "frostreaver", now);
        Assert.True(map["test gate"].Available);
        Assert.True(map["test gate"].SeenHere);
        Assert.Equal(3, map["test gate"].Since);
        Assert.False(map["test aura"].Available);
        Assert.Equal(9, map["test aura"].Since);
        Assert.True(map["test snare"].Available);
        Assert.Equal("Drop: Classic · Research: The Shadows of Luclin", map["test snare"].Tip);
        Assert.False(map["test nuke"].Available); // only seen on a server that isn't a TLP

        // a server that isn't a TLP has every expansion
        Assert.True(SpellEras.Build(sightings, shared, "testserver", now)["test aura"].Available);

        IReadOnlyList<SharedSpellEra> upload = SpellEras.ForUpload(sightings, "frostreaver");
        Assert.Equal(new SharedSpellEra("Spell: Test Gate", 0, 3), Assert.Single(upload));
    }

    [Fact]
    public void Research_lines_name_the_spell_made_or_tried()
    {
        var store = new SpellResearchStore();
        Assert.True(store.Note("frostreaver", "You have fashioned the items together to create something new: Spell: Color Skew.", Utc(2026, 7, 2)));
        Assert.True(store.Note("frostreaver", "You lacked the skills to fashion Spell: Test Ward.", Utc(2026, 7, 3)));
        Assert.False(store.Note("frostreaver", "You lacked the skills to fashion Cod Oil.", Utc(2026, 7, 3)));
        Assert.True(store.Note("frostreaver", "You have fashioned the items together to create something new: Spell: Color Skew.", Utc(2026, 7, 1))); // earlier
        Assert.Equal(new[] { ("Spell: Color Skew", Utc(2026, 7, 1)), ("Spell: Test Ward", Utc(2026, 7, 3)) },
            store.Sightings().OrderBy(s => s.Item).Select(s => (s.Item, s.Utc)));
    }

    [Fact]
    public void The_service_sends_this_servers_merchants_and_the_spell_eras()
    {
        SharedMobStats stats = HttpMobStatsService.Parse(
            "{\"vendors\":[{\"i\":\"Spell: Test Gate\",\"v\":\"A Test Merchant\",\"p\":50,\"n\":3}],\"here\":[],\"eras\":[{\"i\":\"Spell: Test Gate\",\"k\":1,\"x\":2}],\"updated\":5}");
        Assert.Single(stats.Vendors);
        Assert.Empty(stats.VendorsHere!);
        Assert.Equal(new SharedSpellEra("Spell: Test Gate", 1, 2), Assert.Single(stats.Eras));
        Assert.Null(HttpMobStatsService.Parse("{\"vendors\":[],\"updated\":5}").VendorsHere); // an older service

        string packed = HttpMobStatsService.Pack(new MobStatsUpload(Array.Empty<SharedKill>(), Array.Empty<SharedLevel>(), Array.Empty<SharedResist>(),
            Eras: new[] { new SharedSpellEra("Spell: Test Gate", 0, 3) }));
        Assert.Contains("\"eras\":[{\"i\":\"Spell: Test Gate\",\"k\":0,\"x\":3}]", packed, StringComparison.Ordinal);
    }

    [Fact]
    public void First_drops_give_each_scrolls_earliest_drop_per_server()
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Testzone");
        store.SetPlayerProbe(name => name == "Testchar");
        DateTime t0 = new(2026, 7, 1, 20, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 2; i++)
        {
            store.OnLine("Testchar", "frostreaver", "You have slain a test bat!", t0.AddMinutes(i * 10));
            store.OnLine("Testchar", "frostreaver", "--You have looted a Spell: Test Gate from a test bat's corpse.--", t0.AddMinutes(i * 10).AddSeconds(5));
        }

        store.ResolveExpired(t0.AddHours(1));
        (string server, string item, DateTime first) = Assert.Single(store.FirstDrops(SpellEras.IsScroll));
        Assert.Equal(("frostreaver", "Spell: Test Gate"), (server, item));
        Assert.Equal(t0.AddSeconds(5), first);
    }
}
