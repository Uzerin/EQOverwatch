using EQOverwatch.Core.Vendors;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1149Tests
{
    [Fact]
    public void Merchant_window_prices_are_read()
    {
        Assert.True(VendorPriceStore.TryParseQuote("Assa Leafwind told you, 'That'll be 5 silver 3 copper per Spell: Light Healing.'",
            out string item, out string vendor, out long copper));
        Assert.Equal(("Spell: Light Healing", "Assa Leafwind", 53L), (item, vendor, copper));
        Assert.False(VendorPriceStore.TryParseQuote("Assa Leafwind says, 'Welcome to my shop, Ream.'", out _, out _, out _));
    }

    [Fact]
    public void A_clicked_price_counts_and_clicking_or_buying_again_within_a_minute_counts_once()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1149-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "eqlog_Ream_frostreaver.txt");
            File.WriteAllLines(log, new[]
            {
                "[Wed May 27 13:35:00 2026] You have entered Greater Faydark.",
                "[Wed May 27 13:35:44 2026] Assa Leafwind told you, 'That'll be 4 silver 8 copper per Spell: Cure Blindness.'",
                "[Wed May 27 13:35:45 2026] Assa Leafwind told you, 'That'll be 5 silver 3 copper per Spell: Light Healing.'",
                "[Wed May 27 13:35:50 2026] Assa Leafwind told you, 'That'll be 5 silver 3 copper per Spell: Light Healing.'",
                "[Wed May 27 13:35:52 2026] You purchased 1 Spell: Light Healing from Assa Leafwind for  5 silver 3 copper.",
                "[Wed May 27 13:40:00 2026] Assa Leafwind told you, 'That'll be 5 silver 3 copper per Spell: Light Healing.'",
            });
            var store = new VendorPriceStore(Path.Combine(dir, "vendors.json"));
            Assert.Equal(3, store.ScanLog(log, "frostreaver"));

            VendorPrice blind = Assert.Single(VendorPriceStore.PricesFor("Cure Blindness", store.Purchases(), Array.Empty<EQOverwatch.Core.History.SharedVendor>()));
            Assert.Equal(("Assa Leafwind", "Greater Faydark", 48L, 1), (blind.Vendor, blind.Zone, blind.Copper, blind.Purchases));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Prices_read_under_the_old_rules_are_read_again()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1149-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "vendors.json");
            File.WriteAllText(file, "{\"Format\":1,\"Scanned\":true,\"Logs\":{\"x\":{\"Offset\":99}},\"Buys\":[]}");
            Assert.False(new VendorPriceStore(file).Scanned);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
