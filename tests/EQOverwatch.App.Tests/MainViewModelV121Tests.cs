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
