using System.IO;
using System.Text.Json;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Dkp;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private sealed class FakeDkp : IDkpClient
    {
        public List<(string Path, DkpCaller Caller, string Body)> Posts { get; } = new();
        public Func<DkpCaller, object> State { get; set; } = _ => new { };
        public object Log { get; set; } = new { rows = Array.Empty<object>(), more = false };
        public object Changes { get; set; } = new { rows = Array.Empty<object>(), more = false };
        public Func<string, string, object> Answer { get; set; } = (_, _) => new { };

        public Task<JsonElement> PostAsync(string path, DkpCaller caller, object body)
        {
            string json = JsonSerializer.Serialize(body);
            Posts.Add((path, caller, json));
            return Task.FromResult(JsonSerializer.SerializeToElement(Answer(path, json)));
        }

        public Task<JsonElement> GetAsync(string path, DkpCaller caller) => Task.FromResult(JsonSerializer.SerializeToElement(path.Contains("/log") ? Log : path.Contains("/changes") ? Changes : State(caller)));
    }

    private static readonly DateTime DkpNow = new(2026, 12, 30, 20, 0, 5);

    private static DkpMember DkpOne(string name, string role, bool mine = false, string rank = "Member", bool alt = false, string main = "", double dkp = 0, string state = "here", bool? earns = null) =>
        new(name, 60, "Bard", rank, alt, string.Empty, main, false, dkp, 50, 40, mine, state, mine, role, earns ?? !alt);

    private static DkpState DkpGuildState(string role, params DkpMember[] more) => new("g1", "Test Guild", "vaniki", false, 7, "active", Settings: new DkpSettings(true, 60,
            new[] { new DkpValue(0, 0, 1), new DkpValue(1, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), 2) }, new Dictionary<string, string> { ["Officer"] = "officer", ["Member"] = "member" }, "Leader"),
        Members: new[] { DkpOne("Stackprime", role, mine: true, rank: "Leader", dkp: 10) }.Concat(more).ToList(), Ticks: Array.Empty<DkpTick>(), Items: Array.Empty<DkpItem>(), Code: role == "leader" ? "ABCD2345" : string.Empty);

    private static (Harness H, FakeDkp Service) DkpHarness(string role, params DkpMember[] more)
    {
        var h = new Harness((s, dir) =>
        {
            s.EqFolderPath = dir;
            s.DkpGuilds = new() { new DkpGuildSetting { Id = "g1", Key = new string('k', 40), Name = "Test Guild", Server = "vaniki", ActingAs = "Stackprime" } };
            s.DkpGuild = "g1";
        });
        h.Now = DkpNow;
        string log = Path.Combine(h.Dir, "eqlog_Stackprime_vaniki.txt");
        File.WriteAllText(log, "[Wed Dec 30 19:00:00 2026] Welcome to EverQuest!\r\n");
        h.Dialogs.LogFiles = new[] { log };
        h.Vm.AddLogCommand.Execute(null);
        var service = new FakeDkp { State = _ => DkpGuildState(role, more) };
        h.Vm.SetDkpClient(service);
        return (h, service);
    }

    private static string DkpDump(Harness h, string name, DateTime taken, DateTime? changed = null, params string[] lines)
    {
        string file = $"{name}-{taken:yyyyMMdd-HHmmss}.txt", path = Path.Combine(h.Dir, file);
        File.WriteAllLines(path, lines);
        File.SetLastWriteTime(path, changed ?? taken.AddMilliseconds(300));
        File.AppendAllText(Path.Combine(h.Dir, "eqlog_Stackprime_vaniki.txt"), $"[{taken.ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] Outputfile Complete: {file}\r\n");
        return file;
    }

    [Fact]
    public async Task A_raid_dump_becomes_a_tick_only_for_those_who_may_award_it()
    {
        foreach ((string role, int expected) in new[] { ("raid", 0), ("officer", 1), ("leader", 1), ("member", 0) })
        {
            (Harness h, FakeDkp service) = DkpHarness(role, DkpOne("Testraider", "member"));
            using (h)
            {
                service.Answer = (_, _) => new { ok = true, players = 2, dkp = 2, left = 1 };
                DkpViewModel d = h.Vm.Dkp;
                await d.RefreshGuildCommand.ExecuteAsync(null);
                service.Posts.Clear(); // the new expansions
                d.OnFileWritten("Stackprime", DkpDump(h, "RaidRoster_vaniki", DkpNow, null, "1\tStackprime\t60\tWarrior\tRaid Leader", "1\tTestraider\t60\tBard\t", "1\tStranger\t60\tBard\t"));
                await d.Work;
                Assert.Equal(expected, d.PendingTicks.Count);
                Assert.Empty(service.Posts);
                if (expected == 0)
                {
                    continue;
                }

                Assert.Equal(2, d.PendingTicks[0].InGuild);
                Assert.Equal(2, d.PendingTicks[0].Dkp); // the second expansion's value
                await d.AwardCommand.ExecuteAsync(d.PendingTicks[0]);
                Assert.Equal("g1/tick", Assert.Single(service.Posts).Path);
                Assert.Equal("Stackprime", service.Posts[0].Caller.ActingAs);
                Assert.Empty(d.PendingTicks);
            }
        }
    }

    [Fact]
    public async Task Edited_dumps_are_not_used_and_dumps_two_minutes_apart_are_one_tick()
    {
        (Harness h, _) = DkpHarness("officer", DkpOne("Testraider", "member"));
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            d.OnFileWritten("Stackprime", DkpDump(h, "RaidRoster_vaniki", DkpNow, DkpNow.AddMinutes(1), "1\tStackprime\t60\tWarrior\tRaid Leader"));
            await d.Work;
            Assert.Empty(d.PendingTicks);
            Assert.True(d.IsProblem);
            foreach ((int seconds, string[] names) in new[] { (300, new[] { "Stackprime" }), (360, new[] { "Stackprime", "Testraider" }), (400, new[] { "Stackprime" }) })
            {
                d.OnFileWritten("Stackprime", DkpDump(h, "RaidRoster_vaniki", DkpNow.AddSeconds(seconds), null, names.Select(n => $"1\t{n}\t60\tBard\t").ToArray()));
                await d.Work;
            }

            Assert.Equal(2, Assert.Single(d.PendingTicks).InGuild);
        }
    }

    [Fact]
    public async Task A_guild_dump_is_sent_only_by_officers()
    {
        foreach ((string role, int sent) in new[] { ("officer", 1), ("raid", 0), ("member", 0) })
        {
            (Harness h, FakeDkp service) = DkpHarness(role);
            using (h)
            {
                service.Answer = (_, _) => new { members = 1, added = 0, changed = 0, missing = 0, problem = "", leader = "" };
                string row = "Stackprime\t60\tWarrior\tLeader\t\t12/30/26\tPlane of Knowledge\thi\t\toff\toff\t0\t\t";
                h.Vm.Dkp.OnFileWritten("Stackprime", DkpDump(h, "Test Guild_vaniki", DkpNow, null, row));
                await h.Vm.Dkp.Work;
                Assert.Equal(sent, service.Posts.Count(p => p.Path == "g1/dump"));
            }
        }
    }

    [Fact]
    public async Task Own_alts_show_whether_they_are_linked_and_the_note_to_copy()
    {
        (Harness h, _) = DkpHarness("leader", DkpOne("Ream", "member", mine: true, alt: true), DkpOne("Oodles", "member", mine: true, alt: true, main: "Stackprime"), DkpOne("Testgone", "member", state: "missing"));
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.True(d.IsLeader);
            Assert.Equal("✓ Alt of Stackprime", d.OwnRows.Single(r => r.Name == "Oodles").Status);
            DkpOwnRow ream = d.OwnRows.Single(r => r.Name == "Ream");
            d.CopyNoteCommand.Execute(ream);
            Assert.Equal("Alt - Stackprime", h.Clipboard.Texts[^1]);
            Assert.Equal("Ream", Assert.Single(d.UnlinkedAlts).Name);
            Assert.Equal("Testgone", Assert.Single(d.Missing).Name);
            Assert.DoesNotContain("ABCD", d.InviteCodeText);
            Assert.Equal("Alt of Stackprime", Assert.Single(d.Members, m => m.Name == "Oodles").NameTip);
            d.Acting = "Ream";
            Assert.False(d.IsLeader);
            Assert.False(d.CanRaid);
        }
    }

    [Fact]
    public async Task Won_items_go_to_the_service_and_the_guild_and_tab_are_remembered()
    {
        (Harness h, FakeDkp service) = DkpHarness("raid");
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            (d.Winner, d.ItemName, d.ItemDkp) = ("Stackprime", "Test Blade", "abc");
            await d.AddItemCommand.ExecuteAsync(null);
            Assert.Empty(service.Posts);
            d.ItemDkp = "5";
            await d.AddItemCommand.ExecuteAsync(null);
            Assert.Equal("{\"name\":\"Stackprime\",\"item\":\"Test Blade\",\"dkp\":5}", Assert.Single(service.Posts).Body);
            Assert.Empty(d.ItemName);
            h.Vm.SelectedRaidTab = MainViewModel.DkpRaidTab;
            AppSettings saved = h.Saved();
            Assert.Equal("g1", Assert.Single(saved.DkpGuilds!).Id);
            Assert.Equal(MainViewModel.DkpRaidTab, saved.LastRaidTab);
            using var again = new Harness((s, _) => { s.LastRaidTab = MainViewModel.DkpRaidTab; });
            Assert.Equal(MainViewModel.DkpRaidTab, again.Vm.SelectedRaidTab);
        }
    }

    [Fact]
    public async Task Joining_needs_the_code_once_and_asks_for_the_ticked_characters()
    {
        (Harness h, FakeDkp service) = DkpHarness("member");
        using (h)
        {
            string ream = Path.Combine(h.Dir, "eqlog_Ream_vaniki.txt");
            File.WriteAllText(ream, "[Wed Dec 30 19:00:00 2026] Welcome to EverQuest!\r\n");
            h.Dialogs.LogFiles = new[] { ream };
            h.Vm.AddLogCommand.Execute(null);
            DkpViewModel d = h.Vm.Dkp;
            service.Answer = (_, body) => body.Contains("look") ? new { id = "g2", name = "Other Guild", server = "vaniki", test = false, names = new[] { "Stackprime", "Ream" } } : new { id = "g2", status = "waiting" };
            service.State = _ => new DkpState("g2", "Other Guild", "vaniki", false, 1, "waiting");
            d.JoinCode = "abcd-2345";
            await d.FindGuildCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "Ream", "Stackprime" }, d.JoinCharacters.Select(c => c.Name));
            d.JoinCharacters[0].IsChosen = false;
            await d.JoinCommand.ExecuteAsync(null);
            Assert.Equal("{\"code\":\"abcd-2345\",\"names\":[\"Stackprime\"]}", service.Posts[^1].Body);
            Assert.Equal(service.Posts[0].Caller.Key, service.Posts[^1].Caller.Key);
            Assert.Equal("g2", d.SelectedGuild!.Guild.Id);
            Assert.True(d.IsNotIn);
            Assert.Contains("Waiting", d.Status);
            Assert.Equal(2, h.Saved().DkpGuilds!.Count);
        }
    }

    [Fact]
    public async Task Every_member_sees_the_shared_history()
    {
        (Harness h, FakeDkp service) = DkpHarness("member", DkpOne("Testraider", "member", dkp: -3));
        using (h)
        {
            long t = new DateTimeOffset(DkpNow).ToUnixTimeSeconds();
            service.Log = new
            {
                more = true,
                rows = new object[]
                {
                    new { i = 9, t, n = "Testraider", d = -10.0, r = "counted twice", by = "Testleader", k = "adjust", at = 0, w = Array.Empty<string>(), u = false },
                    new { i = 8, t, n = "", d = 0.0, r = "Settings changed: {x:1} DKP per tick from 1 to 2", by = "Testleader", k = "guild", at = 0, w = Array.Empty<string>(), u = false },
                    new { i = 7, t, n = "", d = 2.0, r = "Raid tick", by = "Testofficer", k = "award", at = t - 60, w = new[] { "Stackprime", "Testraider", "Testbox" }, z = new[] { "Testbox" }, u = false },
                },
            };
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Empty(d.GuildLog);
            d.InnerTab = DkpViewModel.HistoryTab;
            await d.Work;
            Assert.Equal(new[] { "Testraider", "", "3 characters" }, d.GuildLog.Select(r => r.Who));
            Assert.Equal("Correction: counted twice", d.GuildLog[0].What);
            Assert.Contains("Classic DKP per tick from 1 to 2", d.GuildLog[1].What);
            Assert.Equal("Stackprime, Testraider. Without DKP: Testbox", d.GuildLog[2].Names);
            Assert.True(d.HasOlder);
            await d.ShowOlderCommand.ExecuteAsync(null);
            Assert.Equal(6, d.GuildLog.Count);
            Assert.True(d.Members.Single(m => m.Name == "Testraider").IsBelowZero);
        }
    }

    [Fact]
    public async Task The_leader_ticks_who_earns_dkp_without_the_list_jumping()
    {
        DkpMember box = DkpOne("Testbox", "member", alt: true, main: "Testraider", dkp: 30);
        (Harness h, FakeDkp service) = DkpHarness("leader", box, DkpOne("Testraider", "member", dkp: 4), DkpOne("Testloose", "member", alt: true), DkpOne("Testgone", "member", dkp: 3, state: "left"));
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "Stackprime", "Testraider", "Testbox", "Testgone", "Testloose" }, d.Members.Select(m => m.Name));
            Assert.Equal(new bool?[] { true, true, false, null, false }, d.Members.Select(m => m.Mark?.On));
            Assert.True(d.Members[2].IsUnderMain);
            Assert.Null(d.Members[2].Dkp); // shares its main's

            IReadOnlyList<DkpMemberRow> rows = d.Members;
            service.State = _ => DkpGuildState("leader", box with { Earns = true }, DkpOne("Testraider", "member", dkp: 4), DkpOne("Testloose", "member", alt: true), DkpOne("Testgone", "member", dkp: 3, state: "left"));
            await d.SetEarnsCommand.ExecuteAsync(rows[2].Mark);
            Assert.Equal("g1/earn", service.Posts[^1].Path);
            Assert.Equal("{\"name\":\"Testbox\",\"on\":true}", service.Posts[^1].Body);
            Assert.Same(rows, d.Members);
            Assert.True(rows[2].Mark!.On);

            // Refused: the box goes back.
            int raised = 0;
            rows[2].Mark!.PropertyChanged += (_, _) => raised++;
            service.Answer = (_, _) => throw new DkpRefusedException("Only the guild leader can do that.", 403);
            await d.SetEarnsCommand.ExecuteAsync(rows[2].Mark);
            Assert.True(rows[2].Mark!.On && raised > 0 && d.IsProblem);

            d.MemberFilter = "testbox";
            Assert.Equal(new[] { "Testraider", "Testbox" }, d.Members.Select(m => m.Name));
        }
    }

    [Theory]
    [InlineData(true, "Raid tick 8:00 PM: +")]
    [InlineData(false, "Not counted")]
    [InlineData(true, "Raid tick 8:00 PM: no DKP", true)]
    public async Task A_new_tick_says_whether_you_were_counted(bool counted, string title, bool idle = false)
    {
        var notices = new List<string>();
        long t = new DateTimeOffset(DkpNow).ToUnixTimeSeconds();
        DkpTick Tick(long id) => new(id, t, 2, "Testofficer", 1, counted ? new[] { "Stackprime", "Testraider" } : new[] { "Testraider" }, false, idle ? new[] { "Stackprime" } : null);
        DkpState state = DkpGuildState("member", DkpOne("Testraider", "member"));
        var service = new FakeDkp { State = _ => state with { Ticks = new[] { Tick(1) } } };
        IReadOnlyList<DkpOwnCharacter> own = new[] { new DkpOwnCharacter("Stackprime", "vaniki", "none") };
        var d = new DkpViewModel(new DkpHost
        {
            Now = () => DkpNow.AddMinutes(4), Characters = () => own, Active = () => own, Folder = () => string.Empty, Confirm = (_, _) => true, Copy = _ => { }, Speak = _ => { }, Save = () => { },
            Notify = (a, _) => notices.Add(a), Raids = _ => new[] { new DkpRaid("Stackprime", DkpNow.AddHours(-1), new[] { "Testraider" }) },
        }) { Client = service };
        d.Restore(new AppSettings { DkpGuilds = new() { new DkpGuildSetting { Id = "g1", Key = new string('k', 40), Name = "Test Guild", Server = "vaniki" } } });
        await d.RefreshGuildCommand.ExecuteAsync(null);
        Assert.Empty(notices); // ticks from before the first look are not news
        service.State = _ => state with { Rev = 8, Ticks = new[] { Tick(2), Tick(1) } };
        await d.RefreshGuildCommand.ExecuteAsync(null);
        await d.RefreshGuildCommand.ExecuteAsync(null);
        Assert.StartsWith(title.Replace("8:00 PM", DkpNow.ToString("t", System.Globalization.CultureInfo.CurrentCulture)), Assert.Single(notices));
    }

    private static DkpLeaderChange DkpAsk(bool isNew, string to, bool can, string said = "", string[]? no = null, int n = 3) =>
        new(isNew, n, "Oldboss", false, to, "Offone", no ?? Array.Empty<string>(), can, said);

    [Fact]
    public async Task Members_confirm_who_leads_a_new_guild()
    {
        DkpMember[] others = { DkpOne("Bossman", "leader", rank: "King"), DkpOne("Offtwo", "officer"), DkpOne("Offone", "officer"), DkpOne("Ticker", "raid") };
        (Harness h, FakeDkp service) = DkpHarness("member", others);
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            DkpLeaderChange? change = DkpAsk(true, "Bossman", true);
            service.State = _ => DkpGuildState("member", others) with { Change = change };
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Equal("Is this right for Test Guild?", d.ConfirmTitle);
            Assert.Equal(new[] { "Bossman", "Offone, Offtwo", "Ticker" }, d.ConfirmLines.Select(l => l.Names));
            Assert.Equal("Another member has to confirm this. Ticks and bidding start after that.", d.ConfirmProgress);
            Assert.True(d.CanSayYes && d.CanSayNo && !d.CanStopChange && !d.CanPretendConfirm);
            Assert.Empty(d.LeaderChangeText);
            change = null;
            await d.SayYesCommand.ExecuteAsync(null);
            Assert.Equal(("g1/confirm", "{\"ok\":true,\"n\":3}"), (service.Posts[^1].Path, service.Posts[^1].Body));
            Assert.Empty(d.ConfirmTitle);
            Assert.False(d.CanSayYes || d.CanSayNo);
        }
    }

    [Fact]
    public async Task The_leader_cannot_confirm_and_hears_what_is_wrong()
    {
        (Harness h, FakeDkp service) = DkpHarness("leader");
        using (h)
        {
            DkpViewModel d = h.Vm.Dkp;
            var ranks = new[] { new DkpRankAsk("Officer", "Council", 2, "officer") };
            service.State = _ => DkpGuildState("leader") is var s ? s with { Change = DkpAsk(true, "Stackprime", false, no: new[] { "Offone" }), Settings = s.Settings! with { Asks = ranks } } : s;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.False(d.CanSayYes || d.CanSayNo);
            Assert.Contains("Not right, says Offone.", d.ConfirmProgress);
            Assert.Equal("2 members of the rank Officer are Council now. Is Council the same rank with a new name? Officer may act as Officer; until you answer, Council acts as Member.", Assert.Single(d.RankAsks).Text);
            await d.SameRankCommand.ExecuteAsync(d.RankAsks[0]);
            Assert.Equal(("g1/rank", "{\"name\":\"Council\",\"same\":true}"), (service.Posts[^1].Path, service.Posts[^1].Body));
        }
    }

    [Fact]
    public async Task An_officer_names_the_new_leader()
    {
        DkpMember[] others = { DkpOne("Oldboss", "leader", rank: "Member") with { Joined = true }, DkpOne("Newboss", "member", rank: "Leader") with { Joined = true }, DkpOne("Stranger", "member") };
        foreach (string role in new[] { "officer", "member" })
        {
            (Harness h, FakeDkp service) = DkpHarness(role, others);
            using (h)
            {
                DkpViewModel d = h.Vm.Dkp;
                service.State = _ => DkpGuildState(role, others) is var s ? s with { Change = DkpAsk(false, string.Empty, false), Members = s.Members!.Select(m => m.IsMine ? m with { Rank = "Officer" } : m).ToList() } : s;
                await d.RefreshGuildCommand.ExecuteAsync(null);
                Assert.Empty(d.ConfirmTitle);
                Assert.Equal(role == "officer", d.LeaderChangeText.Length > 0);
                Assert.Equal(role == "officer" ? new[] { "Newboss", "Oldboss", "Stackprime" } : Array.Empty<string>(), d.NewLeaderChoices);
                if (role == "officer")
                {
                    Assert.Equal("Newboss", d.NewLeader);
                    await d.NameLeaderCommand.ExecuteAsync(null);
                    Assert.Equal(("g1/newleader", "{\"name\":\"Newboss\"}"), (service.Posts[^1].Path, service.Posts[^1].Body));
                }
            }
        }
    }

    [Fact]
    public void Any_rank_names_work_when_creating_a_guild()
    {
        (Harness h, _) = DkpHarness("member");
        using (h)
        {
            DkpDump(h, "Test Guild_vaniki", DkpNow, null, DkpDumpLine("Stackprime", "No One"), DkpDumpLine("Offone", "Officer"), DkpDumpLine("Offtwo", "Officer"), DkpDumpLine("Capone", "Raid Leader"), DkpDumpLine("Otherone", "Guild Leader"));
            DkpViewModel d = h.Vm.Dkp;
            d.ReadDumpChoices();
            Assert.Equal("Stackprime", d.CreateAs);
            Assert.Equal(new[] { ("Officer", 2, "Officer"), ("Raid Leader", 1, "Raid Leader"), ("Guild Leader", 1, "Member") }, d.CreateRanks.Select(r => (r.Rank, r.Members, r.Role)));
        }
    }

    private static void AddOwn(Harness h, params string[] names)
    {
        foreach (string name in names)
        {
            string log = Path.Combine(h.Dir, $"eqlog_{name}_vaniki.txt");
            File.WriteAllText(log, "[Wed Dec 30 19:00:00 2026] Welcome to EverQuest!\r\n");
            h.Dialogs.LogFiles = new[] { log };
            h.Vm.AddLogCommand.Execute(null);
        }
    }

    [Fact]
    public async Task Typed_settings_stay_until_saved_and_only_the_changed_ones_are_sent()
    {
        (Harness h, FakeDkp service) = DkpHarness("leader", DkpOne("Offone", "officer", rank: "Officer"), DkpOne("Testraider", "member"));
        using (h)
        {
            DkpState state = DkpGuildState("leader", DkpOne("Offone", "officer", rank: "Officer"), DkpOne("Testraider", "member"));
            List<DkpValue> values = DkpText.WithNewExpansions(state.Settings!.Values, "vaniki", DkpNow)!;
            state = state with { Settings = state.Settings with { Values = values } };
            service.State = _ => state;
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Empty(service.Posts); // every expansion is there
            Assert.False(d.SettingsUnsaved);
            d.ShareAlts = false;
            d.Values[1].Minimum = "4";
            d.Ranks.Single(r => r.Rank == "Member").Role = "Raid Leader";
            Assert.True(d.SettingsUnsaved);
            DkpValueRow row = d.Values[1];

            // a dump, and another PC changed the reminder
            state = state with { Rev = 8, Settings = state.Settings with { Interval = 45 } };
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Same(row, d.Values[1]);
            Assert.Equal((false, "4", "45", "Raid Leader"), (d.ShareAlts, d.Values[1].Minimum, d.Interval, d.Ranks.Single(r => r.Rank == "Member").Role));
            Assert.True(d.SettingsUnsaved);

            service.Answer = (_, body) => body.Contains("look") ? new { split = new[] { new { n = "Main", rows = new[] { new { n = "Main", e = 300, p = 75, s = 60, d = 240 }, new { n = "Box", e = 100, p = 25, s = 20, d = 80 }, new { n = "Bot", e = 0, p = 0, s = 0, d = 0 } } } } } : new { };
            IReadOnlyList<DkpSplitRow>? shown = null;
            d.ConfirmSplit = rows => { shown = rows; return false; };
            await d.SaveSettingsCommand.ExecuteAsync(null);
            Assert.Equal(new[] { ("Main", 400.0, 320.0), ("Main", 300, 240), ("Box", 100, 80) }, shown!.Select(r => (r.Name, r.Earned, r.Dkp)));
            Assert.Single(service.Posts); // only the look
            Assert.True(d.SettingsUnsaved);

            d.ConfirmSplit = _ => { state = state with { Rev = 9, Settings = state.Settings! with { Share = false } }; return true; };
            await d.SaveSettingsCommand.ExecuteAsync(null);
            string sent = service.Posts[^1].Body;
            Assert.Contains("\"share\":false", sent);
            Assert.Contains("\"ranks\":{\"Member\":\"raid\"}", sent);
            Assert.Contains("\"m\":4", sent);
            Assert.DoesNotContain("interval", sent);
            Assert.DoesNotContain("\"bid\"", sent);
            Assert.False(d.SettingsUnsaved);
        }
    }

    [Fact]
    public async Task The_guild_leaders_app_adds_new_expansions_once()
    {
        foreach ((string role, int sent) in new[] { ("leader", 1), ("officer", 0) })
        {
            (Harness h, FakeDkp service) = DkpHarness(role);
            using (h)
            {
                await h.Vm.Dkp.RefreshGuildCommand.ExecuteAsync(null);
                await h.Vm.Dkp.RefreshGuildCommand.ExecuteAsync(null);
                Assert.Equal(sent, service.Posts.Count(p => p.Path == "g1/settings" && p.Body.Contains("\"values\"")));
            }
        }
    }

    [Fact]
    public async Task A_pc_naming_someones_character_can_be_another_player()
    {
        (Harness h, FakeDkp service) = DkpHarness("leader", DkpOne("Songs", "member", mine: true));
        using (h)
        {
            service.State = _ => DkpGuildState("leader", DkpOne("Songs", "member", mine: true)) with { Waiting = new[] { new DkpWaiting("w1", new[] { "Songs" }, 1, false, true, false, 0, new[] { "Songs" }, true), new DkpWaiting("w2", new[] { "Newone" }, 1, false, false, false, 0) } };
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Equal(new[] { (true, "My Other PC"), (false, "Approve") }, d.Waiting.Select(w => (w.CanPart, w.SameLabel)));
            await d.ApproveApartCommand.ExecuteAsync(d.Waiting[0]);
            Assert.Equal("{\"id\":\"w1\",\"apart\":true}", service.Posts[^1].Body);
            await d.ApproveCommand.ExecuteAsync(d.Waiting[0]);
            Assert.Equal("{\"id\":\"w1\"}", service.Posts[^1].Body);
        }
    }

    [Fact]
    public async Task A_character_new_in_the_guild_is_offered_until_answered()
    {
        (Harness h, FakeDkp service) = DkpHarness("member", DkpOne("Ream", "") with { Joined = false }, DkpOne("Oodles", "") with { Joined = false }, DkpOne("Songs", "member") with { Joined = true });
        using (h)
        {
            AddOwn(h, "Ream", "Songs");
            service.Answer = (_, _) => new { added = 0, waiting = 1 };
            DkpViewModel d = h.Vm.Dkp;
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Contains("Ream is in the guild", d.OfferText); // not Oodles (not yours) nor Songs (joined elsewhere)
            await d.AcceptOfferCommand.ExecuteAsync(null);
            Assert.Equal("{\"names\":[\"Ream\"]}", service.Posts[^1].Body);
            d.DeclineOfferCommand.Execute(null);
            await d.RefreshGuildCommand.ExecuteAsync(null);
            Assert.Empty(d.OfferText);
            Assert.Equal(new[] { "Ream" }, h.Saved().DkpGuilds![0].NotAdded);
        }
    }

    [Fact]
    public async Task Characters_of_another_pc_are_left_out_when_creating()
    {
        (Harness h, FakeDkp service) = DkpHarness("member");
        using (h)
        {
            AddOwn(h, "Ream", "Songs");
            DkpDump(h, "Test Guild_vaniki", DkpNow, null, DkpDumpLine("Stackprime", "Leader"), DkpDumpLine("Ream", "Member"), DkpDumpLine("Songs", "Officer"));
            DkpViewModel d = h.Vm.Dkp;
            d.ReadDumpChoices();
            Assert.Equal(new[] { "Ream", "Songs" }, d.CreateOthers.Select(c => c.Name));
            d.CreateOthers[1].IsChosen = false;
            service.Answer = (_, _) => new { id = "g9", problem = "" };
            await d.CreateCommand.ExecuteAsync(null);
            Assert.Contains("\"names\":[\"Stackprime\",\"Ream\"]", service.Posts.Single(p => p.Path == "create").Body);
        }
    }

    [Fact]
    public async Task The_export_has_everything_and_can_be_imported_again()
    {
        foreach (bool leader in new[] { true, false })
        {
            (Harness h, FakeDkp service) = DkpHarness(leader ? "leader" : "member", DkpOne("Ream", "member", alt: true, main: "Stackprime"), DkpOne("Testraider", "member", dkp: 4.5), DkpOne("Testgone", "member", state: "left", dkp: 9));
            using (h)
            {
                long t = new DateTimeOffset(DkpNow).ToUnixTimeSeconds();
                service.Log = new { rows = new[] { new { i = 3, t, n = "", d = -2.0, r = "", by = "Offone", k = "delete", at = t - 50, w = new[] { "Stackprime" }, u = false }, new { i = 2, t, n = "", d = 2.0, r = "", by = "Offone", k = "award", at = t - 50, w = new[] { "Stackprime" }, u = false } }, more = false };
                service.Changes = new { rows = new object[] { new { i = 1, t, n = "Testraider", d = -5.0, r = "Won Test Blade", by = "Offone", k = "item", item = "Test Blade", u = true } }, more = false };
                DkpViewModel d = h.Vm.Dkp;
                await d.RefreshGuildCommand.ExecuteAsync(null);
                Assert.Equal("Test Guild_vaniki DKP 2026-12-30.xlsx", d.ExportName);
                string path = Path.Combine(h.Dir, "out.xlsx");
                await d.ExportAsync(path);
                Assert.False(d.IsProblem, d.Status);
                using FileStream file = File.OpenRead(path);
                Assert.Equal(new[] { ("Stackprime", 10.0), ("Testraider", 4.5) }, DkpText.ParseBalances(Workbook.ReadFirstSheet(file)));
                file.Position = 0;
                using var zip = new System.IO.Compression.ZipArchive(file);
                string Part(string name) => new StreamReader(zip.GetEntry(name)!.Open()).ReadToEnd();
                Assert.Equal(leader, Part("xl/workbook.xml").Contains("\"Settings\""));
                Assert.Contains(">Yes<", Part("xl/worksheets/sheet4.xml")); // the tick was deleted
                Assert.Contains("Test Blade", Part("xl/worksheets/sheet5.xml"));
                Assert.DoesNotContain("ABCD2345", string.Concat(zip.Entries.Select(e => Part(e.FullName))));
                d.CopyBalancesCommand.Execute(null);
                Assert.Equal("Name\tDKP\r\nStackprime\t10\r\nTestraider\t" + 4.5.ToString(System.Globalization.CultureInfo.CurrentCulture) + "\r\n", h.Clipboard.Texts[^1]);
            }
        }
    }

    private static string DkpDumpLine(string name, string rank) => string.Join("\t", new[] { name, "60", "Warrior", rank, "", "12/23/26", "", "", "", "off", "off", "0", "", "", "" });
}
