using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.24.2: a sharing problem is tried again without restarting the app.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task A_sharing_problem_can_be_retried_from_the_light()
    {
        using var h = new Harness();
        FillDrops(h.Pipeline.Drops);
        var service = new FakeSharedDrops();
        h.Vm.UseSharedDrops = false;
        h.Vm.ShareMyDrops = false;
        h.Vm.ConfigureSharedDrops(service);
        h.Vm.ShareMyDrops = true;
        await h.Vm.SharedDropsTask;

        const string reason = "Something went wrong on the server (a database error).";
        service.UploadError = new System.Net.Http.HttpRequestException(reason, null, System.Net.HttpStatusCode.InternalServerError);
        Drop(h.Pipeline.Drops, "--You have looted a Torch from orc pawn's corpse.--", 400, "frostreaver", "Quillwick");
        await h.Vm.SyncSharedDropsNowCommand.ExecuteAsync(null);
        Assert.True(h.Vm.HasSharingProblem);
        Assert.Contains(reason, h.Vm.SharingLightTip);
        Assert.Contains("Click the light to try now.", h.Vm.SharingLightTip);

        service.UploadError = null;
        await h.Vm.RetrySharingCommand.ExecuteAsync(null);
        Assert.False(h.Vm.HasSharingProblem);
        Assert.Equal("#3FB950", h.Vm.SharingLightColor);

        await h.Vm.RetrySharingCommand.ExecuteAsync(null); // nothing to retry: no sync
        Assert.False(h.Vm.HasSharingProblem);
    }
}
