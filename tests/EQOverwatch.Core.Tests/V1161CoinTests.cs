using System.IO.Compression;
using System.Text.Json;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>v1.16.1: each mob's average coin, from kills whose coin was not split.</summary>
public sealed class V1161CoinTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqcoin-" + Guid.NewGuid().ToString("N"));

    public V1161CoinTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static DropStore Store()
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Testzone");
        store.SetPlayerProbe(name => name is "Testchar" or "Otherchar");
        return store;
    }

    private static void Line(DropStore store, string message, int second) => store.OnLine("Testchar", "testserver", message, T0.AddSeconds(second));

    private static void Kill(DropStore store, string mob, int second, string copper)
    {
        Line(store, $"You receive {copper} from the corpse (with a bonus).", second); // the game writes the coin first
        Line(store, $"You have slain {mob}!", second);
        Line(store, "--You have looted a Bat Wing from " + mob + "'s corpse.--", second + 1);
    }

    [Fact]
    public void Unsplit_coin_goes_to_the_kill_line_after_it()
    {
        DropStore store = Store();
        Kill(store, "a test bat", 0, "1 platinum and 1 gold");
        Kill(store, "a test bat", 60, "3 gold");
        store.ResolveExpired(T0.AddSeconds(120));

        CoinStats coin = store.Table("testserver", true).Single().Coin!;
        Assert.Equal(2, coin.Kills);
        Assert.Equal(1400, coin.Total);
        Assert.Equal(700, coin.Average);
        Assert.Equal(300, coin.Lowest);
        Assert.Equal(1100, coin.Highest);
    }

    [Fact]
    public void Split_coin_is_not_counted()
    {
        DropStore store = Store();
        Line(store, "You receive 5 gold as your split.", 0);
        Line(store, "You have slain a test bat!", 0);
        Line(store, "--You have looted a Bat Wing from a test bat's corpse.--", 1);
        store.ResolveExpired(T0.AddSeconds(60));

        Assert.Null(store.Table("testserver", true).Single().Coin);
    }

    [Fact]
    public void Coin_after_its_kill_line_counts_and_unknown_coin_does_not()
    {
        DropStore store = Store();
        Line(store, "A test rat was slain by Otherchar!", 0);
        Line(store, "You receive 4 silver from the corpse.", 1);
        Line(store, "You receive 9 platinum from the corpse.", 40); // no kill near it
        Line(store, "--You have looted a Rat Ear from a test rat's corpse.--", 50);
        store.ResolveExpired(T0.AddSeconds(100));

        CoinStats coin = store.Table("testserver", true).Single().Coin!;
        Assert.Equal(1, coin.Kills);
        Assert.Equal(40, coin.Total);
    }

    [Fact]
    public void Coin_is_saved_exported_and_shared()
    {
        string path = Path.Combine(_dir, "drops.json");
        DropStore store = Store();
        store.SetStoragePath(path);
        Kill(store, "a test bat", 0, "2 gold");
        store.Flush();

        var reloaded = new DropStore();
        reloaded.SetStoragePath(path);
        Assert.Equal(200, reloaded.Table("testserver", true).Single().Coin!.Total);

        SharedDropsUpload upload = store.ExportShared("testserver")!;
        using var input = new GZipStream(new MemoryStream(upload.Gzip), CompressionMode.Decompress);
        DropStore.DropFile file = JsonSerializer.Deserialize<DropStore.DropFile>(input)!;
        Assert.Equal(200, Assert.Single(file.Coin)[3]);

        DropStore other = Store();
        other.ImportShared("someone", "testserver", 1, upload.Gzip);
        Assert.Equal(200, other.Table("testserver", DropScope.Everyone).Single().Coin!.Total);
    }

    [Fact]
    public void Merged_coin_adds_to_the_table()
    {
        var merged = new DropStore.MergedFile
        {
            Format = "EQOverwatchDropsMerged", Version = 1, Server = "testserver", Updated = 100, Players = 2,
            Zones = { "Testzone" }, Mobs = { "a test bat" }, Items = { "Bat Wing" },
            Kills = { new long[] { 0, 0, 10, 100 } }, Drops = { new long[] { 0, 0, 0, 4, 100 } },
            Coin = { new long[] { 0, 0, 3, 900, 100, 500 } },
        };
        using var buffer = new MemoryStream();
        using (var gz = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(gz, merged);
        }

        DropStore store = Store();
        store.ImportMerged("testserver", 100, 2, buffer.ToArray());
        CoinStats coin = store.Table("testserver", DropScope.Everyone).Single().Coin!;
        Assert.Equal(3, coin.Kills);
        Assert.Equal(300, coin.Average);
        Assert.Equal(500, coin.Highest);
    }
}
