using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Maps;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static (Harness H, string Log) HousekeepingHarness()
    {
        var h = new Harness();
        string log = h.CreateLog("Stackprime",
            "[Mon Aug 03 20:00:00 2026] You have entered Befallen.",
            "[Sat Oct 24 20:00:00 2026] You have entered Lavastorm.");
        h.Dialogs.LogFiles = new[] { log };
        h.Vm.AddLogCommand.Execute(null);
        return (h, log);
    }

    [Fact]
    public async Task Keeping_logs_small_moves_older_months_while_everquest_is_closed()
    {
        (Harness h, string log) = HousekeepingHarness();
        using (h)
        {
            h.Dialogs.ConfirmAnswer = false;
            h.Vm.LogHousekeeping = true;
            Assert.False(h.Vm.LogHousekeeping); // asked first; declined
            h.Dialogs.ConfirmAnswer = true;
            h.Vm.LogHousekeeping = true;
            Assert.True(h.Vm.LogHousekeeping);

            h.Vm.IsEverQuestRunning = () => false;
            await h.Vm.StartSessionAsync();

            Assert.Single(File.ReadAllLines(log));
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(log)!, "Archive", "2026-08", Path.GetFileName(log))));
            Assert.Equal("2026-10", h.Saved().LogHousekeepingMonth);
        }
    }

    [Fact]
    public async Task Keeping_logs_small_waits_while_everquest_is_open()
    {
        (Harness h, string log) = HousekeepingHarness();
        using (h)
        {
            h.Dialogs.ConfirmAnswer = true;
            h.Vm.LogHousekeeping = true;
            h.Vm.IsEverQuestRunning = () => true;
            await h.Vm.StartSessionAsync();

            Assert.Equal(2, File.ReadAllLines(log).Length);
        }
    }

    [Fact]
    public void Best_mobs_for_an_item_opens_the_drop_table_by_item()
    {
        using var h = new Harness();
        h.Vm.BestMobsForCommand.Execute(new LootLineRow("Oct 26 12:00", "Rusty Dagger", "Quillwick", "a gnoll", string.Empty));

        Assert.True(h.Vm.IsDropsByItem);
        Assert.Equal("Rusty Dagger", h.Vm.DropSearch);
        Assert.Equal(MainViewModel.DropTableTab, h.Vm.SelectedLootTab);
    }

    [Fact]
    public void The_clock_overlay_shows_norrath_time_once_set()
    {
        var clock = new NorrathClock();
        var now = new DateTime(2026, 11, 28, 20, 0, 0, DateTimeKind.Utc);
        var vm = new ClockOverlayViewModel(clock, () => now);
        vm.Tick();
        Assert.Equal("Type /time in game", vm.Phase);

        clock.OnLine("Ream", "Game Time: Sunday, September 15, 3180 - 9 PM", now);
        vm.Tick();
        Assert.Equal(("9:00 PM", "Night", true), (vm.Time, vm.Phase, vm.IsNight));
    }
}
