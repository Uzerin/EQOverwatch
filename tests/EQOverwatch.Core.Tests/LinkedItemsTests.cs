using EQOverwatch.Core.Dkp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class LinkedItemsTests
{
    private static readonly HashSet<string> Known = new() { "Mnemonic of Khati Sha", "Head of the Inquisitor", "Cloak of Flames", "Flames", "Ring of Testing" };

    [Theory]
    [InlineData("Mnemonic of Khati Sha Head of the Inquisitor ", "Mnemonic of Khati Sha|Head of the Inquisitor")]
    [InlineData("Cloak of Flames", "Cloak of Flames")]
    [InlineData("Ring of Testing Ring of Testing Cloak of Flames", "Ring of Testing x2|Cloak of Flames")]
    [InlineData("White Dragonscale Boots White Dragon Helm", "White Dragonscale Boots White Dragon Helm")]
    [InlineData("Cloak of Flames White Dragon Helm Ring of Testing", "Cloak of Flames|White Dragon Helm|Ring of Testing")]
    [InlineData("Blackout | Ring of Testing | Spell: Test's Endless Intellect | Ring of Testing | ", "Blackout|Ring of Testing x2|Spell: Test's Endless Intellect")]
    [InlineData("Shabby Rough Scroll | Grubby Crude Scroll", "Shabby Rough Scroll|Grubby Crude Scroll")]
    [InlineData("Blackout | ", "Blackout")]
    [InlineData("A Test Mob in 446s, 1.37M Damage @3.06K, 1. Testraider = 103.74K@256 in 405s | 2. Testmonk = 94.66K@212 in 446s", "")]
    [InlineData("Testraider | Testmonk", "")]
    [InlineData("tanks left | healers right", "")]
    [InlineData(" | ", "")]
    [InlineData("pull now", "")]
    [InlineData("Selling Cloak of Flames", "")]
    [InlineData("grats on Cloak of Flames", "")]
    [InlineData("INC ADDS", "")]
    [InlineData("Coth to Testraider", "")]
    [InlineData("Testraider and Testmonk", "")]
    [InlineData("Testone, Testtwo, Testthree", "")]
    [InlineData("Engage!", "")]
    [InlineData("", "")]
    public void Linked_items_are_told_apart(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', LinkedItems.Read(text, Known, n => n is "Testraider" or "Testmonk").Select(i => i.Copies > 1 ? $"{i.Name} x{i.Copies}" : i.Name)));

    [Theory]
    [InlineData("HZ The City of Guk", 0)]
    [InlineData("The City of Guk Tonight", 0)]
    [InlineData("HZ South Karana", 0)]
    [InlineData("Camp Najena", 0)]
    [InlineData("Najena Test Robe", 1)]
    [InlineData("Cloak of Flames City of Guk Test Key", 2)]
    [InlineData("White Dragon Helm", 1)]
    public void Zone_names_are_not_items(string text, int items) =>
        Assert.Equal(items, LinkedItems.Read(text, Known, null, z => z is "The City of Guk" or "City of Guk" or "Najena").Count);

    [Theory]
    [InlineData(" officerloot ", "officerloot")]
    [InlineData("Officerloot:4", "Officerloot")]
    [InlineData("/join officerloot:secret", "officerloot")]
    [InlineData("", "")]
    public void Channel_names_are_read_as_typed(string typed, string name) => Assert.Equal(name, LootChannels.CleanName(typed));

    [Fact]
    public void A_name_can_be_cut_between_its_words()
    {
        Assert.Contains(("White Dragonscale Boots", "White Dragon Helm"), LinkedItems.Splits("White Dragonscale Boots White Dragon Helm"));
        Assert.Empty(LinkedItems.Splits("Cloak of Flames"));
        Assert.Empty(LinkedItems.Splits("Cloak"));
    }

    [Fact]
    public void The_chat_sink_keeps_codes_and_own_lines()
    {
        var sink = new DkpChatSink();
        foreach (string line in new[] { "Testlead tells the raid, 'Bidding is open K7M4Q'", "You tell your raid, 'Cloak of Flames '", "Testlead tells the raid, 'Cloak of Flames'", "You say, 'hi'", "You tell your raid, 'Bidding is open soon'", "You tell your party, 'on my way'", "You say to your guild, 'hello: all'", "You tell Officerloot:4, 'Blackout'", "You told Testlead, 'see: this'", "Testlead tells Officerloot:4, 'Blackout'" })
        {
            sink.OnLine("Testraider", "vaniki", line, default);
        }

        Assert.Equal(new[] { new DkpChatLine("Testraider", "vaniki", "K7M4Q", "", ""), new DkpChatLine("Testraider", "vaniki", "", "Cloak of Flames ", "raid"), new DkpChatLine("Testraider", "vaniki", "", "hi", "say"), new DkpChatLine("Testraider", "vaniki", "", "on my way", "group"), new DkpChatLine("Testraider", "vaniki", "", "hello: all", "guild"), new DkpChatLine("Testraider", "vaniki", "", "Blackout", "Officerloot") }, sink.Lines);
    }
}
