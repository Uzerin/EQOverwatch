using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.24.5: the Experience tab's legacy bonus belongs to the character on its own server.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Legacy_bonus_of_a_name_on_another_server_is_not_shown()
    {
        using var h = new Harness();
        AddLog(h, "Quillwick", "frostreaver");
        AddLog(h, "Quillwick", "vaniki");
        h.Pipeline.Progress.OnLine("Quillwick", "frostreaver", "Your legacy server experience bonus for reaching the maximum level has increased to 100%!",
            new DateTime(2026, 11, 18, 19, 0, 0, DateTimeKind.Utc));

        Assert.Equal("—", h.Vm.LegacyBonusText("Quillwick", "vaniki"));
        Assert.StartsWith("100% (", h.Vm.LegacyBonusText("Quillwick", "frostreaver"));

        h.Pipeline.Experience.OnLine("Quillwick", "vaniki", "You gain experience! (2.0%)", DateTime.UtcNow);
        h.Vm.Refresh();
        var row = Assert.Single(h.Vm.ExperienceRows);
        Assert.Equal(("Quillwick", "vaniki", "—"), (row.Character, row.Server, row.LegacyBonus));
        Assert.False(h.Vm.ShowLegacyColumn);
    }
}
