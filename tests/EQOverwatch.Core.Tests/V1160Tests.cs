using EQOverwatch.Core.History;
using EQOverwatch.Core.PlatRates;
using EQOverwatch.Core.Vendors;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1160Tests
{
    private static VendorPurchase Buy(string item, string vendor, long copper) =>
        new("testserver", item, vendor, "Testzone", copper, new DateTime(2026, 12, 1, 12, 0, 0));

    [Fact]
    public void Item_prices_match_the_exact_item_cheapest_first()
    {
        var mine = new[]
        {
            Buy("Bat Wing", "Merchant Alpha", 4), Buy("Bat Wing", "Merchant Alpha", 6),
            Buy("Bat Wing", "Merchant Beta", 2), Buy("Spell: Bat Wing", "Merchant Gamma", 900),
        };

        IReadOnlyList<VendorPrice> prices = VendorPriceStore.PricesForItem("bat wing", mine, Array.Empty<SharedVendor>());

        Assert.Equal(new[] { "Merchant Beta", "Merchant Alpha" }, prices.Select(p => p.Vendor));
        Assert.Equal(5, prices[1].Copper);
    }

    [Fact]
    public void Price_book_keys_every_item()
    {
        var book = VendorPriceStore.PriceBook(new[] { Buy("Bat Wing", "Merchant Alpha", 4), Buy("Rat Ear", "Merchant Beta", 3) }, Array.Empty<SharedVendor>());

        Assert.Equal(4, book["BAT WING"][0].Copper);
        Assert.Equal(3, book["Rat Ear"][0].Copper);
    }

    [Fact]
    public void Sell_price_uses_the_server_then_every_server()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqo-sell-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PlatRateStore(path);
            store.ReadLines("Testchar", "alpha", new[]
            {
                "[Tue Dec 01 12:00:00 2026] You receive 1 silver 2 copper from Merchant Alpha for the Bat Wing(s).",
            });
            store.ReadLines("Testchar", "beta", new[]
            {
                "[Tue Dec 01 12:00:00 2026] You receive 3 copper from Merchant Beta for the Bat Wing(s).",
            });

            Assert.Equal(12, store.SellPrice("alpha", "Bat Wing"));
            Assert.Equal(3, store.SellPrice("beta", "bat wing"));
            Assert.Equal(7, store.SellPrice("gamma", "Bat Wing")); // median of 12 and 3
            Assert.Null(store.SellPrice(null, "Rat Ear"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
