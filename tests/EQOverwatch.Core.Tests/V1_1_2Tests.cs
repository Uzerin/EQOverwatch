using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Pipeline;
using Xunit;

namespace EQOverwatch.Core.Tests;

[Collection("HistoryThrottle")]
public class V1_1_2Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqo112-" + Guid.NewGuid().ToString("N"));

    public V1_1_2Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        HistoryThrottle.Busy = null;
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Old_history_waits_while_a_fight_is_in_progress()
    {
        bool fighting = true;
        HistoryThrottle.PollEvery = TimeSpan.FromMilliseconds(20);
        HistoryThrottle.Busy = () => fighting;
        Task<int> reading = HistoryThrottle.Run(() =>
        {
            HistoryThrottle.Wait();
            return 1;
        });

        await Task.Delay(150);
        Assert.False(reading.IsCompleted);
        fighting = false;
        Assert.Equal(1, await reading.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_combat_clock_notes_live_combat()
    {
        var clock = new LiveCombatClock();
        Assert.False(clock.InCombat(TimeSpan.FromSeconds(15)));
        clock.OnCombatEvent(default);
        Assert.True(clock.InCombat(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void Reading_only_recent_days_keeps_older_drops_and_does_not_upload_everything_again()
    {
        string log = Path.Combine(_dir, "eqlog_Ream_frostreaver.txt");
        File.WriteAllLines(log, new[]
        {
            "[Mon Sep 23 20:00:00 2024] You have entered Befallen.",
            "[Mon Sep 23 20:00:30 2024] You have slain a decaying skeleton!",
            "[Mon Sep 23 20:00:31 2024] --You have looted a Bone Chip from a decaying skeleton's corpse.--",
            "[Wed May 27 12:50:00 2026] You have entered Clan Crushbone.",
            "[Wed May 27 12:53:20 2026] Orc pawn was slain by Jannder!",
            "[Wed May 27 12:53:22 2026] --Jannder has looted a Torch from orc pawn's corpse.--",
        });

        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Live zone");
        store.SetStoragePath(Path.Combine(_dir, "drops.json"));
        Assert.True(store.ScanLog(log, "Ream", "frostreaver"));
        SharedDropsUpload all = store.ExportShared("frostreaver")!;
        store.RecordSharedUpload("frostreaver", DateTime.UtcNow, all.Through);

        string key = DropStore.LogKeyFor("Ream", "frostreaver");
        Assert.True(store.ScanLog(log, "Ream", "frostreaver", key, new DateTime(2026, 5, 1)));
        Assert.Equal(2, store.Table("frostreaver", true).Count); // the 2024 skeleton is still there
        Assert.Equal("Clan Crushbone", store.Table("frostreaver", true).Single(r => r.Mob == "orc pawn").Zone);
        Assert.False(store.UploadsAll("frostreaver")); // nothing new was found
    }
}
