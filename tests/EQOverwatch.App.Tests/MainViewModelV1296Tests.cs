using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public async Task The_loot_log_shows_a_stacks_size_as_a_count_and_adds_stacks_up()
    {
        using var h = new Harness();
        h.Dialogs.ImportFile = h.CreateLog("Stackprime",
            "[Fri Nov 20 21:29:51 2026] --You have looted 4 Phosphorous Powder from a zol ghoul knight's corpse.--",
            "[Fri Nov 20 21:31:51 2026] --You have looted 2 Phosphorous Powder from a soldier of fire's corpse.--",
            "[Fri Nov 20 21:32:51 2026] --You have looted a Bat Wing from a bat's corpse.--");
        await h.Vm.ScanLootLogCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "Bat Wing 1", "Phosphorous Powder 2", "Phosphorous Powder 4" }, h.Vm.LootLineRows.Select(r => $"{r.Item} {r.Count}"));
        Assert.Equal(new[] { "Phosphorous Powder 6 Stackprime (6)", "Bat Wing 1 Stackprime" }, h.Vm.LootSummaryRows.Select(r => $"{r.Item} {r.Count} {r.Looters}"));
        Assert.Equal(new[] { "Bat Wing 1", "Phosphorous Powder 6" }, h.Vm.LootCharacterRows.Select(r => $"{r.Item} {r.Count}"));
    }
}
