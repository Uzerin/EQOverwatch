using EQOverwatch.Core.History;
using EQOverwatch.Core.Vendors;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1147Tests
{
    [Fact]
    public void Purchase_lines_give_the_item_merchant_and_price_of_one()
    {
        Assert.True(VendorPriceStore.TryParse("You purchased 1 Spell: Gate from Wellin Brookleap for  5 silver 3 copper.", out string item, out string vendor, out long copper));
        Assert.Equal(("Spell: Gate", "Wellin Brookleap", 53L), (item, vendor, copper));

        Assert.True(VendorPriceStore.TryParse("You purchased 1 Tome of Trueshot Discipline from Entock Malso for  89 platinum 6 gold 9 silver 5 copper.", out item, out vendor, out copper));
        Assert.Equal(("Tome of Trueshot Discipline", "Entock Malso", 89_695L), (item, vendor, copper));

        Assert.True(VendorPriceStore.TryParse("You purchased 100 Water Flask from a spell research merchant for  1 platinum 2 gold.", out item, out vendor, out copper));
        Assert.Equal(("Water Flask", "a spell research merchant", 12L), (item, vendor, copper));

        Assert.True(VendorPriceStore.TryParse("You purchased Backpack from Synthan for  5 gold 7 silver 7 copper.", out item, out _, out copper));
        Assert.Equal(("Backpack", 577L), (item, copper));

        Assert.False(VendorPriceStore.TryParse("You purchased nothing.", out _, out _, out _));
    }

    [Theory]
    [InlineData("Spell: Gate", "Gate")]
    [InlineData("Song: Chant of Battle", "Chant of Battle")]
    [InlineData("Tome of Bellow", "Bellow")]
    [InlineData("Skill: Razorarc", "Razorarc")]
    [InlineData("Ancient: Starfire of Ro", "Ancient: Starfire of Ro")]
    public void What_an_item_teaches_matches_the_missing_spell_name(string item, string name) =>
        Assert.Equal(name, VendorPriceStore.TaughtName(item));

    [Fact]
    public void Logs_are_read_for_purchases_with_their_zone_and_only_new_lines_are_read_again()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1147-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string log = Path.Combine(dir, "eqlog_Stackprime_frostreaver.txt");
        try
        {
            File.WriteAllLines(log, new[]
            {
                "[Wed May 27 13:30:00 2026] You have entered Greater Faydark.",
                "[Wed May 27 13:36:51 2026] You purchased 1 Spell: Gate from Wellin Brookleap for  5 silver 3 copper.",
                "[Wed May 27 13:37:00 2026] Ream tells the group, 'You purchased 1 Spell: Fake from Nobody for  1 copper.'",
            });
            var store = new VendorPriceStore(Path.Combine(dir, "vendors.json"));
            Assert.Equal(1, store.ScanLog(log, "Frostreaver"));
            store.FinishScan();
            Assert.Equal(0, store.ScanLog(log, "frostreaver")); // nothing new

            File.AppendAllLines(log, new[] { "[Wed May 27 13:40:00 2026] You purchased 1 Tome of Bellow from Teniyu Emua for  86 platinum 1 gold 9 silver 7 copper." });
            Assert.Equal(1, store.ScanLog(log, "frostreaver"));
            store.Flush();

            var reopened = new VendorPriceStore(Path.Combine(dir, "vendors.json"));
            Assert.True(reopened.Scanned);
            VendorPurchase gate = reopened.Purchases("frostreaver").First();
            Assert.Equal(("Spell: Gate", "Wellin Brookleap", "Greater Faydark", 53L), (gate.Item, gate.Vendor, gate.Zone, gate.Copper));
            Assert.Equal(2, reopened.Purchases().Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Each_merchant_shows_its_own_median_price_most_used_first()
    {
        var shared = new[]
        {
            new SharedVendor("Spell: Gate", "Wellin Brookleap", "Greater Faydark", 53, 12),
            new SharedVendor("Spell: Gate", "Tolon Nurbyte", "Ak'Anon", 61, 3),
            new SharedVendor("Spell: Lull", "Wellin Brookleap", "Greater Faydark", 44, 5),
        };
        DateTime t = new(2026, 5, 27, 13, 0, 0);
        var mine = new[]
        {
            new VendorPurchase("frostreaver", "Spell: Gate", "Ihsea Faidiwel", "Erudin", 50, t),
            new VendorPurchase("frostreaver", "Spell: Gate", "Ihsea Faidiwel", "Erudin", 58, t.AddDays(1)),
            new VendorPurchase("frostreaver", "Spell: Gate", "Wellin Brookleap", "Greater Faydark", 99, t),
        };

        IReadOnlyList<VendorPrice> prices = VendorPriceStore.PricesFor("gate", mine, shared);
        Assert.Equal(new[] { "Wellin Brookleap", "Tolon Nurbyte", "Ihsea Faidiwel" }, prices.Select(p => p.Vendor));
        Assert.Equal(new[] { 53L, 61L, 54L }, prices.Select(p => p.Copper)); // shared prices win; a merchant only this PC knows uses its own median
        Assert.Empty(VendorPriceStore.PricesFor("Bellow", mine, shared));

        Assert.Equal("5s 3c", VendorPriceStore.PriceText(53));
        Assert.Equal("89p 6g 9s 5c", VendorPriceStore.PriceText(89_695));
        Assert.Equal("1p 2g", VendorPriceStore.PriceText(1_200));
    }

    [Fact]
    public void Purchases_are_shared_with_the_mob_stats_and_merchants_come_back()
    {
        string body = HttpMobStatsService.Pack(new MobStatsUpload(Array.Empty<SharedKill>(), Array.Empty<SharedLevel>(), Array.Empty<SharedResist>(),
            new[] { new SharedBuy("Spell: Gate", "Wellin Brookleap", "Greater Faydark", 53, 1_795_000_000) }));
        Assert.Contains("\"buys\":[{\"i\":\"Spell: Gate\",\"v\":\"Wellin Brookleap\",\"z\":\"Greater Faydark\",\"c\":53,\"t\":1795000000}]", body, StringComparison.Ordinal);

        SharedMobStats stats = HttpMobStatsService.Parse(
            "{\"regen\":[],\"levels\":[],\"resists\":[],\"best\":[],\"vendors\":[{\"i\":\"Tome of Bellow\",\"v\":\"Teniyu Emua\",\"z\":\"Ruins of Takish-Hiz\",\"p\":86197,\"n\":4}," +
            "{\"i\":\"Spell: Gate\",\"v\":\"Nobody\",\"p\":0,\"n\":1}],\"updated\":1795000000}");
        SharedVendor bellow = Assert.Single(stats.Vendors);
        Assert.Equal(("Teniyu Emua", 86197L, 4), (bellow.Vendor, bellow.Copper, bellow.Purchases));
    }
}
