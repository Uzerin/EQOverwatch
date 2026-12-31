using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.34.4: tables that update less often, the boss box, class ranks right after a kill, and pets in earlier fights.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Three_players_of_a_class_rank_apart_right_after_a_kill()
    {
        var bench = new ClassBenchmark("Vyzh`dra the Exiled", "RNG", 151, new double[] { 30, 50, 70, 90, 110, 120, 130, 140, 160 }, 0, 0,
            new[] { 188.7, 188.1, 185.8 });
        Assert.Equal("#1 RNG", bench.Badge(209.22, new[] { 205.17, 204.36 }));
        Assert.Equal("#2 RNG", bench.Badge(205.17, new[] { 209.22, 204.36 }));
        Assert.Equal("#3 RNG", bench.Badge(204.36, new[] { 209.22, 205.17 }));

        ClassBenchmark shared = bench with { TopDps = new[] { 209.2, 205.2, 204.4, 188.7 } }; // the kill is among them now: not counted twice
        Assert.Equal("#1 RNG", shared.Badge(209.22, new[] { 205.17, 204.36 }));
        Assert.Equal("#2 RNG", shared.Badge(205.17, new[] { 209.22, 204.36 }));
        Assert.Equal("#3 RNG", shared.Badge(204.36, new[] { 209.22, 205.17 }));
        Assert.Equal("#1 RNG", bench.Badge(200, new[] { 200.0 })); // a real tie shares the rank
    }

    [Fact]
    public void A_fight_in_progress_is_shown_every_five_seconds_and_a_finished_one_soon()
    {
        using var h = new Harness();
        h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", Giant, 1000, 1));
        h.Vm.Refresh();
        h.Vm.TableRefreshEvery = TimeSpan.FromSeconds(5);
        Assert.Equal(1000, Assert.Single(h.Vm.Encounters).Snapshot!.TotalDamage);

        h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", Giant, 500, 2));
        h.Vm.Refresh();
        Assert.Equal(1000, Assert.Single(h.Vm.Encounters).Snapshot!.TotalDamage); // not yet

        h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", "a gnoll", 50, 30)); // the giant fight ended
        Thread.Sleep(1100);
        h.Vm.Refresh();
        Assert.Equal(1500, h.Vm.Encounters.Single(e => e.TargetName == Giant).Snapshot!.TotalDamage);
    }

    [Fact]
    public void The_boss_picked_for_a_raid_trigger_stays_while_fights_go_on()
    {
        Exception? failed = null;
        var ui = new Thread(() =>
        {
            try
            {
                using var h = new Harness();
                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", Giant, 1000, 1));
                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", "a gnoll", 50, 30));
                h.Vm.Refresh();
                var box = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, DataContext = h.Vm };
                TextSearch.SetTextPath(box, "Name");
                box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("MobSuggestions"));
                box.SetBinding(ComboBox.TextProperty, new Binding("RaidMobName") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

                box.SelectedItem = h.Vm.MobSuggestions.Single(); // picked from the list
                Assert.Equal(Giant, h.Vm.RaidMobName);

                var list = h.Vm.MobSuggestions;
                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", "a gnoll", 60, 31)); // a fight goes on: the list stays as it is
                h.Vm.Refresh();
                Assert.Same(list, h.Vm.MobSuggestions);

                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", Giant, 900, 40)); // the gnoll fight ended
                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", "a rat", 900, 50)); // and a second giant fight
                h.Vm.Refresh();
                Assert.NotSame(list, h.Vm.MobSuggestions);
                Assert.Equal(Giant, h.Vm.RaidMobName);
                Assert.Equal(Giant, box.Text);

                box.Text = "a gn"; // typed over it
                Assert.Equal("a gn", h.Vm.RaidMobName);
                h.Vm.RaidMobBoxInUse = true;
                list = h.Vm.MobSuggestions;
                h.Pipeline.LiveDps.OnCombatEvent(Hit("Stackprime", "a bat", 900, 59));
                h.Vm.Refresh();
                Assert.Same(list, h.Vm.MobSuggestions); // left alone while the box is used
                h.Vm.RaidMobBoxInUse = false;
                h.Vm.Refresh();
                Assert.Equal("a gn", h.Vm.RaidMobName);
                Assert.Equal("a gn", box.Text);
            }
            catch (Exception ex)
            {
                failed = ex;
            }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        if (failed is not null)
        {
            ExceptionDispatchInfo.Capture(failed).Throw();
        }
    }

    [Fact]
    public void The_drop_table_waits_for_loot()
    {
        using var h = new Harness();
        var drops = h.Pipeline.Drops;
        DateTime t = DateTime.UtcNow;
        long version = drops.Version, loot = drops.LootVersion;
        drops.OnLine("Stackprime", "frostreaver", "You have slain a gnoll!", t);
        Assert.NotEqual(version, drops.Version);
        Assert.Equal(loot, drops.LootVersion);

        drops.OnLine("Stackprime", "frostreaver", "--You have looted a Gnoll Fang from a gnoll's corpse.--", t.AddSeconds(2));
        Assert.True(drops.LootVersion > loot);
        loot = drops.LootVersion;
        drops.OnLine("Stackprime", "frostreaver", "--a Gnoll Scalp was left on a gnoll's corpse.--", t.AddSeconds(3));
        Assert.True(drops.LootVersion > loot);
    }

    [Fact]
    public void The_tells_overlay_only_ticks_when_it_has_something_to_change()
    {
        DateTime now = new(2026, 12, 30, 20, 0, 0, DateTimeKind.Utc);
        var inbox = new TellInbox();
        var notices = new OverlayNoticeFeed();
        var zones = new DynamicZoneTracker();
        var vm = new TellsOverlayViewModel(inbox, () => now, notices, zones);
        int raised = 0;
        vm.Watch(() => raised++);
        vm.Tick();
        Assert.Null(vm.NextTick()); // nothing waits: no timer at all

        inbox.OnLine("Stackprime", "frostreaver", "Jannder tells you, 'hi'", now);
        Assert.Equal(1, raised);
        vm.Tick();
        TellOverlayRow row = Assert.Single(vm.Rows);
        Assert.Equal("now", row.Ago);
        Assert.Equal(TimeSpan.FromMinutes(1), vm.NextTick());
        now = now.AddMinutes(2);
        vm.Tick();
        Assert.Same(row, Assert.Single(vm.Rows)); // the row stays; only its age moved
        Assert.Equal("2m", row.Ago);

        notices.Add("roll", "Jannder rolled 88", now);
        vm.Tick();
        Assert.InRange(vm.NextTick()!.Value.TotalSeconds, 29, 31);
        zones.Join("Vex Thal", "Stackprime", now);
        vm.Tick();
        Assert.Equal(TimeSpan.FromSeconds(1), vm.NextTick());
        Assert.Equal(3, raised);
    }

    [Fact]
    public async Task A_pet_identified_later_moves_under_its_owner_in_the_earlier_fight()
    {
        using var h = new Harness((s, _) => s.HistorySightingsRead = s.ClassHistoryUncapped = true);
        h.Now = new DateTime(2026, 6, 20, 12, 0, 0);
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Logs"));
        var start = new DateTime(2026, 6, 19, 22, 1, 0);
        string At(int seconds, string text) => $"[{start.AddSeconds(seconds).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {text}";
        var lines = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            lines.Add(At(i * 2, "You slash a hill giant for 100 points of damage."));
            lines.Add(At(i * 2, "Gabartik hits a hill giant for 40 points of damage."));
            lines.Add(At(i * 2 + 1, "Magella hits a hill giant for 10 points of damage."));
        }

        lines.Add(At(20, "You have slain a hill giant!"));
        lines.Add(At(200, "You slash a mossy snail for 10 points of damage."));
        lines.Add(At(202, "You have slain a mossy snail!"));
        string log = Path.Combine(eq, "Logs", "eqlog_Kaelith_frostreaver.txt");
        File.WriteAllLines(log, lines);
        h.Pipeline.Roster.Observe("[60 Warrior] Kaelith (Human)");
        h.Pipeline.Roster.Observe("[60 Magician] Magella (Human)", "frostreaver");
        await h.Vm.ApplyEqFolderAsync(eq);
        h.Vm.Logs.AddFile(log);
        await h.Vm.StartSessionAsync();
        h.Vm.RecheckLogsCommand.Execute(null);
        await h.Vm.ReloadAllTask;
        h.Vm.Refresh();
        await h.Vm.EarlierPetsTask;
        EncounterSnapshot Giant2() => h.Pipeline.HistoricalDps.CompletedNow().Concat(h.Pipeline.LiveDps.CompletedNow()).Single(f => f.TargetName == "a hill giant");
        Assert.Equal(400, Giant2().Participants.Single(p => p.Name == "Gabartik").TotalDamage);

        h.Vm.MergePetDamage = false;
        h.Pipeline.Roster.LearnPet("Gabartik", "Magella", "frostreaver", start.AddMinutes(10));
        h.Vm.Refresh();
        await h.Vm.EarlierPetsTask;
        Assert.Contains(Giant2().Participants, p => p.Name == "Gabartik"); // merging is off: nothing moves

        h.Vm.MergePetDamage = true;
        h.Vm.Refresh();
        await h.Vm.EarlierPetsTask;
        EncounterSnapshot after = Giant2();
        Assert.DoesNotContain(after.Participants, p => p.Name == "Gabartik");
        ParticipantSnapshot owner = after.Participants.Single(p => p.Name == "Magella");
        Assert.Equal(500, owner.TotalDamage);
        Assert.Equal(400, Assert.Single(owner.PetRows).Damage);
        Assert.Equal(1500, after.TotalDamage);
        Assert.True(after.Killed);
    }
}
