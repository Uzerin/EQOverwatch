using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class ClassRankingTests
{
    private static EncounterSnapshot Fight(double seconds = 300, bool killed = true)
    {
        var start = new DateTime(2026, 11, 23, 21, 0, 0);
        ParticipantSnapshot P(string name, long damage, string cls) =>
            new(name, damage, 0, damage / seconds, damage / seconds, 100, 10, 0, 1.0, Class: cls);
        var players = new[] { P("Tankie", 300_000, "WAR"), P("Healbot", 20_000, "CLR"), P("Stabby", 600_000, "ROG"), P("Fido", 50_000, "Pet") };
        return new EncounterSnapshot(1, "Aten Ha Ra", start, start.AddSeconds(seconds), seconds, 2_400_000, false, players, Killed: killed) { Server = "frostreaver" };
    }

    [Fact]
    public void Only_your_own_characters_are_sent_for_a_kill_of_the_servers_newest_expansion()
    {
        IReadOnlyList<RankingKill> kills = ClassRankingRules.Build(Fight(), new[] { "Tankie", "Healbot", "Fido" }, "Vex Thal", expansion: 4, newest: 4);

        Assert.Equal(new[] { "Tankie", "Healbot" }, kills.Select(k => k.Name)); // Stabby isn't yours, Fido is a pet
        RankingKill tank = kills[0];
        Assert.Equal(("WAR", "Aten Ha Ra", "Vex Thal", 4, 300.0, 300_000L, 2_400_000L), (tank.Class, tank.Mob, tank.Zone, tank.Expansion, tank.Seconds, tank.Damage, tank.Seen));
    }

    [Theory]
    [InlineData(4, 5, 300, true)] // Aten Ha Ra after Planes of Power opened
    [InlineData(null, 4, 300, true)] // zone not known
    [InlineData(4, 4, 45, true)] // too short
    [InlineData(4, 4, 300, false)] // not killed
    public void Nothing_is_sent_for_an_older_expansion_an_unknown_zone_a_short_fight_or_a_wipe(int? expansion, int newest, double seconds, bool killed)
    {
        Assert.Empty(ClassRankingRules.Build(Fight(seconds, killed), new[] { "Tankie" }, "Vex Thal", expansion, newest));
    }

    [Fact]
    public void The_ranking_is_read_with_each_class_and_its_rows()
    {
        RankingBoard board = HttpClassRankingService.Parse(
            "{\"x\":4,\"expansions\":[3,4],\"classes\":[{\"c\":\"ROG\",\"players\":2,\"rows\":[{\"n\":\"Stabby\",\"s\":97.5,\"o\":1500,\"k\":3," +
            "\"b\":{\"m\":\"Aten Ha Ra\",\"d\":1912.4,\"v\":1},\"v\":1,\"me\":1,\"rs\":1,\"rf\":2},{\"n\":\"Other\",\"s\":null,\"o\":900,\"k\":1,\"b\":{\"m\":\"Seru\",\"d\":2000,\"v\":0},\"v\":0,\"me\":0,\"rf\":1}]}],\"updated\":5}");

        Assert.Equal(4, board.Expansion);
        Assert.Equal(new[] { 3, 4 }, board.Expansions);
        RankingClass rog = Assert.Single(board.Classes);
        Assert.Equal(("ROG", 2), (rog.Class, rog.Players));
        Assert.Equal(new RankingPlayer("Stabby", 97.5, 1500, 3, new RankingBestFight("Aten Ha Ra", 1912.4, 1), 1, 1, 1, 2), rog.Rows[0]);
        Assert.Null(rog.Rows[1].Score);
        Assert.Equal(0, rog.Rows[1].ScoreRank);
    }

    [Fact]
    public void The_all_servers_ranking_carries_each_players_server_and_a_summary_per_class()
    {
        RankingBoard board = HttpClassRankingService.Parse(
            "{\"x\":3,\"expansions\":[3],\"classes\":[{\"c\":\"WAR\",\"players\":12,\"rows\":[{\"n\":\"Borvik\",\"s\":98.2,\"o\":412,\"k\":3," +
            "\"b\":{\"m\":\"Lord Bob\",\"d\":530,\"v\":1},\"v\":1,\"me\":0,\"rs\":1,\"rf\":1,\"sv\":\"oakwynd\"}]," +
            "\"servers\":[{\"sv\":\"oakwynd\",\"p\":6,\"a\":96.4},{\"sv\":\"\",\"p\":5,\"a\":1}]}],\"updated\":5}");

        RankingClass war = Assert.Single(board.Classes);
        Assert.Equal("oakwynd", war.Rows[0].Server);
        Assert.Equal(new[] { new RankingServerSummary("oakwynd", 6, 96.4) }, war.Servers);
        Assert.Equal("all", ClassRankingRules.AllServers);
    }

    [Fact]
    public void The_upload_holds_the_format_and_short_field_names()
    {
        string json = HttpClassRankingService.Pack(new[] { new RankingKill("Tankie", "WAR", "Aten Ha Ra", "Vex Thal", 4, 1_800_000_000, 300, 300_000, 2_400_000) });
        Assert.Contains("\"format\":\"EQOverwatchRanking\"", json, StringComparison.Ordinal);
        Assert.Contains("\"n\":\"Tankie\",\"c\":\"WAR\",\"m\":\"Aten Ha Ra\",\"z\":\"Vex Thal\",\"x\":4,\"s\":1800000000,\"l\":300,\"d\":300000,\"w\":2400000", json, StringComparison.Ordinal);
    }
}
