using System.Globalization;
using System.Text.Json;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.28.0: the Procs tab, spells that landed with no casting line for that player.</summary>
public class V1280ProcTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 21, 0, 0);

    private static string Line(DateTime at, string message) =>
        "[" + at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;

    private static LiveDpsTracker Tracker()
    {
        var tracker = new LiveDpsTracker();
        foreach (string name in new[] { "Stackprime", "Oodles", "Wies", "Bladeweaver" })
        {
            tracker.AddKnownPlayer(name);
        }

        return tracker;
    }

    private static void Feed(LiveDpsTracker tracker, params (string Owner, int Second, string Message)[] lines)
    {
        foreach ((string owner, int second, string message) in lines)
        {
            string line = Line(T0.AddSeconds(second), message);
            Assert.True(LogLineFormat.TryParseTimestamp(line, out DateTime ts));
            tracker.OnLogOwner(owner);
            if (CombatLineParser.TryParse(line, ts, owner, out CombatEvent e))
            {
                tracker.OnCombatEvent(e);
            }
            else
            {
                tracker.OnLogClock(ts);
                tracker.OnNonCombatMessage(line.AsSpan(LogLineFormat.MessageOffset));
            }
        }
    }

    [Fact]
    public void Spells_with_no_casting_line_are_procs_and_cast_or_sung_spells_are_not()
    {
        LiveDpsTracker tracker = Tracker();
        Feed(tracker,
            ("Stackprime", 0, "You slash a gnome for 100 points of damage."),
            ("Stackprime", 2, "You hit a gnome for 300 points of poison damage by Injection of Poison."),
            ("Stackprime", 3, "Wies begins casting Tears of Solusek."),
            ("Stackprime", 5, "Wies hit a gnome for 2000 points of fire damage by Tears of Solusek."),
            ("Stackprime", 6, "Bladeweaver begins singing Denon's Desperate Dirge."),
            ("Stackprime", 7, "Bladeweaver hit a gnome for 150 points of magic damage by Denon's Desperate Dirge."),
            ("Stackprime", 8, "You slash a gnome for 100 points of damage."),
            ("Oodles", 9, "You healed Stackprime for 200 hit points by Remote Healing Blessing."),
            ("Stackprime", 10, "You hit a gnome for 450 points of poison damage by Injection of Poison."),
            ("Stackprime", 12, "You try to slash a gnome, but miss!"),
            ("Stackprime", 13, "A gnome has been slain by Stackprime!"));

        EncounterSnapshot fight = Assert.Single(tracker.Snapshot.Completed);
        Assert.Equal(2, fight.Procs.Count);
        ProcSnapshot poison = fight.Procs.Single(p => p.Spell == "Injection of Poison");
        Assert.Equal(("Stackprime", false, 2, 750L, 450), (poison.Player, poison.IsHeal, poison.Count, poison.Total, poison.Biggest));
        Assert.Equal(12, poison.MeleeSeconds); // first swing at 0, a miss at 12
        ProcSnapshot heal = fight.Procs.Single(p => p.Spell == "Remote Healing Blessing");
        Assert.Equal(("Oodles", true, 1, 200L), (heal.Player, heal.IsHeal, heal.Count, heal.Total));
        Assert.Equal(0, heal.MeleeSeconds);
    }

    [Fact]
    public void A_lifetap_proc_shows_once_as_damage()
    {
        LiveDpsTracker tracker = Tracker();
        Feed(tracker,
            ("Stackprime", 0, "You slash a gnome for 100 points of damage."),
            ("Stackprime", 1, "You hit a gnome for 360 points of disease damage by Shroud of Death Strike."),
            ("Stackprime", 1, "You healed yourself for 0 (360) hit points by Shroud of Death Strike."),
            ("Stackprime", 2, "A gnome has been slain by Stackprime!"));

        ProcSnapshot proc = Assert.Single(Assert.Single(tracker.Snapshot.Completed).Procs);
        Assert.Equal(("Shroud of Death Strike", false, 1), (proc.Spell, proc.IsHeal, proc.Count));
    }

    [Fact]
    public void A_cast_seen_later_in_the_fight_takes_the_spell_off_the_list()
    {
        LiveDpsTracker tracker = Tracker();
        Feed(tracker,
            ("Stackprime", 0, "Wies hit a gnome for 2000 points of fire damage by Tears of Solusek."),
            ("Stackprime", 4, "Wies begins casting Tears of Solusek."),
            ("Stackprime", 6, "Wies hit a gnome for 2000 points of fire damage by Tears of Solusek."),
            ("Stackprime", 7, "A gnome has been slain by Wies!"));

        Assert.Empty(Assert.Single(tracker.Snapshot.Completed).Procs);
    }

    [Fact]
    public void Mobs_fought_at_once_add_damage_procs_and_keep_one_copy_of_heals()
    {
        var a = new[] { new ProcSnapshot("Hefty", "Call of Fire Strike", false, 3, 900, 400, 60), new ProcSnapshot("Hefty", "Lifebloom", true, 2, 500, 300, 60) };
        var b = new[] { new ProcSnapshot("Hefty", "Call of Fire Strike", false, 1, 300, 300, 50), new ProcSnapshot("Hefty", "Lifebloom", true, 2, 500, 300, 50) };
        ValueList<ProcSnapshot> together = ProcSnapshot.Simultaneous(new IReadOnlyList<ProcSnapshot>[] { a, b });
        Assert.Equal(new ProcSnapshot("Hefty", "Call of Fire Strike", false, 4, 1200, 400, 60), together[0]);
        Assert.Equal(new ProcSnapshot("Hefty", "Lifebloom", true, 2, 500, 300, 60), together[1]);

        ValueList<ProcSnapshot> sequence = ProcSnapshot.OneAfterAnother(new IReadOnlyList<ProcSnapshot>[] { a, b });
        Assert.Equal(new ProcSnapshot("Hefty", "Call of Fire Strike", false, 4, 1200, 400, 110), sequence[0]);
        Assert.Equal(new ProcSnapshot("Hefty", "Lifebloom", true, 4, 1000, 300, 110), sequence[1]);
    }

    [Fact]
    public void Picked_fights_combine_their_procs_and_saved_fights_keep_them()
    {
        EncounterSnapshot Fight(int id, int startMinute, int count) =>
            new(id, "a gnome", T0.AddMinutes(startMinute), T0.AddMinutes(startMinute + 1), 60, 1000, false,
                new[] { new ParticipantSnapshot("Stackprime", 1000, 100, 16.7, 16.7, 100, 10, 0, 1) })
            {
                Procs = ProcSnapshot.Sorted(new[] { new ProcSnapshot("Stackprime", "Injection of Poison", false, count, count * 300L, 300, 50) }),
            };

        EncounterSnapshot combined = CombinedFights.Combine(new[] { Fight(1, 0, 2), Fight(2, 5, 3) });
        Assert.Equal(new ProcSnapshot("Stackprime", "Injection of Poison", false, 5, 1500, 300, 100), Assert.Single(combined.Procs));

        EncounterSnapshot saved = Fight(3, 10, 4);
        EncounterSnapshot read = JsonSerializer.Deserialize<EncounterSnapshot>(JsonSerializer.Serialize(saved, FightCache.JsonOptions), FightCache.JsonOptions)!;
        Assert.Equal(saved.Procs, read.Procs);
        Assert.Same(EncounterSnapshot.NoProcs, FightCache.WithSharedEmpties(Fight(4, 0, 1) with { Procs = new ValueList<ProcSnapshot>(Array.Empty<ProcSnapshot>()) }).Procs);
    }
}
