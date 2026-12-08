using System.Globalization;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class FightCacheTests
{
    private static readonly DateTime Start = new(2026, 3, 4, 20, 0, 0);

    private static EncounterSnapshot Fight(string mob, DateTime start, int seconds = 20, int hit = 100)
    {
        var tracker = new LiveDpsTracker();
        tracker.BeginBatch();
        for (int t = 0; t <= seconds; t += 4)
        {
            tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(t), CombatEventKind.Damage, "Pecos", mob, hit, DamageKind.Melee, "slash"));
        }

        tracker.OnCombatEvent(new CombatEvent(start.AddSeconds(seconds), CombatEventKind.Death, "Pecos", mob, 0, DamageKind.None, null));
        tracker.EndBatch();
        return tracker.Snapshot.Completed[0];
    }

    private static string Key(EncounterSnapshot f) =>
        string.Join("|", f.TargetName, f.StartTime.ToString("O", CultureInfo.InvariantCulture), f.EndTime.ToString("O", CultureInfo.InvariantCulture),
            f.TotalDamage, f.Killed, f.IsSummary, string.Join(",", f.Participants.Select(p => p.Name + ":" + p.TotalDamage)));

    [Fact]
    public void Saved_fights_and_marks_come_back_the_same()
    {
        string path = Path.Combine(Path.GetTempPath(), "fights-" + Guid.NewGuid().ToString("N") + ".json.gz");
        try
        {
            EncounterSnapshot full = Fight("a frost giant", Start);
            EncounterSnapshot summary = FightCache.Summarize(Fight("a snow orc", Start.AddMinutes(5)));
            var marks = new Dictionary<string, LogMark> { [@"C:\Logs\eqlog_Pecos_frostreaver.txt"] = new(1234, Start.AddHours(1)) };
            FightCache.Save(path, new FightCacheData(new[] { full, summary }, marks, new Dictionary<string, DateTime?> { ["x"] = null }));

            FightCacheData? back = FightCache.Load(path);

            Assert.NotNull(back);
            Assert.Equal(new[] { Key(full), Key(summary) }, back.Fights.Select(Key));
            Assert.Equal(full.Timeline, back.Fights[0].Timeline);
            Assert.Equal(full.Participants[0].Attacks, back.Fights[0].Participants[0].Attacks);
            Assert.Equal(new LogMark(1234, Start.AddHours(1)), back.Marks[@"c:\logs\EQLOG_PECOS_frostreaver.txt"]);
            Assert.True(back.Pending!.ContainsKey("x"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_summary_keeps_the_totals_and_drops_the_hits()
    {
        EncounterSnapshot full = Fight("a frost giant", Start);
        EncounterSnapshot summary = FightCache.Summarize(full);

        Assert.True(summary.IsSummary);
        Assert.Equal(full.TotalDamage, summary.TotalDamage);
        Assert.Equal(full.Participants.Select(p => (p.Name, p.TotalDamage)), summary.Participants.Select(p => (p.Name, p.TotalDamage)));
        Assert.All(summary.Participants, p => Assert.Null(p.Attacks));
        Assert.Null(summary.Timeline);
        Assert.Same(summary, FightCache.Summarize(summary));
    }

    [Fact]
    public void A_missing_or_broken_file_loads_as_nothing()
    {
        string path = Path.Combine(Path.GetTempPath(), "fights-" + Guid.NewGuid().ToString("N") + ".json.gz");
        Assert.Null(FightCache.Load(path));
        File.WriteAllText(path, "not gzip");
        try
        {
            Assert.Null(FightCache.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_fight_read_again_is_kept_once_and_the_fuller_copy_wins()
    {
        var tracker = new HistoricalDpsTracker { AppendImports = true };
        EncounterSnapshot fight = Fight("a frost giant", Start);
        tracker.Restore(new[] { FightCache.Summarize(fight), Fight("a snow orc", Start.AddMinutes(5)) });
        tracker.Restore(new[] { fight });

        Assert.Equal(2, tracker.Snapshot.Completed.Count);
        Assert.False(tracker.Snapshot.Completed.Single(f => f.TargetName == "a frost giant").IsSummary);
    }

    [Fact]
    public void Fights_ending_from_a_point_are_taken_out_to_be_read_again()
    {
        var tracker = new HistoricalDpsTracker { AppendImports = true };
        tracker.Restore(new[] { Fight("a frost giant", Start), Fight("a snow orc", Start.AddMinutes(5)) });

        IReadOnlyList<EncounterSnapshot> removed = tracker.RemoveEndingFrom(Start.AddMinutes(1));

        Assert.Equal("a snow orc", Assert.Single(removed).TargetName);
        Assert.Equal("a frost giant", Assert.Single(tracker.Snapshot.Completed).TargetName);
    }

    // ───────────────────────────── what to read again ─────────────────────────────

    private static LogFileState State(string path, long size, DateTime first, DateTime last) =>
        new(path, "pecos|frostreaver", size, first, last);

    [Fact]
    public void An_unchanged_log_is_not_read()
    {
        var marks = new Dictionary<string, LogMark>(StringComparer.OrdinalIgnoreCase) { ["a"] = new(100, Start) };
        RecheckPlan plan = LogRecheck.Plan(marks, new[] { State("a", 100, Start.AddDays(-9), Start) });

        Assert.Null(plan.From);
        Assert.Empty(plan.Since);
    }

    [Fact]
    public void A_log_that_grew_is_read_from_a_little_before_where_it_stopped()
    {
        var marks = new Dictionary<string, LogMark>(StringComparer.OrdinalIgnoreCase) { ["a"] = new(100, Start) };
        RecheckPlan plan = LogRecheck.Plan(marks, new[] { State("a", 500, Start.AddDays(-9), Start.AddHours(2)) });

        Assert.Equal(Start - LogRecheck.Overlap, plan.From);
        Assert.Equal(Start - LogRecheck.Overlap, plan.Since["a"]);
    }

    [Fact]
    public void A_new_log_is_read_whole_and_a_log_kept_small_is_not_read_again()
    {
        var marks = new Dictionary<string, LogMark>(StringComparer.OrdinalIgnoreCase) { ["a"] = new(900, Start) };
        RecheckPlan plan = LogRecheck.Plan(marks, new[]
        {
            State("a", 300, Start.AddDays(-20), Start), // its oldest lines went to the archive
            State("archive", 600, Start.AddDays(-90), Start.AddDays(-21)), // those lines, read before
            new LogFileState("b", "oodles|frostreaver", 50, Start.AddDays(-2), Start.AddDays(-1)),
        });

        Assert.Equal(Start.AddDays(-2), plan.From);
        Assert.Equal(new[] { "b" }, plan.Since.Keys);
        Assert.Null(plan.Since["b"]);
        Assert.Equal(300, plan.Marks["a"].Size);
        Assert.True(plan.Marks.ContainsKey("archive"));
    }

    [Fact]
    public void The_first_and_last_line_times_are_found()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqlog_Pecos_frostreaver-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllLines(path, new[]
            {
                "[Wed Mar 04 20:00:00 2026] Welcome to EverQuest!",
                "[Wed Mar 04 20:05:00 2026] You slash a snow orc for 10 points of damage.",
                string.Empty,
            });

            LogFileState state = LogRecheck.Read(path, "pecos|frostreaver");

            Assert.Equal(Start, state.First);
            Assert.Equal(DateTime.ParseExact("2026-03-04 20:05", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), state.Last);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
