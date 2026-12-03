using System.Globalization;
using EQOverwatch.Core.Epics;
using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class EpicTests
{
    private static readonly DateTime At = new(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Every_class_has_its_epic_stages()
    {
        Assert.Equal(16, EpicCatalog.All.Count);
        foreach (EpicQuest quest in EpicCatalog.All)
        {
            Assert.Equal(new[] { "1.0", "1.5 pre-quest", "1.5", "2.0" }, quest.Stages.Select(s => s.Name));
            Assert.All(quest.Stages, s => Assert.NotEmpty(s.Steps));
        }

        Assert.NotNull(EpicCatalog.For("Shadowknight"));
        Assert.NotNull(EpicCatalog.For("shadow knight"));
    }

    [Fact]
    public void The_data_names_no_website()
    {
        string all = string.Join("\n", EpicCatalog.All.SelectMany(q => q.Stages).SelectMany(s => s.Steps)
            .Select(s => s.Text + s.Npc + s.Zone + s.Loc + s.Item + string.Join(",", s.Drops)));
        Assert.DoesNotContain("http", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("guide", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("progression", all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_dropped_item_lists_every_mob_it_drops_from()
    {
        EpicStep scales = EpicCatalog.For("Warrior")!.Stages[0].Steps.First(s => s.Item == "Red Dragon Scales");
        Assert.True(scales.Drops.Count >= 2);
        Assert.Contains(scales.Drops, d => d.Mob == "Lord Nagafen" && d.Zone == "Nagafen's Lair");
    }

    [Theory]
    [InlineData("--You have looted a Heart of Frost from a goblin wizard's corpse.--", "Heart of Frost", 1)]
    [InlineData("--You have looted 2 Crushed Nephrite from a crystal gargoyle's corpse.--", "Crushed Nephrite", 2)]
    [InlineData("--You have looted an Ornate Rune Blade from a dread widow's corpse.--", "Ornate Rune Blade", 1)]
    [InlineData("You have scrounged up a Rose of Firiona.", "Rose of Firiona", 1)]
    public void Loot_and_forage_lines_give_the_item(string line, string item, int count)
    {
        Assert.Equal((item, count), EpicCatalog.Gained(line));
    }

    [Fact]
    public void Looting_an_epic_item_ticks_its_step()
    {
        var store = new ProgressStore(At);
        store.OnLine("Testo", "frostreaver", "--You have looted a Heart of Frost from a goblin wizard's corpse.--", At);
        store.OnLine("Testo", "frostreaver", "--You have looted a Rusty Dagger from a goblin wizard's corpse.--", At);

        IReadOnlyDictionary<string, int> looted = store.EpicLooted("Testo", "frostreaver");
        Assert.Equal(1, looted["Heart of Frost"]);
        Assert.False(looted.ContainsKey("Rusty Dagger"));

        EpicQuest warrior = EpicCatalog.For("Warrior")!;
        IReadOnlyList<EpicStepState> states = EpicProgress.Of(warrior, looted, new Dictionary<string, int>(), new Dictionary<string, bool>());
        EpicStepState heart = states.First(s => s.Step.Item == "Heart of Frost");
        Assert.Equal(EpicTick.Looted, heart.Tick);
        Assert.Equal(1, states.Count(s => s.Done));
    }

    [Fact]
    public void Inventory_and_hand_ticks_count_and_a_hand_untick_wins()
    {
        var store = new ProgressStore(At);
        Assert.True(store.NoteEpicInventory("Testo", "frostreaver", new[] { ("Green Dragon Scales", 1), ("Bread", 3) }));
        Assert.False(store.NoteEpicInventory("Testo", "frostreaver", new[] { ("Green Dragon Scales", 1) }));

        EpicQuest warrior = EpicCatalog.For("Warrior")!;
        EpicStep scales = warrior.Stages[0].Steps.First(s => s.Item == "Green Dragon Scales");
        EpicStep first = warrior.Stages[0].Steps[0];
        store.SetEpicHand("Testo", "frostreaver", EpicProgress.Key(warrior, first), true);
        store.SetEpicHand("Testo", "frostreaver", EpicProgress.Key(warrior, scales), false);

        IReadOnlyList<EpicStepState> states = EpicProgress.Of(
            warrior, store.EpicLooted("Testo", "frostreaver"), store.EpicSeen("Testo", "frostreaver"), store.EpicHand("Testo", "frostreaver"));
        Assert.Equal(EpicTick.Hand, states.First(s => s.Step.Id == first.Id).Tick);
        Assert.Equal(EpicTick.None, states.First(s => s.Step.Id == scales.Id).Tick);

        store.SetEpicHand("Testo", "frostreaver", EpicProgress.Key(warrior, scales), null);
        states = EpicProgress.Of(warrior, store.EpicLooted("Testo", "frostreaver"), store.EpicSeen("Testo", "frostreaver"), store.EpicHand("Testo", "frostreaver"));
        Assert.Equal(EpicTick.Inventory, states.First(s => s.Step.Id == scales.Id).Tick);
    }

    [Fact]
    public void One_copy_ticks_one_step_first_step_first()
    {
        EpicQuest wizard = EpicCatalog.For("Wizard")!;
        var looted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Prismatic Crystal"] = 1 };
        IReadOnlyList<EpicStepState> states = EpicProgress.Of(wizard, looted, new Dictionary<string, int>(), new Dictionary<string, bool>());
        List<EpicStepState> crystals = states.Where(s => s.Step.Item == "Prismatic Crystal").ToList();
        Assert.True(crystals.Count > 1);
        Assert.True(crystals[0].Done);
        Assert.All(crystals.Skip(1), c => Assert.False(c.Done));
    }

    [Fact]
    public void Epic_ticks_survive_saving()
    {
        string path = Path.Combine(Path.GetTempPath(), "epic-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".json");
        try
        {
            var store = new ProgressStore(At);
            store.SetStoragePath(path);
            store.SetEpicHand("Testo", "frostreaver", "Warrior|1.0#1", true);
            store.NoteEpicInventory("Testo", "frostreaver", new[] { ("Heart of Frost", 1) });
            store.Flush();

            var again = new ProgressStore(At);
            again.SetStoragePath(path);
            Assert.True(again.EpicHand("Testo", "frostreaver")["Warrior|1.0#1"]);
            Assert.Equal(1, again.EpicSeen("Testo", "frostreaver")["Heart of Frost"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Dictionary<string, int> Have(params (string Item, int Count)[] items) =>
        items.ToDictionary(i => i.Item, i => i.Count, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Holding_an_epic_ticks_its_stage_and_the_earlier_ones()
    {
        EpicQuest bard = EpicCatalog.For("Bard")!;
        string blade = bard.Stages[2].Reward;
        IReadOnlyList<EpicStepState> states = EpicProgress.Of(bard, Have(), Have((blade, 1)), new Dictionary<string, bool> { ["Bard|1.0#1"] = false });
        var byStage = states.GroupBy(s => s.Step.Id.Split('#')[0]).ToDictionary(g => g.Key, g => g.ToList());
        Assert.All(byStage["1.0"].Skip(1), s => Assert.Equal(EpicTick.Epic, s.Tick));
        Assert.False(byStage["1.0"][0].Done);
        Assert.All(byStage["1.5"], s => Assert.True(s.Done));
        Assert.DoesNotContain(byStage["2.0"], s => s.Tick == EpicTick.Epic);
        Assert.True(EpicCatalog.IsEpicItem(blade));
    }

    [Fact]
    public void A_step_needing_several_copies_ticks_only_with_all_of_them()
    {
        EpicQuest bard = EpicCatalog.For("Bard")!;
        EpicStep blood = bard.Stages.Single(s => s.Name == "1.5").Steps.First(s => s.Item == "Dragorn Blood" && s.IsPreFarm);
        Assert.Equal(8, blood.Count);
        Assert.False(EpicProgress.Of(bard, Have(("Dragorn Blood", 3)), Have(), new Dictionary<string, bool>()).Single(s => s.Step.Id == blood.Id).Done);
        Assert.True(EpicProgress.Of(bard, Have(), Have(("Dragorn Blood", 8)), new Dictionary<string, bool>()).Single(s => s.Step.Id == blood.Id).Done);
    }

    [Fact]
    public void The_farm_list_has_dropped_and_pre_farm_items_not_done_first()
    {
        EpicQuest bard = EpicCatalog.For("Bard")!;
        EpicStage stage = bard.Stages.Single(s => s.Name == "1.5");
        IReadOnlyDictionary<string, int> seen = Have(("Raw Diamond", 8), ("Dragorn Blood", 3));
        IReadOnlyList<EpicFarmItem> farm = EpicProgress.Farm(stage, EpicProgress.Of(bard, Have(), seen, new Dictionary<string, bool>()), Have(), seen);
        EpicFarmItem blood = farm.Single(f => f.Item == "Dragorn Blood");
        Assert.Equal(3, blood.Have);
        Assert.True(blood.Need >= 8);
        Assert.False(blood.Done);
        Assert.Contains(farm, f => f.Drops.Count > 0 && !f.Steps.Any(s => s.IsPreFarm));
        Assert.Equal(farm.OrderBy(f => f.Done).Select(f => f.Item), farm.Select(f => f.Item));
        Assert.Equal(farm.Count, farm.Select(f => f.Item).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
