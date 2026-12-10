using System.Globalization;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1146Tests
{
    private static readonly DateTime Night = new(2026, 12, 9, 19, 0, 0);

    private static BossFight Kill(string zone, string server, int minute, double seconds, long damage) =>
        new("a frenzied gorilla", Night.AddMinutes(minute), seconds, damage, 5, 0, true, null, server, zone);

    [Fact]
    public void Hit_points_are_worked_out_per_zone_so_two_mobs_with_one_name_do_not_mix()
    {
        // A weak gorilla in one zone (two kills on one server) and a strong one in another (nine kills, 13 to 28 seconds each)
        var fights = new List<BossFight>
        {
            Kill("The Emerald Jungle", "frostreaver", 0, 210, 1557),
            Kill("The Emerald Jungle", "frostreaver", 5, 11, 972),
        };
        long[] damage = { 64268, 60761, 65382, 59138, 65402, 65402, 65387, 65387, 65237 };
        double[] seconds = { 28, 17, 17, 13, 20, 18, 18, 15, 19 };
        for (int i = 0; i < damage.Length; i++)
        {
            fights.Add(Kill("The Jewel of Atiiki", "vaniki", 60 + i, seconds[i], damage[i]));
        }

        MobRegen atiiki = MobRegenEstimator.EstimateInZone(fights, "a frenzied gorilla", "the jewel of atiiki")!;
        Assert.False(atiiki.RegenKnown); // every kill took about as long, so only the hit points are known
        Assert.InRange(atiiki.HitPoints, 64_000, 66_000);
        Assert.StartsWith("HP ~65", atiiki.Describe(), StringComparison.Ordinal);
        Assert.DoesNotContain("Regen", atiiki.Describe(), StringComparison.Ordinal);

        Assert.Null(MobRegenEstimator.EstimateInZone(fights, "a frenzied gorilla", "The Emerald Jungle")); // two kills are too few
    }

    [Fact]
    public void Kills_of_different_lengths_still_give_regen_and_hit_points()
    {
        var fights = new List<BossFight>();
        for (int i = 0; i < 6; i++)
        {
            double seconds = 20 + (i * 15);
            fights.Add(Kill("The Jewel of Atiiki", "vaniki", i, seconds, (long)(65000 + (40 * seconds))));
        }

        MobRegen regen = MobRegenEstimator.EstimateInZone(fights, "a frenzied gorilla", "The Jewel of Atiiki")!;
        Assert.True(regen.RegenKnown);
        Assert.Equal(40, regen.RegenPerSecond, 3);
        Assert.Equal(65000, regen.HitPoints);
    }

    [Fact]
    public void A_zone_timeline_tells_the_zone_at_any_time()
    {
        var timeline = new ZoneTimeline();
        timeline.Add(Night, "The Jewel of Atiiki");
        timeline.Add(Night.AddHours(2), "The Plane of Knowledge");

        Assert.Null(timeline.ZoneAt(Night.AddMinutes(-1)));
        Assert.Equal("The Jewel of Atiiki", timeline.ZoneAt(Night));
        Assert.Equal("The Jewel of Atiiki", timeline.ZoneAt(Night.AddMinutes(90)));
        Assert.Equal("The Plane of Knowledge", timeline.ZoneAt(Night.AddHours(3)));
        Assert.Null(timeline.ZoneAt(Night.AddHours(20), FightZoneScanner.MaxAge)); // logged off long ago
    }

    [Fact]
    public void Logs_are_read_for_their_zone_lines()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, new[]
            {
                "[Wed Dec 09 18:59:00 2026] You have entered The Jewel of Atiiki.",
                "[Wed Dec 09 19:00:01 2026] You have entered an area where levitation effects do not function.",
                "[Wed Dec 09 19:00:05 2026] Ream tells the group, 'You have entered The Bazaar.'",
                "[Wed Dec 09 19:01:00 2026] You pierce a frenzied gorilla for 176 points of damage.",
                "[Wed Dec 09 21:00:00 2026] You have entered The Plane of Knowledge.",
            });

            ZoneTimeline timeline = FightZoneScanner.Read(path);
            Assert.Equal(2, timeline.Count);
            Assert.Equal("The Jewel of Atiiki", timeline.ZoneAt(new DateTime(2026, 12, 9, 19, 13, 0)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_fight_from_every_log_combined_takes_the_zone_its_characters_agree_on()
    {
        var fight = new BossFight("a frenzied gorilla", Night.AddMinutes(10), 18, 65000, 5, 0, true, null, "vaniki");
        ZoneTimeline In(string zone)
        {
            var t = new ZoneTimeline();
            t.Add(Night, zone);
            return t;
        }

        var agree = new Dictionary<(string, string), ZoneTimeline>
        {
            [("Ream", "vaniki")] = In("The Jewel of Atiiki"),
            [("Oodles", "vaniki")] = In("The Jewel of Atiiki"),
            [("Trader", "frostreaver")] = In("The Bazaar"), // another server
        };
        Assert.Equal("The Jewel of Atiiki", FightZoneScanner.ZoneOf(fight, agree));

        var parked = new Dictionary<(string, string), ZoneTimeline>(agree) { [("Seller", "vaniki")] = In("The Bazaar") };
        Assert.Null(FightZoneScanner.ZoneOf(fight, parked)); // one character elsewhere and nothing to settle it
        Assert.Equal("The Jewel of Atiiki", FightZoneScanner.ZoneOf(fight, parked,
            (mob, zone) => zone == "The Jewel of Atiiki")); // the mob is known there only

        var own = fight with { Character = "Seller" };
        Assert.Equal("The Bazaar", FightZoneScanner.ZoneOf(own, parked)); // a character's own log decides its own fights
    }

    [Fact]
    public void Saved_fights_keep_their_zone_and_fights_without_one_can_be_filled_in()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1146-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new BossHistoryStore();
            store.SetStoragePath(Path.Combine(dir, "bosshistory.json"));
            var snapshot = new EncounterSnapshot(1, "a frenzied gorilla", Night, Night.AddSeconds(18), 18, 65000, false,
                Array.Empty<ParticipantSnapshot>(), Killed: true) { Zone = "The Jewel of Atiiki", Server = "vaniki" };
            store.Record(new[] { snapshot });
            Assert.Equal("The Jewel of Atiiki", store.Fights().Single().Zone);

            store.Record(new[] { snapshot with { Zone = string.Empty } }); // read again without its zone
            Assert.Equal("The Jewel of Atiiki", store.Fights().Single().Zone);

            store.Record(new[] { snapshot with { TargetName = "an elder whirlwind", Zone = string.Empty } });
            int filled = store.FillZones(f => f.Boss == "an elder whirlwind" ? "Arcstone, Isle of Spirits" : null);
            Assert.Equal(1, filled);

            var reopened = new BossHistoryStore();
            reopened.SetStoragePath(Path.Combine(dir, "bosshistory.json"));
            Assert.Equal("Arcstone, Isle of Spirits", reopened.Fights().Single(f => f.Boss == "an elder whirlwind").Zone);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Shared_hit_points_are_per_zone_and_kills_are_sent_with_their_zone()
    {
        SharedMobStats stats = HttpMobStatsService.Parse(
            "{\"regen\":[{\"m\":\"a frenzied gorilla\",\"r\":0,\"hp\":1421,\"k\":3}," +
            "{\"m\":\"a frenzied gorilla\",\"r\":0,\"hp\":65300,\"k\":9,\"z\":\"The Jewel of Atiiki\",\"rk\":false}]," +
            "\"levels\":[],\"resists\":[],\"best\":[],\"updated\":1795000000}");

        MobRegen atiiki = stats.Regen("a frenzied gorilla", "the jewel of atiiki")!;
        Assert.Equal(65300, atiiki.HitPoints);
        Assert.False(atiiki.RegenKnown);
        Assert.Equal(1421, stats.Regen("a frenzied gorilla")!.HitPoints); // kills shared without a zone
        Assert.Null(stats.Regen("a frenzied gorilla", "The Emerald Jungle"));
        Assert.Equal(new[] { "The Jewel of Atiiki" }, stats.ZonesOf("a frenzied gorilla"));

        string body = HttpMobStatsService.Pack(new MobStatsUpload(
            new[]
            {
                new SharedKill("a frenzied gorilla", 18, 65000, 5, 1_795_000_000, "The Jewel of Atiiki"),
                new SharedKill("an orc pawn", 12, 300, 1, 1_795_000_100),
            },
            Array.Empty<SharedLevel>(), Array.Empty<SharedResist>()));
        Assert.Contains("\"z\":\"The Jewel of Atiiki\"", body, StringComparison.Ordinal);
        Assert.Equal(1, body.Split("\"z\":").Length - 1); // a kill with no zone sends none
        _ = CultureInfo.InvariantCulture;
    }
}
