using System.Text.Json;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>Settings › Sharing › Phone view: the sections the phone page reads.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Phone_view_sections_answer_with_an_empty_app_and_unknown_ones_are_not_found()
    {
        using var h = new Harness();
        var none = new Dictionary<string, string>();
        DateTime now = new(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);
        foreach (string section in new[] { "live", "fights", "raid", "loot", "chars" })
        {
            object? data = h.Vm.PhoneSection(section, none, now);
            Assert.NotNull(data);
            Assert.StartsWith("{", JsonSerializer.Serialize(data), StringComparison.Ordinal);
        }

        foreach (string ch in new[] { "all", "tells", "raid", "channels" })
        {
            Assert.Contains("\"rows\"", JsonSerializer.Serialize(h.Vm.PhoneSection("chat", new Dictionary<string, string> { ["ch"] = ch }, now)), StringComparison.Ordinal);
        }

        Assert.Null(h.Vm.PhoneSection("fight", new Dictionary<string, string> { ["id"] = "12345" }, now));
        Assert.Null(h.Vm.PhoneSection("fight", none, now));
        Assert.Null(h.Vm.PhoneSection("char", new Dictionary<string, string> { ["name"] = "Nobodyhere" }, now));
        Assert.Null(h.Vm.PhoneSection("settings", none, now));
        Assert.False(h.Vm.PhoneView);
        Assert.Equal(string.Empty, h.Vm.PhoneViewLink);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void Phone_view_status_gives_a_firewall_tip_until_a_phone_connects()
    {
        Assert.Contains("No phone has connected yet", EQOverwatch.App.ViewModels.MainViewModel.PhoneViewStatusText(true, false), StringComparison.Ordinal);
        Assert.Contains("Firewall", EQOverwatch.App.ViewModels.MainViewModel.PhoneViewStatusText(true, false), StringComparison.Ordinal);
        Assert.DoesNotContain("No phone", EQOverwatch.App.ViewModels.MainViewModel.PhoneViewStatusText(true, true), StringComparison.Ordinal);
        Assert.Contains("isn't on a home network", EQOverwatch.App.ViewModels.MainViewModel.PhoneViewStatusText(false, false), StringComparison.Ordinal);
    }
}
