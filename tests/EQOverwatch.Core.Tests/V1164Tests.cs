using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>v1.16.4: the built-in starting data for spell locations and the spells each class gets per level.</summary>
public class V1164Tests
{
    private static readonly DateTime FrostreaverClassic = new(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime FrostreaverLuclin = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_starting_data_is_built_in()
    {
        Assert.True(SpellListSeed.All.Count > 1500);
        SeedSpell spell = SpellListSeed.All[SpellEras.Key("Spell: Banshee Aura")];
        Assert.Equal(1, spell.Expansion);
        Assert.Equal(new[] { 1, 2, 3 }, spell.Sources);
    }

    [Fact]
    public void Starting_data_gives_unseen_spells_an_expansion_and_an_earlier_sighting_wins()
    {
        var seed = new Dictionary<string, SeedSpell>
        {
            ["test quest spell"] = new("Test Quest Spell", 1, new[] { 3 }, null),
            ["test late spell"] = new("Test Late Spell", 5, new[] { 1 }, null),
            ["test found early"] = new("Test Found Early", 5, new[] { 1 }, null),
            ["test found late"] = new("Test Found Late", 2, new[] { 1 }, null),
        };
        var sightings = new[]
        {
            new SpellSighting("frostreaver", "Spell: Test Found Early", SpellSource.Drop, FrostreaverClassic),
            new SpellSighting("frostreaver", "Spell: Test Found Late", SpellSource.Merchant, FrostreaverLuclin),
        };

        // Seen elsewhere first; judged for another TLP server that is in Velious.
        IReadOnlyDictionary<string, SpellAvailability> map = SpellEras.Build(sightings, Array.Empty<SharedSpellEra>(), "testtlp", FrostreaverLuclin, seed);
        IReadOnlyDictionary<string, SpellAvailability> here = SpellEras.Build(sightings, Array.Empty<SharedSpellEra>(), "frostreaver", FrostreaverLuclin, seed);

        Assert.Equal((1, "Quest"), (here["test quest spell"].Since, here["test quest spell"].SourceText(4)));
        Assert.Equal("Starting data: Classic · Quest: Classic", here["test quest spell"].Tip);
        Assert.False(here["test late spell"].Available); // Planes of Power: not out on Frostreaver yet
        Assert.Equal(3, here["test found early"].Since); // dropped at launch (Classic to Velious open) beats the list's Planes of Power
        Assert.True(here["test found early"].Available);
        Assert.Equal(2, here["test found late"].Since); // a later purchase does not move the list's Kunark
        Assert.Equal(map.Count, here.Count);
    }

    [Fact]
    public void Merchants_from_the_starting_data_wait_for_their_expansion()
    {
        Assert.Contains("Grubmar Hartblak / The Overthere", SpellListSeed.VendorsFor("Spell: Banshee Aura", 1));
        Assert.Empty(SpellListSeed.VendorsFor("Blessing of Piety", 4)); // a Planes of Power spell
        Assert.Contains("Plane of Knowledge", SpellListSeed.VendorsFor("Blessing of Piety", 5));
        Assert.Empty(SpellListSeed.VendorsFor("Test Not Listed", null));
    }

    [Fact]
    public void The_spell_file_gives_each_classes_spells_per_level()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-v1164-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string Row(int id, string name, int clericLevel, int bardLevel)
            {
                string[] c = SpellTestData.SplitRow(id, name, 0, 0, 0, bardLevel: bardLevel).Split('^');
                c[37] = clericLevel.ToString(System.Globalization.CultureInfo.InvariantCulture); // the cleric column is one after the warrior's
                return string.Join('^', c);
            }

            string path = SpellTestData.WriteFile(Path.Combine(dir, "spells_us.txt"),
                Row(1, "Test Heal", 52, 255), Row(2, "Test Song", 255, 52), Row(3, "Test Other Heal", 53, 255), Row(4, "Test Item Click", 255, 255));
            var service = new SpellDatabaseService();
            service.Load(path);
            Assert.Equal(new[] { "Test Heal" }, service.Database.SpellsAt(ClassSpell.ClassIndex("Cleric"), 52));
            Assert.Equal(new[] { "Test Song" }, service.Database.SpellsAt(ClassSpell.ClassIndex("BRD"), 52));
            Assert.Equal(3, service.Database.ClassSpells.Count);
            Assert.Equal(-1, ClassSpell.ClassIndex("Test"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
