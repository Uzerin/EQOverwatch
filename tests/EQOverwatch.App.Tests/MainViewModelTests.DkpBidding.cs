using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Dkp;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private sealed class BidSetup
    {
        public DateTime Now = DkpNow;
        public FakeDkp Service = null!;
        public DkpViewModel D = null!;
        public int Opened, Closed;
        public List<string> Said { get; } = new();
        public List<string> Copied { get; } = new();
        public List<string> Notices { get; } = new();
        public List<object> Items { get; } = new();
        public double Dkp = 50;
        public long Unix => new DateTimeOffset(Now).ToUnixTimeSeconds() + 1000; // the service's clock is ahead

        public object Answer() => new { now = Unix, secs = 180, least = 2.0, dkp = new Dictionary<string, double> { ["Stackprime"] = Dkp }, items = Items };

        public async Task Tick(int seconds = 1)
        {
            Now = Now.AddSeconds(seconds);
            D.OnTimer();
            await D.Work;
        }
    }

    private static object BidItem(BidSetup s, long id, string name, int left, string state = "open", object? mine = null, int bids = 0, object[]? w = null, int copies = 1) =>
        new { i = id, n = name, c = copies, e = s.Unix + left, m = 2.0, by = "Testlead", s = state, b = bids, mine, w = w ?? Array.Empty<object>() };

    private static async Task<BidSetup> Bidding(string role, Action<AppSettings>? settings = null)
    {
        var s = new BidSetup();
        s.Service = new FakeDkp { State = _ => DkpGuildState(role) };
        IReadOnlyList<DkpOwnCharacter> own = new[] { new DkpOwnCharacter("Stackprime", "vaniki", "none") };
        s.D = new DkpViewModel(new DkpHost
        {
            Now = () => s.Now, Characters = () => own, Active = () => own, Folder = () => string.Empty, Confirm = (_, _) => true, Copy = s.Copied.Add, Speak = s.Said.Add, Save = () => { }, Notify = (a, _) => s.Notices.Add(a),
            ItemNames = () => new[] { "Test Blade", "Test Cloak" },
        }) { Client = new BidClient(s) };
        s.D.BidWindowRequested += () => s.Opened++;
        s.D.BidWindowDone += () => s.Closed++;
        var saved = new AppSettings { DkpGuilds = new() { new DkpGuildSetting { Id = "g1", Key = new string('k', 40), Name = "Test Guild", Server = "vaniki" } } };
        settings?.Invoke(saved);
        s.D.Restore(saved);
        await s.D.RefreshGuildCommand.ExecuteAsync(null);
        s.Closed = 0;
        return s;
    }

    private sealed class BidClient(BidSetup s) : IDkpClient
    {
        public Task<System.Text.Json.JsonElement> PostAsync(string path, DkpCaller caller, object body) => s.Service.PostAsync(path, caller, body);

        public Task<System.Text.Json.JsonElement> GetAsync(string path, DkpCaller caller) =>
            path.EndsWith("/bids") ? Task.FromResult(System.Text.Json.JsonSerializer.SerializeToElement(s.Answer())) : s.Service.GetAsync(path, caller);
    }

    [Fact]
    public async Task Linked_loot_waits_for_approval_and_its_code_in_raid_chat()
    {
        BidSetup s = await Bidding("raid");
        DkpViewModel d = s.D;
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "pull now", "raid"));
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", "group")); // not in raid chat
        d.OnChatLine(new DkpChatLine("Stackprime", "other", "", "Test Blade", "raid"));
        Assert.Empty(d.Listing);
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade Test Cloak Test Blade ", "raid"));
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "White Dragonscale Boots White Dragon Helm", "raid"));
        Assert.Equal(new[] { "Test Blade 2 3 min", "Test Cloak 1 3 min", "White Dragonscale Boots White Dragon Helm 1 3 min" }, d.Listing.Select(r => $"{r.Name} {r.Copies} {r.Time}"));
        Assert.Equal(2, s.Opened);
        Assert.Empty(s.Service.Posts);
        d.Split(d.Listing[2], "White Dragonscale Boots", "White Dragon Helm");
        d.NewItem = "Strange thing";
        d.AddToListCommand.Execute(null);
        d.RemoveFromListCommand.Execute(d.Listing[1]);
        d.Listing[0].Time = "90 s";
        d.Listing[1].Time = "5 s";
        await d.ApproveListCommand.ExecuteAsync(null);
        Assert.True(d.IsProblem);
        Assert.Empty(s.Service.Posts);
        d.Listing[1].Time = "5";
        s.Service.Answer = (path, _) => path.EndsWith("/list") ? new { ok = true, code = "K7M4Q" } : s.Answer();
        await d.ApproveListCommand.ExecuteAsync(null);
        Assert.Equal("{\"items\":[{\"n\":\"Test Blade\",\"c\":2,\"s\":90},{\"n\":\"White Dragonscale Boots\",\"c\":1,\"s\":300},{\"n\":\"White Dragon Helm\",\"c\":1,\"s\":180},{\"n\":\"Strange thing\",\"c\":1,\"s\":180}]}", s.Service.Posts[^1].Body);
        Assert.Equal("Bidding is open K7M4Q", Assert.Single(s.Copied));
        d.Listing[0].Copies = "1"; // a change after the approval needs a new one
        Assert.False(d.IsApproved);
        await d.ApproveListCommand.ExecuteAsync(null);
        s.Items.Add(BidItem(s, 1, "Test Blade", 90));
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "K7M4Q", "", "group"));
        d.OnChatLine(new DkpChatLine("Otherbox", "vaniki", "K7M4Q", "", "group"));
        await s.Tick();
        await s.Tick();
        Assert.Single(s.Service.Posts, p => p.Path == "g1/open");
        Assert.Empty(d.Listing);
        Assert.False(d.HasListing || d.IsApproved);
        Assert.Equal("Bidding is open", Assert.Single(s.Said));
    }

    [Fact]
    public async Task Raiders_bid_and_members_cannot_list()
    {
        BidSetup s = await Bidding("member", a => a.DkpBidVoice = false);
        DkpViewModel d = s.D;
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", "raid"));
        Assert.Empty(d.Listing);
        s.Service.Answer = (_, _) => s.Answer();
        s.Items.Add(BidItem(s, 1, "Test Blade", 90, copies: 2));
        d.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "K7M4Q", "", "group"));
        await s.Tick();
        Assert.Equal((1, 0), (s.Opened, s.Said.Count));
        DkpBidRow row = Assert.Single(d.BidRows);
        Assert.Equal(("Test Blade ×2", "50", "Stackprime", "Bid"), (row.Title, d.OwnDkp, d.BidAs, row.BidButton));
        Assert.True(row.IsOpen);
        await d.SendBidCommand.ExecuteAsync(row);
        row.Bid = "x";
        await d.SendBidCommand.ExecuteAsync(row);
        Assert.DoesNotContain(s.Service.Posts, p => p.Path == "g1/bid");
        row.Bid = "40";
        long ends = s.Unix + 88;
        object Item(object? mine, string state = "open", object[]? w = null) => new { i = 1, n = "Test Blade", c = 2, e = ends, m = 2.0, by = "x", s = state, b = 0, mine, w = w ?? Array.Empty<object>() };
        s.Items[0] = Item(new { n = "Stackprime", d = 40.0, low = false });
        await d.SendBidCommand.ExecuteAsync(row);
        Assert.Equal("{\"id\":1,\"name\":\"Stackprime\",\"dkp\":40,\"none\":false}", s.Service.Posts[^1].Body);
        Assert.Equal(("✓ Sent as Stackprime", "Change", "1:28", ""), (row.Note, row.BidButton, row.TimeLeft, row.Bids));
        row.Bid = "45"; // being typed while the next look comes in
        s.Items[0] = Item(new { n = "Stackprime", d = 40.0, low = true });
        s.Dkp = 12;
        await s.Tick(31);
        Assert.Equal(("45", "12"), (row.Bid, d.OwnDkp));
        Assert.True(row.IsProblem);
        row.Bid = "";
        await d.SendBidCommand.ExecuteAsync(row);
        Assert.Contains("\"none\":true", s.Service.Posts[^1].Body);
        await s.Tick(60);
        Assert.Equal(("Time is up", false, ""), (row.TimeLeft, row.IsOpen, row.Result));
        s.Items[0] = Item(null, "done", new object[] { new { n = "Testmonk", d = 31.0 } });
        await s.Tick(3);
        Assert.Equal("Testmonk won for 31 DKP", row.Note);
        Assert.Equal(0, s.Closed);
        await s.Tick(61);
        Assert.Equal(1, s.Closed);
    }

    [Fact]
    public async Task The_raid_leader_awards_what_the_list_shows()
    {
        BidSetup s = await Bidding("raid");
        DkpViewModel d = s.D;
        s.Service.Answer = (_, _) => s.Answer();
        s.Items.Add(BidItem(s, 1, "Test Blade", -5, bids: 3, w: new object[] { new { n = "Testmonk", d = 31.0 } }));
        s.Items.Add(BidItem(s, 2, "Test Cloak", -5));
        await d.RefreshGuildCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Testmonk wins for 31 DKP/3 bids/Award", "Nobody bid/0 bids/Done" }, d.BidRows.Select(r => $"{r.Result}/{r.Bids}/{r.AwardButton}"));
        await d.AwardItemCommand.ExecuteAsync(d.BidRows[0]);
        Assert.Equal("{\"id\":1,\"w\":[\"Testmonk\"]}", s.Service.Posts[^1].Body);
        Assert.Equal("Test Blade: Testmonk won for 31 DKP.", d.Status);
        await d.AddBidTimeCommand.ExecuteAsync(d.BidRows[1]);
        Assert.Equal(("g1/addtime", "{\"id\":2,\"s\":60}"), (s.Service.Posts[^1].Path, s.Service.Posts[^1].Body));
    }

    [Theory]
    [InlineData("leader", true)]
    [InlineData("officer", true)]
    [InlineData("raid", false)]
    public async Task Officers_can_delete_a_winning_bid_before_the_award(string role, bool can)
    {
        BidSetup s = await Bidding(role);
        s.Service.Answer = (_, _) => s.Answer();
        s.Items.Add(BidItem(s, 1, "Test Blade", -5, bids: 2, w: new object[] { new { n = "Testmonk", d = 31.0 } }));
        s.Items.Add(BidItem(s, 2, "Test Cloak", -5));
        s.Items.Add(BidItem(s, 3, "Test Ring", 60, bids: 2));
        await s.D.RefreshGuildCommand.ExecuteAsync(null);
        Assert.Equal(new[] { can, false, false }, s.D.BidRows.Select(r => r.CanDeleteBid));
        if (can)
        {
            s.Items[0] = BidItem(s, 1, "Test Blade", -5, bids: 1, w: new object[] { new { n = "Testbard", d = 2.0 } });
            await s.D.DeleteBid(s.D.BidRows[0], "Testmonk");
            Assert.Equal(("g1/dropbid", "{\"id\":1,\"name\":\"Testmonk\"}"), (s.Service.Posts[^1].Path, s.Service.Posts[^1].Body));
            Assert.Equal("Testbard wins for 2 DKP", s.D.BidRows[0].Result);
        }
    }

    [Fact]
    public async Task A_player_hears_once_that_their_bid_was_deleted()
    {
        BidSetup s = await Bidding("member");
        s.Items.Add(BidItem(s, 1, "Test Blade", -5, mine: new { n = "Stackprime", d = 40.0, low = false, gone = "Testofficer" }));
        await s.D.RefreshGuildCommand.ExecuteAsync(null);
        await s.D.RefreshGuildCommand.ExecuteAsync(null);
        Assert.Equal("Your bid on Test Blade was deleted", Assert.Single(s.Notices));
        Assert.Equal(("Testofficer deleted your bid.", true), (s.D.BidRows[0].Note, s.D.BidRows[0].IsProblem));
    }

    [Theory]
    [InlineData("2 min", 120)]
    [InlineData("90 s", 90)]
    [InlineData("1h", 3600)]
    [InlineData("3", 180)]
    [InlineData("10 s", null)]
    [InlineData("25 h", null)]
    [InlineData("soon", null)]
    public void Bid_times_can_be_typed(string text, int? seconds) => Assert.Equal(seconds, DkpViewModel.ReadTime(text));

    [Fact]
    public async Task Chat_lines_reach_bidding_through_the_log()
    {
        (Harness h, FakeDkp service) = DkpHarness("raid");
        using (h)
        {
            await h.Vm.Dkp.RefreshGuildCommand.ExecuteAsync(null);
            h.Pipeline.DkpChat.OnLine("Stackprime", "vaniki", "You tell your raid, 'White Dragonscale Boots'", DateTime.UtcNow);
            h.Vm.Refresh();
            Assert.Equal("White Dragonscale Boots", Assert.Single(h.Vm.Dkp.Listing).Name);
            h.Vm.Dkp.ShowBidWindow = false;
            h.Vm.Dkp.MoveBidWindow(12, 34);
            AppSettings saved = h.Saved();
            Assert.Equal((false, true, 12d, 34d), (saved.DkpBidWindow, saved.DkpBidVoice, saved.DkpBidLeft!.Value, saved.DkpBidTop!.Value));
        }
    }

    [Fact]
    public async Task Link_all_adds_every_item_and_counts_copies_over_its_lines()
    {
        BidSetup s = await Bidding("raid");
        string[] lines = { "Testguard of Piety | Testguard of Piety | Blackout | Shroud of Testing | ", "Shroud of Testing | Spell: Test Recovery | " };
        foreach (int second in new[] { 0, 30 }) // clicked again later: still the same drops
        {
            foreach (string line in lines)
            {
                s.D.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", line, "raid", DkpNow.AddSeconds(second)));
            }

            Assert.Equal(new[] { "Testguard of Piety x2", "Blackout x1", "Shroud of Testing x2", "Spell: Test Recovery x1" }, s.D.Listing.Select(r => $"{r.Name} x{r.Copies}"));
        }
    }

    [Theory]
    [InlineData(0, "", "raid", "raid chat")]
    [InlineData(1, "", "guild", "guild chat")]
    [InlineData(2, "", "group", "group chat")]
    [InlineData(3, "", "say", "/say")]
    [InlineData(4, "Officerloot:4", "officerloot", "the Officerloot channel")]
    public async Task Loot_is_read_only_where_the_raid_leader_links_it(int pick, string name, string channel, string place)
    {
        BidSetup s = await Bidding("raid");
        s.D.LinkInIndex = pick;
        s.D.LinkChannel = name;
        foreach (string other in new[] { "raid", "guild", "group", "say", "officerloot", "general" }.Where(o => o != channel))
        {
            s.D.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", other));
        }

        Assert.Equal(0, s.Opened);
        s.D.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", channel));
        Assert.Equal(1, s.Opened);
        Assert.Contains($"Paste this in {place} to", s.D.PasteText);

        var saved = new AppSettings();
        s.D.Save(saved);
        BidSetup again = await Bidding("raid", a => a.DkpGuilds = saved.DkpGuilds);
        Assert.Equal((pick, name, pick == 4), (again.D.LinkInIndex, again.D.LinkChannel, again.D.IsNamedChannel));
    }

    [Fact]
    public async Task A_chat_channel_without_a_name_reads_nothing()
    {
        BidSetup s = await Bidding("raid");
        s.D.LinkInIndex = 4;
        s.D.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", "raid"));
        s.D.OnChatLine(new DkpChatLine("Stackprime", "vaniki", "", "Test Blade", "general"));
        Assert.Equal(0, s.Opened);
        Assert.StartsWith("Type the chat channel's name", s.D.LinkHint);
    }
}
