using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Loot;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1148Tests
{
    private static readonly DateTime Now = new(2026, 12, 9, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Loot_lines_without_an_item_name_are_not_drops_and_personal_loot_counts_with_the_item()
    {
        var store = new DropStore();
        store.OnLine("Mendwell", "frostreaver", "a shrieker was slain by Gearbox!", Now);
        store.OnLine("Mendwell", "frostreaver", "--a  was left on a shrieker's corpse.--", Now.AddSeconds(30));
        store.OnLine("Mendwell", "frostreaver", "--7  were left on a shrieker's corpse.--", Now.AddSeconds(30));
        store.OnLine("Mendwell", "frostreaver", "--Gearbox has looted a Bat Wing from a shrieker's corpse.--", Now.AddSeconds(40));
        store.OnLine("Mendwell", "frostreaver", "--You have looted (via Personal Loot) a Bat Wing from a shrieker's corpse.--", Now.AddSeconds(41));

        DropMobRow shrieker = Assert.Single(store.Table("frostreaver", false));
        Assert.Equal(new[] { "Bat Wing 2" }, shrieker.Items.Select(i => $"{i.Item} {i.Drops}"));
    }

    [Theory]
    [InlineData("(via Personal Loot) a Bag of Preserved Eyeballs", "Bag of Preserved Eyeballs")]
    [InlineData("(via Personal Loot) an Ale", "Ale")]
    [InlineData("Bone Chips", "Bone Chips")]
    [InlineData("a", "")]
    [InlineData("2", "")]
    public void Shared_item_names_are_cleaned_like_log_names(string name, string expected) =>
        Assert.Equal(expected, DropStore.SharedItem(name));

    [Fact]
    public void The_loot_tab_drops_the_personal_loot_tag()
    {
        Assert.True(LootLineParser.TryParseLoot("--You have looted (via Personal Loot) a Bat Wing from a shrieker's corpse.--", "Mendwell",
            out _, out string item, out _));
        Assert.Equal("Bat Wing", item);
    }
}
