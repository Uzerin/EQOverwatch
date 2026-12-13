using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class Release79Tests
{
    private static readonly DateTime T0 = new(2026, 11, 20, 21, 0, 0);

    // Made-up player names (no real players in fixtures).
    private static readonly string[] Names =
    {
        "Aldren", "Brisa", "Corvan", "Dellis", "Evara", "Fendal", "Garith", "Halvi", "Istra", "Jorund", "Kessa", "Lorne", "Maelis", "Norvik",
    };

    private static EncounterSnapshot Fight(string mob, int dealers, int tanks = 0, int healers = 0, long damage = 1_000_000, bool killed = true)
    {
        var participants = Names.Take(dealers).Select(n => new ParticipantSnapshot(n, damage / Math.Max(1, dealers), 0, 100, 100, 0, 0, 0, 0, Class: "WAR")).ToList();
        var taken = Names.Skip(dealers).Take(tanks).Select(n => new DamageTakenSnapshot(n, 5000, 0, 10, 900)).ToList();
        var heals = Names.Skip(dealers + tanks).Take(healers).Select(n => new HealingSnapshot(n, 8000, 0, 0, 10, 1200, 40, "Complete Heal")).ToList();
        return new EncounterSnapshot(1, mob, T0, T0.AddMinutes(5), 300, damage, false, participants, taken, Healing: heals, Killed: killed);
    }

    [Fact]
    public void A_fight_counts_with_more_than_12_players_on_a_named_boss_far_above_the_trash_before_it()
    {
        Assert.True(ServerFirstRules.Qualifies(Fight("Lord Vyemm", 10, 2, 1), Array.Empty<long>())); // 13 players, no trash before it
        Assert.False(ServerFirstRules.Qualifies(Fight("Lord Vyemm", 10, 1, 1), Array.Empty<long>())); // 12 players: not more than 12
        Assert.False(ServerFirstRules.Qualifies(Fight("a frost giant", 14), Array.Empty<long>()));       // trash name
        Assert.False(ServerFirstRules.Qualifies(Fight("an ice giant", 14), Array.Empty<long>()));
        Assert.True(ServerFirstRules.Qualifies(Fight("Lord Vyemm", 14, damage: 500_000), new long[] { 40_000, 50_000, 60_000 }));  // 10x the median trash
        Assert.False(ServerFirstRules.Qualifies(Fight("Lord Vyemm", 14, damage: 200_000), new long[] { 40_000, 50_000, 60_000 })); // 4x: still trash-sized
        Assert.False(ServerFirstRules.Qualifies(Fight("Lord Vyemm", 14) with { IsActive = true }, Array.Empty<long>()));
    }

    [Fact]
    public void A_known_raid_boss_counts_even_right_after_a_bigger_boss_kill()
    {
        long[] earlier = { 2_224_487 }; // another boss killed shortly before
        Assert.False(ServerFirstRules.Qualifies(Fight("Aten Ha Ra", 14, damage: 2_763_545), earlier));
        Assert.True(ServerFirstRules.Qualifies(Fight("Aten Ha Ra", 14, damage: 2_763_545), earlier, knownBoss: true));
        Assert.False(ServerFirstRules.Qualifies(Fight("Aten Ha Ra", 10, 1, 1), earlier, knownBoss: true)); // still more than 12 players
        Assert.False(ServerFirstRules.Qualifies(Fight("a frost giant", 14), earlier, knownBoss: true));
    }

    [Fact]
    public void The_shared_fight_has_every_player_with_guild_and_reads_back_as_a_picture()
    {
        EncounterSnapshot fight = Fight("Lord Vyemm", 10, 2, 2);
        FirstFight shared = ServerFirstRules.Build(fight, name => name is "Aldren" or "Brisa" ? "Iron Oath" : name == "Corvan" ? "Night Watch" : string.Empty);
        Assert.Equal(14, shared.Players.Count);
        Assert.Equal(("Lord Vyemm", true, 300.0), (shared.Mob, shared.Killed, shared.Seconds));
        Assert.Equal("Iron Oath", shared.Guild);
        FirstPlayer tank = shared.Players.Single(p => p.Name == "Kessa");
        Assert.Equal((0L, 5000L), (tank.Damage, tank.Taken));
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(T0, DateTimeKind.Local)).ToUnixTimeSeconds(), shared.Start);

        EncounterSnapshot back = ServerFirstRules.ToSnapshot(shared);
        Assert.Equal(10, back.Participants.Count);
        Assert.Equal(2, back.HealingRows.Count);
        Assert.Equal(2, back.TakenRows.Count);
        Assert.Equal(T0, back.StartTime);

        string json = HttpServerFirstService.Pack(new[] { shared });
        Assert.Contains("\"n\":\"Aldren\"", json);
        Assert.Contains("\"g\":\"Iron Oath\"", json);
    }

    [Fact]
    public void Guilds_come_from_who_lines_per_server()
    {
        var book = new GuildBook();
        book.OnLine("Ream", "frostreaver", "[60 Warlord (Warrior)] Brisa (Ogre) <Iron Oath> ZONE: The Bazaar (bazaar)", DateTime.UtcNow);
        book.OnLine("Ream", "frostreaver", "[60 Oracle (Shaman)] Corvan (Barbarian)  ZONE: The Bazaar (bazaar)", DateTime.UtcNow); // no guild
        book.OnLine("Ream", "vaniki", "[ANONYMOUS] Brisa  <Other Guild>", DateTime.UtcNow);
        Assert.Equal("Iron Oath", book.Get("Brisa", "frostreaver"));
        Assert.Equal("Other Guild", book.Get("Brisa", "Vaniki"));
        Assert.Equal(string.Empty, book.Get("Corvan", "frostreaver"));
    }

    [Fact]
    public void Benchmarks_rank_a_player_against_their_class_and_parse_from_the_service()
    {
        var bench = new ClassBenchmark("Lord Vyemm", "WAR", 8, new double[] { 100, 200, 300, 400, 500, 600, 700, 800, 900 }, 0, 50);
        Assert.Equal("Top 10% WAR", bench.Badge(950));
        Assert.Equal("Top 25% WAR", bench.Badge(750));
        Assert.Equal("Top 50% WAR", bench.Badge(520));
        Assert.Equal(string.Empty, bench.Badge(150));

        ServerFirsts firsts = HttpServerFirstService.Parse(
            "{\"firsts\":[{\"mob\":\"Lord Vyemm\",\"first\":1795000000,\"verified\":true,\"witnesses\":3,\"mine\":false," +
            "\"fight\":{\"m\":\"Lord Vyemm\",\"s\":1795000000,\"l\":300,\"k\":true,\"p\":[{\"n\":\"Brisa\",\"g\":\"Iron Oath\",\"c\":\"WAR\",\"d\":90000,\"h\":0,\"t\":4000,\"x\":0}]}}," +
            "{\"mob\":\"Aary\",\"first\":0,\"verified\":false,\"witnesses\":0,\"mine\":false,\"fight\":null}]," +
            "\"benchmarks\":[{\"mob\":\"Lord Vyemm\",\"class\":\"WAR\",\"fights\":6,\"dps\":[1,2,3,4,5,6,7,8,9],\"hps\":0,\"taken\":12}],\"updated\":1795000100}");
        ServerFirstEntry vyemm = firsts.Find("lord vyemm")!;
        Assert.Equal((true, 3, "Iron Oath", false), (vyemm.Verified, vyemm.Witnesses, vyemm.Fight!.Guild, vyemm.IsOpen));
        Assert.True(firsts.Find("Aary")!.IsOpen);
        Assert.Equal(6, firsts.Benchmark("Lord Vyemm", "war")!.Fights);
    }

    [Fact]
    public void The_ten_best_fights_of_a_class_on_a_boss_show_their_rank()
    {
        double[] top = { 2000, 1900, 1800, 1700, 1600, 1500, 1400, 1300, 1200, 1100 };
        var bench = new ClassBenchmark("Lord Vyemm", "WAR", 30, new double[] { 100, 200, 300, 400, 500, 600, 700, 800, 900 }, 0, 50, top);
        Assert.Equal("#1 WAR", bench.Badge(2100));
        Assert.Equal("#1 WAR", bench.Badge(2000.04)); // the fight itself, rounded to 0.1 by the service
        Assert.Equal("#3 WAR", bench.Badge(1850));
        Assert.Equal("#10 WAR", bench.Badge(1100));
        Assert.Equal("Top 10% WAR", bench.Badge(1050));

        var few = bench with { TopDps = new double[] { 900, 600 } };
        Assert.Equal("#3 WAR", few.Badge(150)); // fewer than 10 fights: every one has a place

        ServerFirsts firsts = HttpServerFirstService.Parse(
            "{\"firsts\":[],\"benchmarks\":[{\"mob\":\"Lord Vyemm\",\"class\":\"WAR\",\"fights\":6,\"dps\":[1,2,3,4,5,6,7,8,9],\"top\":[50,40],\"hps\":0,\"taken\":12}],\"updated\":1}");
        Assert.Equal(new double[] { 50, 40 }, firsts.Benchmark("Lord Vyemm", "WAR")!.TopDps);
        Assert.Equal("#2 WAR", firsts.Benchmark("Lord Vyemm", "WAR")!.Badge(45));
    }
}
