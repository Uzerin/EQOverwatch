using EQOverwatch.Core.ResourceHunter;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.24.4: a character name used on two servers only counts as active on the server it's played on.</summary>
public partial class MainViewModelTests
{
    private sealed class AaZoneService : IResourceHunterService
    {
        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<ResourceFinding> findings, CancellationToken cancellation = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<ResourceZoneBonus>> SharedAsync(string server, string day, CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<ResourceZoneBonus>>(Array.Empty<ResourceZoneBonus>());

        public Task<IReadOnlyList<ResourceZoneBonus>> WebsiteAsync(string server, string day, CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<ResourceZoneBonus>>(new[] { new ResourceZoneBonus("Karnor's Castle", ResourceBonus.Aa, ResourceBonusSource.Website, 0, 46, 60) });

        public Task<IReadOnlyList<ResourceZoneBonus>> WebsiteDayAsync(string server, string day, CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<ResourceZoneBonus>>(Array.Empty<ResourceZoneBonus>());
    }

    [Theory]
    [InlineData("vaniki", false)]
    [InlineData("frostreaver", true)]
    public async Task Bonus_alerts_only_count_a_shared_name_on_the_server_it_is_played_on(string playedOn, bool alerted)
    {
        using var h = new Harness();
        AddLog(h, "Quillwick", "frostreaver");
        AddLog(h, "Quillwick", "vaniki");
        h.Pipeline.Roster.Observe("[55 Wizard] Quillwick (Gnome)", "frostreaver");
        h.Pipeline.Roster.Observe("[20 Wizard] Quillwick (Gnome)", "vaniki");
        h.Vm.ResourceHunterNotices = true;
        h.Vm.ConfigureResourceHunter(new AaZoneService());
        DateTime now = DateTime.UtcNow;
        h.Pipeline.Activity.OnLogLine("Quillwick", playedOn, now);

        await h.Vm.RunResourceHunterAsync(new[] { ("", "frostreaver") }, now);

        bool shown = h.Pipeline.Notices.Current(now.AddSeconds(1)).Any(n => n.Text.Contains("Karnor's Castle", StringComparison.Ordinal));
        Assert.Equal(alerted, shown);
    }

    [Fact]
    public void Last_line_is_kept_per_server_for_a_shared_name()
    {
        var activity = new EQOverwatch.Core.Pipeline.CharacterActivityService();
        DateTime now = DateTime.UtcNow;
        activity.OnLogLine("Quillwick", "frostreaver", now.AddHours(-3));
        activity.OnLogLine("Quillwick", "vaniki", now);
        Assert.Equal(now.AddHours(-3), activity.LastLineOn("Quillwick", "frostreaver"));
        Assert.Equal(now, activity.LastLineOn("Quillwick", "VANIKI"));
        Assert.Equal(DateTime.MinValue, activity.LastLineOn("Quillwick", "teek"));
        Assert.Equal(now, activity.LastLineOn("Quillwick", null));
    }
}
