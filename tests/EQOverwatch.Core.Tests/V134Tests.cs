using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V134Tests
{
    [Theory]
    [InlineData("frostreaver", true)]
    [InlineData("Oakwynd", true)]
    [InlineData("rathe", true)]
    [InlineData("antonius", true)]
    [InlineData("test", false)]
    [InlineData("beta", false)]
    [InlineData("neriak", false)]
    [InlineData("qeynos", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_everquest_live_and_tlp_servers_share_drops(string? server, bool shared) =>
        Assert.Equal(shared, DropServers.CanShare(server));
}
