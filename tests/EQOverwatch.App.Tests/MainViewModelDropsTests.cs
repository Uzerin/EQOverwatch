using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>The Drop table tab: per-server tables by mob and by item, search, stats links, and drops files.</summary>
public partial class MainViewModelTests
{
    private static readonly DateTime DropsT0 = new(2026, 11, 14, 20, 0, 0, DateTimeKind.Utc);

    private static void Drop(DropStore store, string message, int second, string server = "frostreaver", string character = "Ream") =>
        store.OnLine(character, server, message, DropsT0.AddSeconds(second));

    private static void FillDrops(DropStore store)
    {
        store.SetZoneProvider((_, _) => "Clan Crushbone");
        for (int i = 0; i < 4; i++)
        {
            Drop(store, "Orc pawn was slain by Jannder!", i * 20);
            Drop(store, "--Jannder has looted an Orc Scalp from orc pawn's corpse.--", i * 20 + 2);
        }

        Drop(store, "--Jannder has looted a Torch from orc pawn's corpse.--", 63);
        Drop(store, "Emperor Crush was slain by Jannder!", 200);
        Drop(store, "--Jannder has looted a Torch from Emperor Crush's corpse.--", 202);
        Drop(store, "--You have looted a Torch from orc pawn's corpse.--", 0, "oakwynd", "Abundance");
    }

    [Fact]
    public void The_drop_table_shows_each_mob_with_its_items_and_rates_per_server()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops);
        h.Vm.UseSharedDrops = false; // rebuilds the table

        Assert.Equal(new[] { "others", "random" }, h.Vm.DropServers);
        h.Vm.SelectedDropRow = null;
        h.Vm.SelectedDropServer = "frostreaver";
        Assert.Equal("random", h.Vm.SelectedDropServer);
        Assert.Equal(new[] { MainViewModel.AllDropZones, "Clan Crushbone" }, h.Vm.DropZones);
        // By mob: mobs alphabetical on the left; the picked mob's items on the right, highest rate first
        Assert.Equal(
            new[]
            {
                new DropRowView("Emperor Crush", "Clan Crushbone", "1", string.Empty, string.Empty, 0, true, null) { AverageCoin = "—", CoinTip = "No coin seen from this mob without a group split yet." },
                new DropRowView("orc pawn", "Clan Crushbone", "4", string.Empty, string.Empty, 0, true, null) { AverageCoin = "—", CoinTip = "No coin seen from this mob without a group split yet." },
            },
            h.Vm.DropRows);
        Assert.Equal("Emperor Crush", h.Vm.SelectedDropRow!.Name); // the first is picked, so the right side is never empty
        h.Vm.SelectedDropRow = h.Vm.DropRows[1];
        Assert.Equal(
            new[]
            {
                new DropRowView("Orc Scalp", string.Empty, string.Empty, "4", "100.0%", 60, false, "Orc Scalp", "—", "—"),
                new DropRowView("Torch", string.Empty, string.Empty, "1", "25.0%", 15, false, "Torch", "—", "—"),
            },
            h.Vm.DropDetailRows);
        Assert.Equal("Drops from orc pawn (Clan Crushbone)", h.Vm.DropDetailTitle);

        // By item: items alphabetical on the left; the mobs that drop the picked one on the right, highest rate first
        h.Vm.IsDropsByItem = true;
        Assert.Equal("Item", h.Vm.DropFirstColumn);
        Assert.Equal(new[] { "Orc Scalp", "Torch" }, h.Vm.DropRows.Select(r => r.Name));
        Assert.Equal("2", h.Vm.DropRows[1].Drops); // Torch in all
        h.Vm.SelectedDropRow = h.Vm.DropRows[1];
        Assert.Equal(new[] { "Emperor Crush", "orc pawn" }, h.Vm.DropDetailRows.Select(r => r.Name));
        Assert.Equal(new[] { "100.0%", "25.0%" }, h.Vm.DropDetailRows.Select(r => r.Rate));
        Assert.Equal("Mobs that drop Torch", h.Vm.DropDetailTitle);

        h.Vm.DropSearch = "crush";
        Assert.Equal(new[] { "Torch" }, h.Vm.DropRows.Select(r => r.Name)); // an item one of whose mobs matches

        h.Vm.SelectedDropServer = "oakwynd";
        h.Vm.DropSearch = string.Empty;
        Assert.Equal(new[] { "Torch" }, h.Vm.DropRows.Select(r => r.Name));
        Assert.Equal(new[] { "orc pawn" }, h.Vm.DropDetailRows.Select(r => r.Name));

        h.Vm.OpenItemStatsCommand.Execute("Crown of Rile");
        Assert.Equal("https://everquest.allakhazam.com/search.html?q=Crown%20of%20Rile", h.OpenedUrls.Single());
    }

    [Fact]
    public void Drops_files_are_exported_imported_and_removed_from_the_sharing_view()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops);
        h.Vm.UseSharedDrops = false;
        h.Vm.IsDropsSharing = true;
        Assert.Equal("frostreaver", h.Vm.DropExportServer);

        string file = Path.Combine(h.Dir, "drops.eqodrops");
        h.Dialogs.DropsExportPath = file;
        h.Vm.ExportDropsCommand.Execute(null);
        Assert.StartsWith("Saved drops.eqodrops: 6 drops on Frostreaver", h.Vm.DropShareStatus, StringComparison.Ordinal);

        h.Dialogs.DropsImportFile = file;
        h.Vm.ImportDropsCommand.Execute(null);
        Assert.StartsWith("Couldn't import that file: That file is your own export.", h.Vm.DropShareStatus, StringComparison.Ordinal);

        // Someone else's file.
        var friend = new DropStore();
        friend.SetTag("Kel-91B");
        friend.SetZoneProvider((_, _) => "Clan Crushbone");
        Drop(friend, "Orc pawn was slain by Kel!", 1000, character: "Kel");
        Drop(friend, "--Kel has looted a Torch from orc pawn's corpse.--", 1002, character: "Kel");
        string theirs = Path.Combine(h.Dir, "kel.eqodrops");
        friend.Export("frostreaver", theirs);
        h.Dialogs.DropsImportFile = theirs;
        h.Vm.ImportDropsCommand.Execute(null);
        Assert.Equal("Imported Kel-91B's drops on Frostreaver: 1 drops and 1 kills. A fight you both logged counts once.", h.Vm.DropShareStatus);
        Assert.StartsWith("Kel-91B on Frostreaver: 1 drops, 1 kills", h.Vm.DropImports.Single().Text, StringComparison.Ordinal);

        h.Vm.SelectedDropServer = "random";
        h.Vm.IsDropsByMob = true;
        Assert.Equal("5", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);

        h.Vm.RemoveDropImportCommand.Execute(h.Vm.DropImports.Single());
        Assert.Empty(h.Vm.DropImports);
        Assert.Equal("4", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);

        h.Vm.DropTag = "bad/tag";
        Assert.Equal("A tag is 1 to 24 letters, digits, spaces, - or _.", h.Vm.DropShareStatus);
        h.Vm.DropTag = "Guild Drops";
        Assert.Equal("Guild Drops", h.Pipeline.Drops.Tag);
    }

    private sealed class FakeSharedDrops : ISharedDropsService
    {
        /// <summary>The merged table of each server: when it was made, by how many players, and the file.</summary>
        public Dictionary<string, (long Updated, int Players, byte[] Gzip)> Merged { get; } = new();

        public long LastMerge { get; set; }

        public List<string> Calls { get; } = new();

        public List<(string Id, string Version)> Pings { get; } = new();

        public List<MergedServer> Servers { get; } = new();

        public Task<IReadOnlyList<MergedServer>> MergedServersAsync(CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<MergedServer>>(Servers.ToList());

        public Task<MergedDropsDownload?> DownloadMergedAsync(string server, long have, CancellationToken cancellation = default)
        {
            Calls.Add("merged " + server);
            if (!Merged.TryGetValue(server, out var m))
            {
                return Task.FromResult<MergedDropsDownload?>(null);
            }

            return Task.FromResult<MergedDropsDownload?>(new MergedDropsDownload(m.Updated, m.Players, have >= m.Updated ? null : m.Gzip, LastMerge));
        }

        public Exception? UploadError { get; set; }

        public Task<bool> UploadAsync(string id, string key, SharedDropsUpload upload, CancellationToken cancellation = default)
        {
            Calls.Add("put " + upload.Server);
            return UploadError is { } error ? Task.FromException<bool>(error) : Task.FromResult(true);
        }

        public Task PingAsync(string id, string version, CancellationToken cancellation = default)
        {
            Pings.Add((id, version));
            return Task.CompletedTask;
        }

        public List<(string Server, IReadOnlyList<string> Hashes)> NotMobs { get; } = new();

        public Task ReportNotMobsAsync(string server, string id, string key, IReadOnlyList<string> hashes, CancellationToken cancellation = default)
        {
            NotMobs.Add((server, hashes));
            return Task.CompletedTask;
        }
    }

    /// <summary>A merged table the service would make: orc pawn killed <paramref name="kills"/> times, with that many Orc Scalps.</summary>
    private static byte[] MergedFile(int kills)
    {
        var file = new DropStore.MergedFile
        {
            Format = "EQOverwatchDropsMerged", Version = 1, Server = "frostreaver",
            Zones = { "Clan Crushbone" }, Mobs = { "orc pawn" }, Items = { "Orc Scalp" },
            Kills = { new long[] { 0, 0, kills, 1 } }, Drops = { new long[] { 0, 0, 0, kills, 1 } },
        };
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            System.Text.Json.JsonSerializer.Serialize(gzip, file);
        }

        return buffer.ToArray();
    }

    [Fact]
    public async Task Only_everquest_live_and_tlp_servers_share_and_pool_drops()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops);
        Drop(h.Pipeline.Drops, "--You have looted a Torch from orc pawn's corpse.--", 300, "neriak", "Quillwick");
        Drop(h.Pipeline.Drops, "--You have looted a Torch from orc pawn's corpse.--", 301, "test", "Quillwick");
        var service = new FakeSharedDrops();
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        foreach (string server in new[] { "tormax", "neriak", "test" })
        {
            service.Merged[server] = (morning, 3, MergedFile(10));
            service.Servers.Add(new MergedServer(server, 3, 10));
        }

        h.Vm.UseSharedDrops = false;
        h.Vm.ShareMyDrops = false;
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.UseSharedDrops = true;
        await h.Vm.SharedDropsTask;
        h.Vm.ShareMyDrops = true;
        await h.Vm.SharedDropsTask;

        Assert.Contains("put frostreaver", service.Calls);
        Assert.DoesNotContain(service.Calls, c => c.EndsWith("neriak", StringComparison.Ordinal) || c.EndsWith(" test", StringComparison.Ordinal));
        Assert.Contains("Neriak and Test aren't supported for shared data, so their drops aren't uploaded.", h.Vm.SharedDropsStatus);
        Assert.Equal(new[] { "tormax" }, h.Vm.PoolFor("yelinak"));
        Assert.Empty(h.Vm.PoolFor("neriak"));
        Assert.Empty(h.Vm.PoolFor("test"));
        Assert.True(MainViewModel.HasNormalLoot("yelinak"));
        Assert.False(MainViewModel.HasNormalLoot("neriak"));

        h.Vm.SelectedDropServer = "neriak";
        Assert.Equal("Neriak isn't supported for shared data, so its drops aren't shared or pooled.", h.Vm.DropPoolText);

        // A server the service refuses: its own words, not "Couldn't reach".
        const string refused = "Frostreaver isn't supported for shared data, so its drops aren't uploaded.";
        service.UploadError = new System.Net.Http.HttpRequestException(refused, null, System.Net.HttpStatusCode.Forbidden);
        Drop(h.Pipeline.Drops, "--You have looted a Torch from orc pawn's corpse.--", 400, "frostreaver", "Quillwick");
        await h.Vm.SyncSharedDropsNowCommand.ExecuteAsync(null);
        Assert.Equal(refused, h.Vm.SharedDropsStatus);
    }

    [Fact]
    public async Task Players_and_pets_killed_in_the_shared_table_are_reported_as_hashes()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops);
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        var file = new DropStore.MergedFile
        {
            Format = "EQOverwatchDropsMerged", Version = 1, Server = "frostreaver",
            Zones = { "Clan Crushbone" }, Mobs = { "orc pawn", "Gobaner", "Quillwick" }, Items = { "Orc Scalp" },
            Kills = { new long[] { 0, 0, 5, 1 }, new long[] { 0, 1, 1, 1 }, new long[] { 0, 2, 1, 1 } }, Drops = { new long[] { 0, 0, 0, 5, 1 } },
        };
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            System.Text.Json.JsonSerializer.Serialize(gzip, file);
        }

        var service = new FakeSharedDrops();
        service.Merged["frostreaver"] = (morning, 3, buffer.ToArray());
        h.Pipeline.Roster.Observe("Gobaner says, 'My leader is Brannoc.'");
        h.Vm.UseSharedDrops = false;
        h.Vm.ShareMyDrops = false;
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.UseSharedDrops = true;
        await h.Vm.SharedDropsTask;
        h.Vm.ShareMyDrops = true;
        await h.Vm.SharedDropsTask;

        (string server, IReadOnlyList<string> hashes) = Assert.Single(service.NotMobs);
        Assert.Equal("frostreaver", server);
        Assert.Equal(new[] { EQOverwatch.Core.Drops.NotMobs.Hash("Gobaner") }, hashes); // the pet; Quillwick is unknown, orc pawn a mob

        await h.Vm.SyncSharedDropsNowCommand.ExecuteAsync(null);
        Assert.Single(service.NotMobs); // sent once
    }

    [Fact]
    public void Add_logs_folder_watches_every_log_in_it_and_counts_its_archives()
    {
        using var h = new Harness();
        string folder = Path.Combine(h.Dir, "OtherInstall");
        Directory.CreateDirectory(Path.Combine(folder, "Archive"));
        File.WriteAllText(Path.Combine(folder, "eqlog_Quillwick_teek.txt"), string.Empty);
        File.WriteAllText(Path.Combine(folder, "eqlog_Brannoc_vox.txt"), string.Empty);
        File.WriteAllText(Path.Combine(folder, "dbg.txt"), string.Empty);
        File.WriteAllText(Path.Combine(folder, "Archive", "2024-09Sep-23Mon-[11]eqlog_Quillwick_teek.txt"), "x");
        h.Dialogs.LogFolder = folder;

        h.Vm.AddLogFolderCommand.Execute(null);

        Assert.Contains(h.Vm.Logs, l => l.CharacterName == "Quillwick");
        Assert.Contains(h.Vm.Logs, l => l.CharacterName == "Brannoc");
        Assert.StartsWith("Added 2 logs from ", h.Vm.StatusMessage, StringComparison.Ordinal);
        Assert.EndsWith("Also reading 1 archived log for drops.", h.Vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void The_top_of_the_app_shows_the_shared_drop_table_size()
    {
        using var h = new Harness();
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        h.Pipeline.Drops.ImportMerged("frostreaver", morning, 3, MergedFile(10));
        Assert.Equal(new MergedDropsTotals(10, 10, 1), h.Pipeline.Drops.MergedTotals("frostreaver"));
        Assert.Null(h.Pipeline.Drops.MergedTotals("tormax"));

        h.Dialogs.LogFiles = new[] { h.CreateLog("Stackprime", string.Empty) };
        h.Vm.AddLogCommand.Execute(null); // a Frostreaver log: the server shown
        h.Vm.UseSharedDrops = true;
        h.Vm.Refresh();
        Assert.Equal("· Shared data: 10 kills · 10 drops · 1 item", h.Vm.SharedDropsText);

        h.Vm.UseSharedDrops = false;
        h.Vm.Refresh();
        Assert.Equal(string.Empty, h.Vm.SharedDropsText);
    }

    [Fact]
    public async Task Servers_with_normal_loot_pool_their_shared_drops()
    {
        using var h = new Harness();
        var service = new FakeSharedDrops();
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.ShareMyDrops = false;
        long morning = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        service.LastMerge = morning;
        foreach ((string server, int players, int kills) in new[] { ("tormax", 3, 10), ("yelinak", 2, 30), ("teek", 4, 50) })
        {
            service.Merged[server] = (morning, players, MergedFile(kills));
            service.Servers.Add(new MergedServer(server, players, kills));
        }

        h.Pipeline.Drops.ImportMerged("tormax", morning, 3, MergedFile(10));
        h.Pipeline.Drops.ImportMerged("teek", morning, 4, MergedFile(50));
        h.Vm.UseSharedDrops = false;
        h.Vm.UseSharedDrops = true; // picks "You and all players" and syncs
        await h.Vm.SharedDropsTask;
        Assert.Equal(new[] { MainViewModel.AllOtherServers, MainViewModel.RandomLootServers }, h.Vm.DropServers); // listed like the phone page
        h.Vm.SelectedDropServer = "tormax"; // a normal-loot server is shown under its group
        Assert.Equal(MainViewModel.AllOtherServers, h.Vm.SelectedDropServer);
        Assert.Equal("40", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills); // Tormax and Yelinak; Teek's random loot stays out
        Assert.Equal("From Tormax and Yelinak. Grey items have only dropped on servers with special loot so far.", h.Vm.DropPoolText);

        h.Vm.SelectedDropServer = "teek";
        Assert.Equal(MainViewModel.RandomLootServers, h.Vm.SelectedDropServer);
        Assert.Equal("50", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);
        Assert.Equal("From Teek. Grey mobs and items are known from other servers, not seen on these yet.", h.Vm.DropPoolText);
        Assert.Equal(new[] { "tormax", "yelinak" }, h.Vm.PoolFor("teek").Order()); // every server's known drops
        Assert.DoesNotContain("teek", h.Vm.PoolFor("tormax"));
        Assert.Equal("Normal Loot Servers", EQOverwatch.Core.Tlp.ServerNames.Display(MainViewModel.AllOtherServers));
        Assert.Equal("Teek", EQOverwatch.Core.Tlp.ServerNames.Display("teek"));
    }

    [Fact]
    public async Task Shared_drops_use_the_daily_merged_table_plus_your_own_drops_since_your_last_upload()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops); // 4 orc pawn kills of your own
        var service = new FakeSharedDrops();
        h.Vm.UseSharedDrops = false; // sharing starts on; this test switches it on itself below
        h.Vm.ShareMyDrops = false;
        h.Vm.ConfigureSharedDrops(service);

        // Today's merge (a minute ago): 10 kills by 5 other players.
        long morning = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds();
        service.LastMerge = morning;
        service.Merged["frostreaver"] = (morning, 5, MergedFile(10));

        h.Vm.UseSharedDrops = true;
        await h.Vm.SharedDropsTask;
        h.Vm.SelectedDropServer = "random";
        Assert.DoesNotContain(service.Calls, c => c.StartsWith("put", StringComparison.Ordinal)); // nothing of yours is sent
        Assert.Equal("14", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills); // the merged 10 and your own 4
        Assert.StartsWith("Shared drops from 5 players, updated today ", h.Vm.SharedDropsStatus, StringComparison.Ordinal);
        Assert.Equal(new MergedDropsInfo(morning, 5), h.Pipeline.Drops.MergedInfo("frostreaver"));

        // Sharing uploads each server's drops; your 4 kills still count on top, as the merge does not have them yet.
        h.Vm.ShareMyDrops = true;
        await h.Vm.SharedDropsTask;
        Assert.Single(service.Calls, c => c == "put frostreaver");
        Assert.Contains("put oakwynd", service.Calls);
        Assert.Equal("14", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);

        // The next merge has your upload in it: your 4 kills are not added twice, and nothing new is uploaded again.
        long next = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds();
        service.LastMerge = next;
        service.Merged["frostreaver"] = (next, 6, MergedFile(14));
        await h.Vm.SyncSharedDropsNowCommand.ExecuteAsync(null);
        Assert.Equal("14", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);
        Assert.Single(service.Calls, c => c == "put frostreaver");
        Assert.Equal(6, h.Pipeline.Drops.MergedInfo("frostreaver")!.Players);

        // Without the merged table nothing else is downloaded until after the next merge (6 hours on).
        Assert.True(MainViewModel.NextMergedCheck(next, DateTime.UtcNow) > DateTime.UtcNow.AddHours(5));
        Assert.True(MainViewModel.NextMergedCheck(next, DateTime.UtcNow) < DateTime.UtcNow.AddHours(7));
        Assert.True(MainViewModel.NextMergedCheck(DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds(), DateTime.UtcNow) <= DateTime.UtcNow.AddHours(1));

        h.Vm.ShareMyDrops = false;
        await h.Vm.SharedDropsTask;
        Assert.DoesNotContain(service.Calls, c => c.StartsWith("delete", StringComparison.Ordinal)); // what was sent stays
        Assert.StartsWith("Your drops are no longer shared", h.Vm.SharedDropsStatus, StringComparison.Ordinal);

        h.Vm.UseSharedDrops = false;
        Assert.Equal("4", h.Vm.DropRows.First(r => r.Name == "orc pawn").Kills);
    }

    [Fact]
    public async Task The_anonymous_player_count_is_sent_at_most_hourly_unless_switched_off()
    {
        using var h = new Harness();
        var service = new FakeSharedDrops();
        h.Vm.ConfigureSharedDrops(service);
        Assert.True(h.Vm.CountMeIn); // on by default

        h.Vm.Refresh();
        await h.Vm.PlayerCountTask;
        (string id, string version) = Assert.Single(service.Pings);
        Assert.Equal(EQOverwatch.Core.AppInfo.Version, version);
        Assert.InRange(id.Length, 16, 40);

        h.Vm.Refresh();
        await h.Vm.PlayerCountTask;
        Assert.Single(service.Pings); // not again within the hour

        using var off = new Harness();
        var quiet = new FakeSharedDrops();
        off.Vm.ConfigureSharedDrops(quiet);
        off.Vm.CountMeIn = false;
        off.Vm.Refresh();
        await off.Vm.PlayerCountTask;
        Assert.Empty(quiet.Pings);
    }
}
