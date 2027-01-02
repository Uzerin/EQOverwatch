using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.35.4: mousing over an item in PoP Flags shows the mobs known to drop it on the picked server.</summary>
public partial class MainViewModelTests
{
    private static void Looted(Harness h, string server, string zone, string mob, string item, int kills, int drops, int hoursAgo = 6)
    {
        DateTime t = DateTime.UtcNow.AddHours(-hoursAgo);
        h.Pipeline.Zones.OnLine("Testwar", server, $"You have entered {zone}.", t);
        for (int i = 0; i < kills; i++)
        {
            h.Pipeline.Drops.OnLine("Testwar", server, $"You have slain {mob}!", t.AddMinutes(i + 1));
            if (i < drops)
            {
                h.Pipeline.Drops.OnLine("Testwar", server, $"--You have looted a {item} from {mob}'s corpse.--", t.AddMinutes(i + 1).AddSeconds(5));
            }
        }

        h.Pipeline.Drops.ResolveExpired(DateTime.UtcNow);
    }

    [Fact]
    public void An_items_mobs_follow_the_server()
    {
        using var h = new Harness();
        Looted(h, "oakwynd", "The Plane of Storms", "a hleyta menn", "Storm Volaas Beard", 4, 1);
        Looted(h, "oakwynd", "The Plane of Storms", "a hleytis maor", "Storm Volaas Beard", 2, 1);
        Looted(h, "vaniki", "The Plane of Storms", "a fannsk", "Storm Volaas Beard", 2, 2);
        Looted(h, "teek", "The Plane of Storms", "a random giant", "Storm Volaas Beard", 2, 2);

        PopDropsView normal = h.Vm.PopDrops("xegony", "Storm Volaas Beard");
        Assert.Equal(new[] { "a hleytis maor", "a hleyta menn", "a fannsk" }, normal.Mobs.Select(m => m.Mob));
        Assert.EndsWith("(1 of 2 kills)", normal.Mobs[0].Rate);
        Assert.Equal("Seen on another server", normal.Mobs[2].Rate);

        PopDropsView special = h.Vm.PopDrops("vaniki", "Storm Volaas Beard");
        Assert.Equal("a fannsk", special.Mobs[0].Mob);
        Assert.EndsWith("(2 of 2 kills)", special.Mobs[0].Rate);
        Assert.DoesNotContain(special.Mobs, m => m.Mob == "a random giant");

        PopDropsView random = h.Vm.PopDrops("frostreaver", "Storm Volaas Beard");
        Assert.Equal("a random giant", random.Mobs[0].Mob);
        Assert.Equal(4, random.Mobs.Count);

        PopDropsView none = h.Vm.PopDrops("vaniki", "Orb of Agony");
        Assert.Empty(none.Mobs);
        Assert.Equal("No known drops yet", none.More);
    }

    [Fact]
    public void The_trials_marks_are_listed_together_and_long_lists_are_cut()
    {
        using var h = new Harness();
        Looted(h, "oakwynd", "The Plane of Justice", "Gallows Master Teion", "Mark of Suffocation", 1, 1, 30);
        Looted(h, "oakwynd", "The Overthere", "a cliff golem", "Mark of Elsewhere", 1, 1, 20);
        for (int i = 0; i < 12; i++)
        {
            Looted(h, "oakwynd", "The Plane of Innovation", "a test model " + (char)('a' + i), "Copper Node", 1, 1);
        }

        PopDropsView marks = h.Vm.PopDrops("oakwynd", PopFlags.AnyMark);
        Assert.Equal("Mark of Suffocation: Gallows Master Teion", Assert.Single(marks.Mobs).Mob);

        PopDropsView nodes = h.Vm.PopDrops("oakwynd", "Copper Node");
        Assert.Equal(10, nodes.Mobs.Count);
        Assert.Equal("and 2 more", nodes.More);
    }

    [Fact]
    public void Clicking_an_item_opens_it_in_the_drop_table_for_that_server()
    {
        using var h = new Harness();
        Looted(h, "oakwynd", "The Plane of Innovation", "a corroded model", "Copper Node", 1, 1);
        Looted(h, "teek", "The Plane of Innovation", "a corroded model", "Copper Node", 1, 1);
        foreach (string server in new[] { "teek", "oakwynd" })
        {
            h.Vm.ShowPopDrops(server, "Copper Node");
            Assert.Equal(MainViewModel.DropServerKey(server), h.Vm.SelectedDropServer);
            Assert.True(h.Vm.IsDropsByItem);
            Assert.Equal("Copper Node", h.Vm.DropSearch);
            Assert.Equal(MainViewModel.DropTableTab, h.Vm.SelectedLootTab);
        }
    }

    [Fact]
    public void Every_item_to_loot_can_be_moused_over()
    {
        foreach (PopLine line in PopFlags.Steps.SelectMany(s => s.Lines))
        {
            Assert.Equal(line.Text, string.Concat(line.Words.Select(w => w.Text)));
            Assert.Equal(line.Kind == PopLineKind.Loot, line.Words.Any(w => w.Item is not null) && line.Kind != PopLineKind.Combine);
        }

        Assert.Equal(8, PopFlags.Find("time-quintessence")!.Lines.SelectMany(l => l.Words).Count(w => w.Item is not null));
    }
}
