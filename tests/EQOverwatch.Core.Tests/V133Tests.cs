using System.IO.Compression;
using EQOverwatch.Core.Characters;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V133Tests
{
    [Fact]
    public void The_phone_link_keeps_the_server_and_key_after_the_hash()
    {
        Assert.Equal("https://eqo-drops.eqoverwatch.workers.dev/items", PhoneItems.Link(null, null));
        Assert.Equal("https://eqo-drops.eqoverwatch.workers.dev/items#s=frostreaver", PhoneItems.Link("Frostreaver", null));
        Assert.Equal("https://x.test/items#s=teek&k=abc", PhoneItems.Link("teek", "abc", "https://x.test"));
        string key = PhoneItems.NewKey();
        Assert.Matches("^[A-Za-z0-9_-]{32}$", key);
        Assert.NotEqual(key, PhoneItems.NewKey());
    }

    [Fact]
    public void Every_item_is_listed_with_its_server_and_packed_for_the_phone()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-phone-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "Porter_teek-Inventory.txt");
            File.WriteAllLines(path, new[] { "Location\tName\tID\tCount\tSlots", "General1\tRusty Dagger\t1\t1\t0", "Bank3\tBone Chips\t2\t20\t0" });
            var store = new CharacterDataStore();
            Assert.True(store.Import(path, string.Empty));

            IReadOnlyList<(string Server, ItemHit Hit)> items = CharacterPlanner.AllItems(store.All(), store.SharedBanks());
            Assert.Equal(new[] { "Rusty Dagger", "Bone Chips" }, items.Select(i => i.Hit.Item));
            Assert.All(items, i => Assert.Equal("teek", i.Server, ignoreCase: true));

            string json = PhoneItems.Json(items);
            Assert.Contains("[\"teek\",\"Porter\",", json, StringComparison.Ordinal);
            Assert.Contains("\"Bone Chips\",20]", json, StringComparison.Ordinal);
            using var reader = new StreamReader(new GZipStream(new MemoryStream(PhoneItems.Gzip(json)), CompressionMode.Decompress));
            Assert.Equal(json, reader.ReadToEnd());
            Assert.Equal(PhoneItems.Fingerprint(json), PhoneItems.Fingerprint(json));
            Assert.NotEqual(PhoneItems.Fingerprint(json), PhoneItems.Fingerprint(json + " "));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
