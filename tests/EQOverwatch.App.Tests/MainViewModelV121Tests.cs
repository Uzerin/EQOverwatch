using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_chain_settings_take_the_first_clerics_call_and_check_a_line()
    {
        using var h = new Harness();
        Assert.Equal("1-1-1", h.Vm.ChainFirstCall); // the old 3-3-3 style carries over

        h.Vm.ChainFirstCall = "AAA";
        Assert.Equal("{L}{L}{L}", h.Vm.ChainPositionTagFormat);
        Assert.Contains("1st AAA · 2nd BBB · 3rd CCC · 4th DDD", h.Vm.ChainListensFor);

        h.Vm.ChainTestLine = "Brannoc tells the raid, 'CCC CAST NOW'";
        Assert.Equal("✓ That calls position 3.", h.Vm.ChainTestResult);

        h.Vm.ChainFirstCall = "go";
        Assert.Equal("{L}{L}{L}", h.Vm.ChainPositionTagFormat); // a call without a 1 or an A is not taken
        Assert.NotEqual(string.Empty, h.Vm.ChainTagError);
        Assert.Equal("{L}{L}{L}", h.Saved().ChChain.PositionTagFormat);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void Chain_calls_can_be_listened_for_in_auction_and_joined_channels()
    {
        using var h = new Harness();
        Assert.Equal(new[] { "Raid" }, h.Vm.ChainBuiltInChannels.Where(c => c.IsChecked).Select(c => c.Label));
        h.Vm.ChainFirstCall = "111";
        h.Vm.ChainBuiltInChannels.Single(c => c.Key == "auction").IsChecked = true;
        h.Vm.ChainTestLine = "Brannoc auctions, '333 CAST NOW'";
        Assert.Equal("✓ That calls position 3.", h.Vm.ChainTestResult);
        Assert.Contains("in Raid and Auction.", h.Vm.ChainListensFor);

        h.Pipeline.ChatChannels.OnLine("Ream", "Channels: 1=chchain(12)", DateTime.UtcNow);
        h.Vm.Refresh();
        h.Vm.ChainJoinedChannels.Single(c => c.Key == "chchain").IsChecked = true;
        Assert.Equal(new[] { "raid", "auction", "chchain" }.Order(), h.Saved().ChChain.Channels.Order());
        Assert.Contains("chchain", h.Saved().ChChain.KnownChannels);
    }
}
