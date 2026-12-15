using System.Globalization;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.RaidLink;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.24.0: Slow % from a caster's own slows, and the Raid Link (keys, reports, who is linked, merged parses).</summary>
public sealed class V1240Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqc1240-" + Guid.NewGuid().ToString("N"));

    public V1240Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Stamp(DateTime t) => "[" + t.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] ";

    private static readonly SpellInfo Insects = new(1, "Turgur's Insects", "You feel drowsy.", " yawns.", "You feel less drowsy.", 3000, 1, 60, 360,
        TimerOverlayCategory.Debuffs, EffectIds: new[] { 11, 12 });

    private static readonly SpellInfo Haste = new(2, "Quickness", "You feel quick.", " feels quick.", "You slow down.", 3000, 1, 60, 360,
        TimerOverlayCategory.Buffs, EffectIds: new[] { 11 });

    [Fact]
    public void Only_detrimental_attack_speed_spells_are_slows()
    {
        Assert.True(DpsTrackerService.IsSlow(Insects));
        Assert.False(DpsTrackerService.IsSlow(Haste));
    }

    [Fact]
    public async Task Slow_percent_is_kept_for_the_casters_own_slows_only()
    {
        var t0 = new DateTime(2026, 12, 1, 20, 0, 0);
        var shaman = new List<string>();
        var warrior = new List<string>();
        for (int s = 0; s <= 60; s += 2)
        {
            warrior.Add(Stamp(t0.AddSeconds(s)) + "You slash a werebat for 100 points of damage.");
            shaman.Add(Stamp(t0.AddSeconds(s)) + "You strike a werebat for 20 points of damage.");
            if (s == 10)
            {
                shaman.Add(Stamp(t0.AddSeconds(10)) + "You begin casting Turgur's Insects.");
            }
            else if (s == 12)
            {
                shaman.Add(Stamp(t0.AddSeconds(12)) + "a werebat yawns.");
                warrior.Add(Stamp(t0.AddSeconds(12)) + "a werebat yawns."); // seen from another log: not the warrior's slow
            }
            else if (s == 40)
            {
                shaman.Add(Stamp(t0.AddSeconds(40)) + "Your Turgur's Insects spell has worn off of a werebat.");
            }
            else if (s == 42)
            {
                shaman.Add(Stamp(t0.AddSeconds(42)) + "You begin casting Turgur's Insects.");
            }
            else if (s == 44)
            {
                shaman.Add(Stamp(t0.AddSeconds(44)) + "Your target resisted the Turgur's Insects spell.");
                shaman.Add(Stamp(t0.AddSeconds(44)) + "a werebat yawns."); // another shaman's slow right after the resist
            }
        }

        string shamanLog = Path.Combine(_dir, "eqlog_Shamy_frostreaver.txt");
        string warriorLog = Path.Combine(_dir, "eqlog_Tankard_frostreaver.txt");
        File.WriteAllLines(shamanLog, shaman);
        File.WriteAllLines(warriorLog, warrior);
        var tracker = new LiveDpsTracker { SpellLookup = name => name == Insects.Name ? Insects : null };
        tracker.AddKnownPlayer("Shamy");
        tracker.AddKnownPlayer("Tankard");
        await new HistoricalLogImporter(tracker).ImportAsync(new[] { shamanLog, warriorLog }, null, null);

        EncounterSnapshot fight = Assert.Single(tracker.Snapshot.All);
        ParticipantSnapshot shamy = Assert.Single(fight.Participants, p => p.Name == "Shamy");
        SlowStat slow = Assert.IsType<SlowStat>(shamy.Slow);
        Assert.Equal(28.0, slow.Seconds, 3);
        Assert.Equal(100.0 * 28 / 60, slow.Percent, 3);
        Assert.Equal(12.0, slow.FirstSeconds, 3);
        Assert.Equal(1, slow.Landed);
        Assert.Equal(46.67.ToString("0.00", CultureInfo.CurrentCulture) + "%", shamy.SlowText);
        Assert.Equal("Turgur's Insects · landed 0:12 in · slowed 0:28 of 1:00", slow.Tip(fight.DurationSeconds));
        Assert.Null(Assert.Single(fight.Participants, p => p.Name == "Tankard").Slow);
        Assert.Equal("Shamy", Assert.Single(fight.Slows).Name);
    }

    [Fact]
    public async Task A_slow_on_the_pull_counts_even_when_the_caster_does_no_damage()
    {
        var t0 = new DateTime(2026, 12, 1, 20, 0, 0);
        var shaman = new List<string>
        {
            Stamp(t0) + "You begin casting Turgur's Insects.",
            Stamp(t0.AddSeconds(3)) + "A werebat yawns.",
        };
        var warrior = new List<string>();
        for (int s = 10; s <= 40; s += 2)
        {
            warrior.Add(Stamp(t0.AddSeconds(s)) + "You slash a werebat for 100 points of damage.");
        }

        string shamanLog = Path.Combine(_dir, "eqlog_Shamy_frostreaver.txt");
        string warriorLog = Path.Combine(_dir, "eqlog_Tankard_frostreaver.txt");
        File.WriteAllLines(shamanLog, shaman);
        File.WriteAllLines(warriorLog, warrior);
        var tracker = new LiveDpsTracker { SpellLookup = name => name == Insects.Name ? Insects : null };
        tracker.AddKnownPlayer("Shamy");
        tracker.AddKnownPlayer("Tankard");
        await new HistoricalLogImporter(tracker).ImportAsync(new[] { shamanLog, warriorLog }, null, null);

        EncounterSnapshot fight = Assert.Single(tracker.Snapshot.All);
        Assert.DoesNotContain(fight.Participants, p => p.Name == "Shamy");
        CasterSlow slow = Assert.Single(fight.Slows);
        Assert.Equal(("Shamy", 100.0, 0.0), (slow.Name, slow.Slow.Percent, slow.Slow.FirstSeconds));
    }

    [Fact]
    public void Raid_link_keys_are_found_in_any_chat_line_and_typed_by_hand()
    {
        string key = RaidLinkKey.New();
        Assert.Equal(8, key.Length);
        Assert.Equal(key, RaidLinkKey.Find($"Vanozza tells the guild, 'raid tonight {RaidLinkKey.Token(key)}'"));
        Assert.Equal(key, RaidLinkKey.Find($"You tell your raid, '{RaidLinkKey.Token(key)}'"));
        Assert.Null(RaidLinkKey.Find("Vanozza tells the raid, '{EQO:LINK:short}'"));
        Assert.Equal("7KQ4M2XD", RaidLinkKey.Parse("7kq4-m2xd"));
        Assert.Equal("7KQ4M2XD", RaidLinkKey.Parse("/rsay {EQO:LINK:7KQ4M2XD}"));
        Assert.Null(RaidLinkKey.Parse("7KQ4-M2X0")); // 0 is not in a key
        Assert.Equal("7KQ4-M2XD", RaidLinkKey.Display("7KQ4M2XD"));
        Assert.Equal(40, RaidLinkKey.Room("7KQ4M2XD").Length);
        Assert.NotEqual(RaidLinkKey.Room("7KQ4M2XD"), RaidLinkKey.Room("7KQ4M2XE"));
        Assert.Equal(RaidLinkKey.Member("7KQ4M2XD", "Ream"), RaidLinkKey.Member("7KQ4M2XD", "ream"));
    }

    [Fact]
    public void The_line_sink_keeps_keys_raid_changes_and_camps()
    {
        var sink = new RaidLinkLineSink();
        DateTime now = DateTime.UtcNow;
        sink.OnLine("Ream", "Vanozza tells General:1, '{EQO:LINK:7KQ4M2XD}'", now);
        sink.OnLine("Ream", "You tell your raid, '{EQO:LINK:7KQ4M2XD}'", now);
        sink.OnLine("Ream", "You have joined the raid.", now);
        sink.OnLine("Ream", "You slash a werebat for 10 points of damage.", now);
        sink.OnLine("Ream", "It will take you about 30 seconds to prepare your camp.", now);
        RaidLinkLine[] lines = sink.Lines.ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal(("7KQ4M2XD", "Vanozza"), (lines[0].Key, lines[0].Speaker));
        Assert.Equal("Ream", lines[1].Speaker);
        Assert.Null(lines[2].Key);
    }

    [Fact]
    public void Characters_leave_the_link_when_they_leave_the_raid_camp_or_go_quiet()
    {
        var t = new DateTime(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);
        var link = new RaidLinkSession("7KQ4M2XD", t, "Vanozza");
        link.Add("Stackprime", t);
        link.Add("Ream", t);
        link.OnLine("Myriad", "You have joined the raid.", t);
        Assert.Equal(new[] { "Myriad", "Ream", "Stackprime" }, link.Characters);

        Assert.Equal("Ream", link.OnLine("Ream", "You were removed from the raid.", t.AddMinutes(1)));
        Assert.False(link.Has("Ream"));

        // A camp broken off by playing on keeps the character; a finished camp takes it out.
        link.OnLine("Myriad", "It will take you about 30 seconds to prepare your camp.", t.AddMinutes(2));
        link.Seen("Myriad", t.AddMinutes(2).AddSeconds(50));
        Assert.Empty(link.Tick(t.AddMinutes(3)));
        link.OnLine("Myriad", "It will take you about 30 seconds to prepare your camp.", t.AddMinutes(4));
        link.Seen("Myriad", t.AddMinutes(4).AddSeconds(25));
        Assert.Empty(link.Tick(t.AddMinutes(4).AddSeconds(30)));
        Assert.Equal(new[] { "Myriad" }, link.Tick(t.AddMinutes(4).AddSeconds(41)));

        // A disconnect: an hour without a line.
        link.Seen("Stackprime", t.AddMinutes(5));
        Assert.Empty(link.Tick(t.AddMinutes(64)));
        Assert.Equal(new[] { "Stackprime" }, link.Tick(t.AddMinutes(65)));
        Assert.True(link.IsEmpty);
    }

    private static ParticipantSnapshot Dealt(string name, long damage, double seconds) =>
        new(name, damage, 0, damage / seconds, damage / seconds, 100, 10, 0, 1.0);

    private static EncounterSnapshot Fight(DateTime start, DateTime end, bool killed, params ParticipantSnapshot[] rows) =>
        new(1, "Thall Va Xakra", start, end, (end - start).TotalSeconds, rows.Sum(r => r.TotalDamage), false, rows,
            new[] { new DamageTakenSnapshot("Tankard", 5000, 100, 50, 300) }, Killed: killed,
            Healing: new[] { new HealingSnapshot("Mendalot", 4000, 0, 0, 10, 600, 40, "Complete Heal") });

    [Fact]
    public void Reports_round_trip_only_with_the_key()
    {
        var t = new DateTime(2026, 12, 1, 21, 0, 0);
        var report = new RaidLinkReport(RaidLinkReport.CurrentVersion, "app1", new List<string> { "Ream" }, 37, DateTime.UtcNow, -300,
            new List<EncounterSnapshot> { RaidLinkReport.Trim(Fight(t, t.AddSeconds(100), true, Dealt("Ream", 15400, 100))) });
        byte[] sealedReport = report.Pack("7KQ4M2XD");

        RaidLinkReport opened = Assert.IsType<RaidLinkReport>(RaidLinkReport.Unpack("7KQ4M2XD", sealedReport));
        Assert.Equal(15400, Assert.Single(Assert.Single(opened.Fights).Participants).TotalDamage);
        Assert.Equal(37, opened.Connected);
        Assert.Null(RaidLinkReport.Unpack("7KQ4M2XE", sealedReport));
        Assert.Equal("Ream", RaidLinkReport.OpenName("7KQ4M2XD", RaidLinkReport.SealName("7KQ4M2XD", "Ream")));
    }

    [Fact]
    public void Merged_fights_use_each_linked_characters_own_log_and_one_shared_length()
    {
        var start = new DateTime(2026, 12, 1, 21, 0, 0);
        var end = start.AddSeconds(100);

        // This PC (Stackprime) saw Ream do 12,000; Ream's own log has 15,400. Bobb isn't linked: the most any log saw wins.
        EncounterSnapshot local = Fight(start, end, true, Dealt("Stackprime", 20000, 100), Dealt("Ream", 12000, 100), Dealt("Bobb", 3000, 100));
        EncounterSnapshot mine = local;
        EncounterSnapshot reams = Fight(start.AddSeconds(-5), end.AddSeconds(2), true, Dealt("Ream", 15400, 105), Dealt("Stackprime", 18000, 105), Dealt("Bobb", 3500, 105));
        var store = new RaidLinkStore();
        store.Add(new RaidLinkReport(1, "me", new List<string> { "Stackprime" }, 3, DateTime.UtcNow, 0, new List<EncounterSnapshot> { mine }), TimeSpan.Zero);
        store.Add(new RaidLinkReport(1, "ream", new List<string> { "Ream" }, 3, DateTime.UtcNow, 0, new List<EncounterSnapshot> { reams }), TimeSpan.Zero);

        IReadOnlyList<RaidLinkFight> copies = store.Find(local);
        Assert.Equal(2, copies.Count);
        EncounterSnapshot merged = RaidLinkMerger.Merge(local, copies);

        Assert.Equal(start.AddSeconds(-5), merged.StartTime);
        Assert.Equal(105.0, merged.DurationSeconds, 3);
        Assert.Equal(new[] { ("Stackprime", 20000L), ("Ream", 15400L), ("Bobb", 3500L) }, merged.Participants.Select(p => (p.Name, p.TotalDamage)));
        Assert.Equal(15400 / 105.0, merged.Participants[1].ScaledDps, 6);
        Assert.Equal(38900, merged.TotalDamage);
        Assert.Equal((2, 3), (merged.RaidLinkReported, merged.RaidLinkExpected));
        Assert.Contains("From their own logs: Ream, Stackprime", merged.RaidLinkTip, StringComparison.Ordinal);

        // A fight with the same name 10 minutes later isn't the same fight.
        Assert.Empty(store.Find(local with { EndTime = end.AddMinutes(10) }));
    }

    [Fact]
    public void Reports_from_another_time_zone_line_up_and_a_resend_replaces_the_fight()
    {
        var start = new DateTime(2026, 12, 1, 21, 0, 0);
        var store = new RaidLinkStore();

        // Sent from UTC-5 at 21:00 local; this PC is UTC-8, where that is 18:00.
        var theirs = Fight(start, start.AddSeconds(60), true, Dealt("Ream", 6000, 60));
        store.Add(new RaidLinkReport(1, "ream", new List<string> { "Ream" }, 2, DateTime.UtcNow, -300, new List<EncounterSnapshot> { theirs }), TimeSpan.FromHours(-8));
        EncounterSnapshot local = Fight(start.AddHours(-3), start.AddHours(-3).AddSeconds(60), true, Dealt("Stackprime", 9000, 60));
        Assert.Single(store.Find(local));

        long version = store.Version;
        store.Add(new RaidLinkReport(1, "ream", new List<string> { "Ream" }, 2, DateTime.UtcNow, -300,
            new List<EncounterSnapshot> { Fight(start, start.AddSeconds(61), true, Dealt("Ream", 6100, 61)) }), TimeSpan.FromHours(-8));
        Assert.NotEqual(version, store.Version);
        Assert.Equal(6100, Assert.Single(Assert.Single(store.Find(local)).Fight.Participants).TotalDamage);

        string path = Path.Combine(_dir, "raidlink.json.gz");
        store.Save(path);
        var loaded = new RaidLinkStore();
        loaded.Load(path);
        Assert.Equal(1, loaded.Count);
        Assert.True(loaded.Mentions("thall va xakra"));
        Assert.True(loaded.HasKill("Thall Va Xakra", start.AddHours(-3).AddSeconds(61)));
    }

    [Fact]
    public void The_servers_answer_is_read()
    {
        RaidLinkExchange answer = Assert.IsType<RaidLinkExchange>(HttpRaidLinkClient.Parse(
            "{\"members\":[{\"m\":\"abc\",\"n\":\"c2VhbGVk\"}],\"reports\":[{\"s\":7,\"d\":\"AQID\"},{\"s\":8,\"d\":\"not base64!\"}],\"next\":8}"));
        Assert.Equal("abc", Assert.Single(answer.Members).Member);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(answer.Reports).Data);
        Assert.Equal(8, answer.Next);
    }
}
