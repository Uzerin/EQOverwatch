using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.32.1: alternate abilities that are cast (Lesson of the Devoted) on the AAs and Discs tab, at their real duration.</summary>
public sealed class V1321Tests : IDisposable
{
    private const string Lesson = "Lesson of the Devoted";
    private static readonly DateTime T0 = new(2026, 12, 25, 1, 17, 32, DateTimeKind.Utc);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqc-" + Guid.NewGuid().ToString("N"));
    private readonly SpellDatabaseService _spells = new();
    private readonly TriggerEngineService _engine = new();
    private readonly AbilityTrackerService _tracker;

    public V1321Tests()
    {
        string path = SpellTestData.WriteFile(Path.Combine(_dir, "spells_us.txt"),
            Row(6880, Lesson, 3000, 3600, 300, 254, ignoresFocus: true),
            Row(3291, "Paragon of Spirit I", 5000, 11, 6, 254),
            Row(50, "Mass Boon", 0, 11, 10, 254),
            Row(51, "Long Boon", 4000, 11, 10, 254),
            Row(60, "Scribed Buff", 3000, 11, 100, 40),
            SpellTestData.SplitRow(62, "Shared Name", 0, 11, 10, recastMs: 120000),
            Row(63, "Shared Name", 3000, 11, 150, 254),
            Row(61, "Mob Buff", 3000, 11, 100, 255));
        SpellTestData.WriteFile(Path.Combine(_dir, "spells_us_str.txt"),
            "#SPELLINDEX^CASTERMETXT^CASTEROTHERTXT^CASTEDMETXT^CASTEDOTHERTXT^SPELLGONE",
            "6880^^^Your thoughts quicken.^ recalls the lessons of the devoted.^Your mind returns to normal.^",
            "3291^^^Your spirit transcends.^ becomes a paragon of spirit.^The aura of purity fades.^");
        _spells.Load(path);
        _tracker = new AbilityTrackerService(_engine);
        _tracker.SetSpellLookup(a => _spells.Database.FindDefinitionByName(a.Name));
        _tracker.SetMonitoredCharacters(new[] { "Alba", "Bron", "Corwin" });
        _tracker.SetAbilities(new[] { Ability(Lesson, 1800), Ability("Paragon of Spirit I", 36), Ability("Mass Boon", 60), Ability("Long Boon", 60) });
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Row(int id, string name, int castMs, int formula, int ticks, int level, bool ignoresFocus = false)
    {
        string[] c = SpellTestData.SplitRow(id, name, castMs, formula, ticks).Split('^');
        for (int i = 36; i < 52; i++)
        {
            c[i] = level.ToString();
        }

        c[43] = "255"; // as in the real rows: a Bard level would make it a song
        c[122] = ignoresFocus ? "1" : "0";
        return string.Join('^', c);
    }

    private static TrackedAbilitySetting Ability(string name, int active) => new() { Name = name, ActiveSeconds = active, IsEnabled = true };

    private void Line(string message, double seconds, string log = "Alba") => _tracker.OnLine(log, "north", message, T0.AddSeconds(seconds));

    private string[] Bars => _engine.Snapshot.Timers.Select(t => t.Text).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Lasting_alternate_abilities_are_listed_without_a_cooldown_and_spells_are_not()
    {
        AbilityInfo lesson = _spells.Database.FindAbility(Lesson)!;
        Assert.Equal((1800, 0), (lesson.ActiveSeconds, lesson.RecastSeconds));
        Assert.NotNull(_spells.Database.FindAbility("Paragon of Spirit I"));
        Assert.Null(_spells.Database.FindAbility("Scribed Buff"));
        Assert.Null(_spells.Database.FindAbility("Mob Buff"));
        Assert.Equal(new[] { (62, 120), (63, 0) }, _spells.Database.Abilities.Where(a => a.Name == "Shared Name").Select(a => (a.SpellId, a.RecastSeconds)));
    }

    [Fact]
    public void Focus_and_general_duration_abilities_do_not_lengthen_a_spell_that_ignores_them()
    {
        var profile = new DurationProfile(null, null, 0) { AaBonuses = new[] { new AaDurationBonus { Percent = 50, Type = 1 } } };
        SpellDatabase db = _spells.Database;
        Assert.Equal(1800, DurationCalculator.Seconds(db.FindByName(Lesson)!, 1, profile, db));
        Assert.Equal(54, DurationCalculator.Seconds(db.FindByName("Paragon of Spirit I")!, 1, profile, db)); // the game does lengthen this one

        var own = new DurationProfile(null, null, 0) { AaBonuses = new[] { new AaDurationBonus { Seconds = 60, Spells = new[] { 6880 } } } };
        Assert.Equal(1860, DurationCalculator.Seconds(db.FindByName(Lesson)!, 1, own, db));
    }

    [Fact]
    public void The_bar_starts_when_the_cast_lands_for_whoever_cast_it()
    {
        // The order of a real log: three casts, two of them interrupted first.
        Line("Bron begins casting Lesson of the Devoted.", 0);
        Line("Corwin begins casting Lesson of the Devoted.", 2);
        Line("Corwin's Lesson of the Devoted spell is interrupted.", 3);
        Assert.Empty(Bars);
        Line("Bron recalls the lessons of the devoted.", 3);
        Assert.Equal(new[] { "Bron: Lesson of the Devoted (active)" }, Bars);

        Line("You begin casting Lesson of the Devoted.", 3);
        Line("Corwin begins casting Lesson of the Devoted.", 6);
        Line("Your Lesson of the Devoted spell is interrupted.", 6);
        Line("Corwin recalls the lessons of the devoted.", 9);
        Line("Your thoughts quicken.", 9); // not from a cast of Alba's
        Assert.Equal(2, Bars.Length);

        Line("You begin casting Lesson of the Devoted.", 12);
        Line("Your thoughts quicken.", 15);
        ActiveTimerSnapshot mine = Assert.Single(_engine.Snapshot.Timers, t => t.Text == "Alba: Lesson of the Devoted (active)");
        Assert.Equal((1800d, T0.AddSeconds(15)), ((double)mine.DurationSeconds, mine.StartedUtc));

        Line("Alba begins casting Lesson of the Devoted.", 12, "Bron"); // the same use in another log
        Line("Alba recalls the lessons of the devoted.", 15, "Bron");
        Assert.Equal(3, _tracker.TimersStarted);
    }

    [Fact]
    public void Without_a_landing_text_the_cast_time_decides()
    {
        Line("You begin casting Mass Boon.", 0);
        Assert.Equal(new[] { "Alba: Mass Boon (active)" }, Bars);

        Line("You begin casting Long Boon.", 10);
        Line("You slash a gnoll for 5 points of damage.", 12);
        Assert.Single(Bars);
        Line("You slash a gnoll for 5 points of damage.", 15);
        Assert.Equal(T0.AddSeconds(14), Assert.Single(_engine.Snapshot.Timers, t => t.Text.Contains("Long")).StartedUtc);
    }

    [Fact]
    public void A_cast_that_never_lands_starts_nothing()
    {
        Line("You begin casting Lesson of the Devoted.", 0);
        Line("You have entered a new area.", 20);
        Line("Your thoughts quicken.", 21);
        Assert.Empty(Bars);
    }

    [Fact]
    public void An_ability_on_the_spells_tab_too_gets_one_bar()
    {
        var buffs = new BuffTrackerService(_spells, _engine);
        buffs.SetTrackedSpells(new[] { 6880 });
        buffs.SetOwnBarProbe(_tracker.HasActiveBarFor);
        void Both(string message, double at)
        {
            buffs.OnLine("Alba", "north", message, T0.AddSeconds(at));
            Line(message, at);
        }

        Both("You begin casting Lesson of the Devoted.", 0);
        Both("Your thoughts quicken.", 3);
        Assert.Equal(new[] { "Alba: Lesson of the Devoted (active)" }, Bars);

        _tracker.SetAbilities(Array.Empty<TrackedAbilitySetting>()); // only on the Spells tab: its bar is back
        Both("You begin casting Lesson of the Devoted.", 100);
        Both("Your thoughts quicken.", 103);
        Assert.Contains(Bars, b => b == "Alba: Lesson of the Devoted");
    }

    // ───────────── copied logs ─────────────

    [Theory]
    [InlineData("eqlog_Alba_oakwynd (1).txt", true)]
    [InlineData("eqlog_Alba_oakwynd(2).txt", true)]
    [InlineData("eqlog_Alba_oakwynd - Copy.txt", true)]
    [InlineData("eqlog_Alba_oakwynd - Copy (3).txt", true)]
    [InlineData("eqlog_Alba_oakwynd.txt", false)]
    [InlineData("eqlog_Alba_oakwynd-20231212_81116188-1.txt", false)]
    [InlineData("dbg (1).txt", false)]
    public void A_copied_log_is_not_read(string name, bool copy)
    {
        Assert.Equal(copy, Parsing.LogFileName.IsCopy(name));
        Assert.Equal(!copy && name.StartsWith("eqlog"), Parsing.LogFileName.TryParse(name, out _, out _));
    }

    [Fact]
    public void An_archived_copy_is_read_only_when_the_real_log_is_gone()
    {
        string month = Directory.CreateDirectory(Path.Combine(_dir, "Archive", "2024-01")).FullName;
        string real = Path.Combine(month, "eqlog_Alba_oakwynd.txt"), copy = Path.Combine(month, "eqlog_Alba_oakwynd (1).txt");
        File.WriteAllText(real, "x");
        File.WriteAllText(copy, "x");
        Assert.Equal(new[] { real }, Drops.ArchiveLogs.Find(new[] { _dir }).Select(f => f.Path));

        File.Delete(real);
        Assert.Equal(new[] { copy }, Drops.ArchiveLogs.Find(new[] { _dir }).Select(f => f.Path));
    }

    [Fact]
    public void What_an_older_version_read_from_a_copy_is_dropped()
    {
        string file = Path.Combine(_dir, "mobexperience.json");
        File.WriteAllText(file, """{"NoRewards":true,"Scanned":[],"Entries":[{"Server":"oakwynd (1)","Character":"Alba","Level":0,"Mob":"a rat","Kills":2,"Percent":1},{"Server":"oakwynd","Character":"Alba","Level":0,"Mob":"a rat","Kills":3,"Percent":1}]}""");
        var store = new Experience.MobExperienceStore();
        store.SetStoragePath(file);
        Assert.Equal(("Alba", "oakwynd"), store.Characters().Select(c => (c.Character, c.Server)).Single());

        string drops = Path.Combine(_dir, "drops.json");
        File.WriteAllText(drops, """{"Tag":"Alba","ReadRules":6,"Servers":["oakwynd","oakwynd (1)"],"Zones":["Here"],"Mobs":["a rat"],"Items":["Rat Tail"],"Events":[[1,1704387391,0,0,0,0,0],[1,1704387391,1,0,0,0,0]]}""");
        var table = new Drops.DropStore();
        table.SetStoragePath(drops);
        Assert.Equal(new[] { "oakwynd" }, table.Servers());
    }
}
