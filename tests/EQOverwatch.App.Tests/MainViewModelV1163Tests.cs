using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.16.3: merchants per server and the Missing Spells availability filter.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Merchants_are_listed_only_for_the_server_they_were_seen_on()
    {
        using var h = new Harness();
        string dir = Path.Combine(h.Dir, "vendorlogs");
        Directory.CreateDirectory(dir);
        string on = Path.Combine(dir, "eqlog_Testchar_frostreaver.txt");
        string other = Path.Combine(dir, "eqlog_Testchar_testserver.txt");
        File.WriteAllText(on, "[Thu Dec 10 20:00:00 2026] You purchased Spell: Test Gate from A Test Merchant for 5 silver.\n");
        File.WriteAllText(other, "[Thu Dec 10 20:00:00 2026] You purchased Spell: Test Gate from Another Test Merchant for 7 silver.\n");
        h.Vm.Vendors.ScanLog(on, "frostreaver");
        h.Vm.Vendors.ScanLog(other, "testserver");

        string text = h.Vm.VendorsText("Test Gate", "frostreaver");
        Assert.Contains("A Test Merchant", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Another Test Merchant", text, StringComparison.Ordinal);
        Assert.Contains("Another Test Merchant", h.Vm.VendorsText("Test Gate"), StringComparison.Ordinal); // every server when none is said
    }

    [Fact]
    public void Missing_spells_from_later_expansions_go_in_the_hidden_list()
    {
        var store = new EQOverwatch.Core.Characters.CharacterDataStore();
        var known = new Dictionary<string, SpellAvailability>(StringComparer.OrdinalIgnoreCase)
        {
            ["Test Gate"] = new(true, true, 1, new[] { (SpellSource.Drop, (int?)1) }),
            ["Test Aura"] = new(false, false, 9, new[] { (SpellSource.Merchant, (int?)9) }),
        };
        var source = new CharacterProgressSource(_ => Array.Empty<SkillRowView>(), () => Array.Empty<TradeskillRowView>(), _ => Array.Empty<FactionRowView>(),
            SpellAvailable: name => known.GetValueOrDefault(name), ServerExpansion: () => "The Scars of Velious");
        IReadOnlyList<(string Name, bool Shown)> rows = CharacterDataViewModel.MissingSplit(
            new[] { new EQOverwatch.Core.Characters.SpellListEntry(20, "Test Gate"), new EQOverwatch.Core.Characters.SpellListEntry(60, "Test Aura"),
                    new EQOverwatch.Core.Characters.SpellListEntry(30, "Test Unknown") }, source, onlyAvailable: true);
        Assert.Equal(new[] { ("Test Gate", true), ("Test Aura", false), ("Test Unknown", false) }, rows.OrderByDescending(r => r.Shown).ThenBy(r => r.Name == "Test Unknown"));
    }
}
