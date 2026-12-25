using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Experience;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.32.2: one drop table with separate rates for special loot servers, and weak mobs kept apart in the bonus experience check.</summary>
public sealed class V1322Tests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 21, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("vaniki", LootKind.Doubled)]
    [InlineData("oakwynd", LootKind.Bonus)]
    [InlineData("fangbreaker", LootKind.Bonus)]
    [InlineData("lethar", LootKind.Bonus)]
    [InlineData("Frostreaver", LootKind.Random)]
    [InlineData("mischief", LootKind.Random)]
    [InlineData("teek", LootKind.Random)]
    [InlineData("tormax", LootKind.Normal)]
    [InlineData("firiona", LootKind.Normal)]
    [InlineData("test", LootKind.Unsupported)]
    [InlineData(null, LootKind.Unsupported)]
    public void Each_server_joins_the_shared_table_in_its_own_way(string? server, LootKind kind) => Assert.Equal(kind, DropServers.Kind(server));

    [Fact]
    public void The_shared_table_counts_double_drops_as_single_and_keeps_special_rates_apart()
    {
        var store = new DropStore();
        store.ImportMerged("tormax", 100, 1, Merged(100, ("Pelt", 10)));
        store.ImportMerged("vaniki", 100, 1, Merged(100, ("Pelt", 41), ("Fang", 4)));
        store.ImportMerged("oakwynd", 100, 1, Merged(50, ("Pelt", 50), ("Claw", 5)));
        store.ImportMerged("teek", 100, 1, Merged(500, ("Pelt", 500), ("Sword", 100)));
        string[] servers = { "tormax", "vaniki", "oakwynd", "teek" };

        DropMobRow normal = Assert.Single(store.SharedTable(null, servers, DropScope.Everyone));
        Assert.Equal(200, normal.Kills); // Tormax and Vaniki
        Assert.Equal(new[] { "Pelt", "Fang", "Claw" }, normal.Items.Select(i => i.Item)); // nothing from the random loot server
        Assert.Equal((10 + 20.5) / 200, normal.Items[0].NormalRate!.Value, 9);
        Assert.Equal(2.0 / 200, normal.Items[1].NormalRate!.Value, 9);
        Assert.Equal((0, null), (normal.Items[2].Drops, normal.Items[2].NormalRate)); // only the loot bonus server has seen it

        DropMobRow oakwynd = Assert.Single(store.SharedTable("oakwynd", servers, DropScope.Everyone));
        Assert.Equal(50, oakwynd.Kills);
        Assert.Equal(new[] { ("Pelt", 50), ("Claw", 5), ("Fang", 0) }, oakwynd.Items.Select(i => (i.Item, i.Drops)));
        Assert.Equal(30.5 / 200, oakwynd.Items[0].NormalRate!.Value, 9);

        DropMobRow vaniki = Assert.Single(store.SharedTable("vaniki", servers, DropScope.Everyone));
        Assert.Equal((100, 41), (vaniki.Kills, vaniki.Items[0].Drops)); // its own count stays doubled
    }

    [Fact]
    public void One_kill_of_a_normal_mob_whose_name_is_usually_weak_is_no_bonus()
    {
        // The real case: seven weak gray wolves, then a normal one, logged by three characters.
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 79);
        var detector = new BonusXpDetector();
        var ratios = new List<double>();
        store.LiveKill += (ratio, usual, time) =>
        {
            ratios.Add(ratio);
            detector.Observe(ratio, usual, time);
        };
        string[] box = { "Alba", "Brannoc", "Corvin" };
        for (int i = 0; i < 7; i++)
        {
            Kill(store, box, T0.AddMinutes(i), weak: true, 0.070);
        }

        Kill(store, box, T0.AddMinutes(8), weak: false, 0.173);
        Assert.False(detector.Active);
        Assert.Equal(6, ratios.Count); // each weak kill after the first, once for the whole group
        Assert.All(ratios, r => Assert.Equal(1.0, r, 6));

        Kill(store, box, T0.AddMinutes(9), weak: null, 0.173); // nobody looked at it: it could be either
        Assert.Equal(6, ratios.Count);
        Kill(store, box, T0.AddMinutes(10), weak: false, 0.173);
        Assert.Equal(1.0, ratios[^1], 6); // against the normal one
        Assert.Equal(7, ratios.Count);

        // A real bonus still shows, from four different kills.
        for (int i = 0; i < 4; i++)
        {
            Assert.False(detector.Active);
            Kill(store, box, T0.AddMinutes(11 + i), weak: true, 0.140);
        }

        Assert.True(detector.Boost > 1.4);
        Assert.True(detector.Active);
    }

    [Fact]
    public void Weak_and_normal_usuals_are_saved_and_mobs_known_to_be_weak_start_over()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqo-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new MobExperienceStore();
        store.SetStoragePath(path);
        store.SetLevelProvider((_, _) => 79);
        store.LiveKill += (_, _, _) => { };
        Kill(store, new[] { "Alba" }, T0, weak: true, 0.070);
        store.Flush();

        var again = new MobExperienceStore();
        again.SetStoragePath(path);
        again.SetLevelProvider((_, _) => 79);
        again.SetWeakProbe(mob => mob == "a gray wolf");
        var ratios = new List<double>();
        again.LiveKill += (ratio, _, _) => ratios.Add(ratio);
        Kill(again, new[] { "Alba" }, T0.AddMinutes(20), weak: null, 0.173);
        Kill(again, new[] { "Alba" }, T0.AddMinutes(21), weak: false, 0.173);
        Assert.Empty(ratios); // the old row mixes both kinds, and no normal one is known yet
        Kill(again, new[] { "Alba" }, T0.AddMinutes(22), weak: true, 0.070);
        Assert.Equal(1.0, Assert.Single(ratios), 6);
        Assert.Equal(4, Assert.Single(again.Rows("Alba", "vaniki")).Kills); // the experience table still counts every kill
        File.Delete(path);
    }

    private static void Kill(MobExperienceStore store, string[] box, DateTime t, bool? weak, double percent)
    {
        if (weak is { } kind)
        {
            store.OnLine(box[0], "vaniki", "A gray wolf glares at you threateningly -- looks kind of dangerous. (Lvl: 74)", t.AddSeconds(-20));
            store.OnLine(box[0], "vaniki", kind ? "This creature looks relatively weak." : "You begin casting Taunt.", t.AddSeconds(-20));
        }

        for (int i = 0; i < box.Length; i++)
        {
            DateTime at = t.AddMilliseconds(i * 400);
            store.OnLine(box[i], "vaniki", $"You gain party experience! ({percent.ToString("0.000", CultureInfo.InvariantCulture)}%)", at);
            store.OnLine(box[i], "vaniki", i == 0 ? "You have slain a gray wolf!" : $"A gray wolf has been slain by {box[0]}!", at);
            store.OnLine(box[i], "vaniki", "You are thirsty.", t.AddSeconds(20));
        }
    }

    private static byte[] Merged(int kills, params (string Item, int Drops)[] items)
    {
        var file = new DropStore.MergedFile
        {
            Format = "EQOverwatchDropsMerged", Version = 1, Updated = 100, Players = 1, Zones = { "Crescent Reach" }, Mobs = { "a young puma" },
            Kills = { new long[] { 0, 0, kills } },
        };
        foreach ((string item, int drops) in items)
        {
            file.Drops.Add(new long[] { 0, 0, file.Items.Count, drops });
            file.Items.Add(item);
        }

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, file);
        }

        return output.ToArray();
    }
}
