using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.30.1: one id for everything anonymous and the player count, another for what carries names.</summary>
public partial class MainViewModelTests
{
    private sealed class FakeIdService : ISharedDropsService
    {
        public bool Ready { get; set; }

        public Exception? Error { get; set; }

        public List<(string Id, string Named, string Count)> Merges { get; } = new();

        public List<string> Pings { get; } = new();

        public Task<bool> MergeIdsAsync(string id, string key, string namedId, string namedKey, string countId, CancellationToken cancellation = default)
        {
            Merges.Add((id, namedId, countId));
            return Error is { } error ? Task.FromException<bool>(error) : Task.FromResult(Ready);
        }

        public Task<MergedDropsDownload?> DownloadMergedAsync(string server, long have, CancellationToken cancellation = default) =>
            Task.FromResult<MergedDropsDownload?>(null);

        public Task<bool> UploadAsync(string id, string key, SharedDropsUpload upload, CancellationToken cancellation = default) => Task.FromResult(true);

        public Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;

        public Task PingAsync(string id, string version, CancellationToken cancellation = default)
        {
            Pings.Add(id);
            return Task.CompletedTask;
        }
    }

    private static void OldIds(AppSettings settings, string dir)
    {
        (settings.SharedDropsId, settings.SharedDropsKey) = ("drops-id-0123456789", "drops-key");
        (settings.LevelingId, settings.LevelingKey) = ("leveling-id-0123456789", "leveling-key");
        settings.PlayerCountId = "count-id-0123456789";
    }

    [Fact]
    public async Task Three_ids_become_an_anonymous_and_a_named_one()
    {
        using var h = new Harness(OldIds);
        var service = new FakeIdService();
        h.Vm.ConfigureSharedDrops(service);

        // A service that can't do it yet: everything goes on under the old ids.
        h.Vm.Refresh();
        await h.Vm.IdMergeTask;
        await h.Vm.PlayerCountTask;
        Assert.Equal(("drops-id-0123456789", "leveling-id-0123456789", "count-id-0123456789"), service.Merges.Single());
        Assert.Equal("count-id-0123456789", service.Pings.Single());
        Assert.False(h.Vm.BuildSettings().SharingIdsMerged);

        // An answer that failed changes nothing either.
        service.Error = new System.Net.Http.HttpRequestException("down");
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.Refresh();
        await h.Vm.IdMergeTask;
        Assert.False(h.Vm.BuildSettings().SharingIdsMerged);

        service.Error = null;
        service.Ready = true;
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.Refresh();
        await h.Vm.IdMergeTask;
        AppSettings saved = h.Vm.BuildSettings();
        Assert.True(saved.SharingIdsMerged);
        Assert.Equal(("drops-id-0123456789", "leveling-id-0123456789", ""), (saved.SharedDropsId, saved.LevelingId, saved.PlayerCountId));

        // Once more for what was still on its way, then never again; the player count uses the anonymous id.
        for (int i = 0; i < 3; i++)
        {
            h.Vm.ConfigureSharedDrops(service);
            h.Vm.Refresh();
            await h.Vm.IdMergeTask;
            await h.Vm.PlayerCountTask;
        }

        Assert.Equal(4, service.Merges.Count);
        Assert.Equal("count-id-0123456789", service.Merges[^1].Count);
        Assert.Equal("drops-id-0123456789", service.Pings[^1]);
    }

    [Fact]
    public async Task A_new_install_has_nothing_to_merge_and_switched_off_sends_nothing()
    {
        using var h = new Harness();
        var service = new FakeIdService { Ready = true };
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.Refresh();
        await h.Vm.PlayerCountTask;
        Assert.Empty(service.Merges);
        AppSettings saved = h.Vm.BuildSettings();
        Assert.Equal((service.Pings.Single(), "", true), (saved.SharedDropsId, saved.PlayerCountId, saved.SharingIdsMerged));

        using var off = new Harness((settings, dir) =>
        {
            OldIds(settings, dir);
            settings.SharingDefaultsVersion = AppSettings.CurrentSharingDefaults;
            settings.AnonymousSharing = settings.CountMeIn = settings.UseSharedDrops = settings.ShareMyDrops = false;
        });
        var quiet = new FakeIdService { Ready = true };
        off.Vm.ConfigureSharedDrops(quiet);
        off.Vm.Refresh();
        await off.Vm.IdMergeTask;
        Assert.Empty(quiet.Merges);
        Assert.Empty(quiet.Pings);
    }
}
