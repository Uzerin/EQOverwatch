using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.RaidLink;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    /// <summary>A Raid Link server in memory: records each call and answers with the characters checked in.</summary>
    private sealed class FakeRaidLink : IRaidLinkClient
    {
        public List<(IReadOnlyList<(string Member, string SealedName)> Members, IReadOnlyList<string> Left, byte[]? Report)> Calls { get; } = new();

        private readonly Dictionary<string, string> _seen = new();

        public Task<RaidLinkExchange?> ExchangeAsync(string room, string installId, string installKey, IReadOnlyList<(string Member, string SealedName)> members,
            IReadOnlyList<string> left, byte[]? report, long since, Action<string>? problem = null, CancellationToken cancellation = default)
        {
            Calls.Add((members, left, report));
            foreach ((string member, string sealedName) in members)
            {
                _seen[member] = sealedName;
            }

            foreach (string gone in left)
            {
                _seen.Remove(gone);
            }

            return Task.FromResult<RaidLinkExchange?>(new RaidLinkExchange(
                _seen.Select(m => new RaidLinkMemberSeen(m.Key, m.Value)).ToList(), Array.Empty<RaidLinkSealedReport>(), 0));
        }
    }

    [Fact]
    public void A_key_said_in_chat_links_the_playing_characters_until_they_leave_the_raid()
    {
        using var h = new Harness();
        var server = new FakeRaidLink();
        h.Vm.ConfigureRaidLink(server, Path.Combine(h.Dir, "raidlink.json.gz"));
        DateTime now = DateTime.UtcNow;
        h.Pipeline.Activity.OnLogLine("Kaelith", now);

        h.Pipeline.RaidLink.OnLine("Kaelith", "Vanozza tells the guild, '{EQO:LINK:7KQ4M2XD}'", now);
        h.Vm.Refresh();

        Assert.True(SpinWait.SpinUntil(() => server.Calls.Count > 0 && !h.Vm.RaidLinkNote.StartsWith("Sent", StringComparison.Ordinal), 5000));
        Thread.Sleep(200); // the call's answer is read after it returns
        Assert.True(h.Vm.IsRaidLinked);
        Assert.Equal("7KQ4-M2XD", h.Vm.RaidLinkKeyText);
        Assert.Equal("Linked as Kaelith · 1 connected · from Vanozza", h.Vm.RaidLinkStatus);
        Assert.Equal(RaidLinkKey.Member("7KQ4M2XD", "Kaelith"), Assert.Single(Assert.Single(server.Calls).Members).Member);

        h.Vm.CopyRaidLinkLineCommand.Execute(null);
        Assert.Equal("/rsay {EQO:LINK:7KQ4M2XD}", h.Clipboard.Texts[^1]);

        h.Pipeline.RaidLink.OnLine("Kaelith", "You were removed from the raid.", now);
        h.Vm.Refresh();
        Assert.False(h.Vm.IsRaidLinked);
        Assert.Equal("Not linked.", h.Vm.RaidLinkStatus);
        Assert.Equal(RaidLinkKey.Member("7KQ4M2XD", "Kaelith"), Assert.Single(server.Calls[^1].Left));
    }

    [Fact]
    public void A_left_link_is_not_rejoined_and_auto_join_can_be_turned_off()
    {
        using var h = new Harness();
        h.Vm.ConfigureRaidLink(new FakeRaidLink(), Path.Combine(h.Dir, "raidlink.json.gz"));
        DateTime now = DateTime.UtcNow;
        h.Pipeline.Activity.OnLogLine("Kaelith", now);
        h.Vm.RaidLinkKeyInput = "7kq4-m2xd";
        h.Vm.JoinRaidLinkByKeyCommand.Execute(null);
        Assert.True(h.Vm.IsRaidLinked);

        h.Vm.LeaveRaidLinkCommand.Execute(null);
        h.Pipeline.RaidLink.OnLine("Kaelith", "Vanozza tells the raid, '{EQO:LINK:7KQ4M2XD}'", now);
        h.Vm.Refresh();
        Assert.False(h.Vm.IsRaidLinked);

        h.Vm.RaidLinkAutoJoin = false;
        h.Pipeline.RaidLink.OnLine("Kaelith", "Vanozza tells the raid, '{EQO:LINK:9KQ4M2XD}'", now);
        h.Vm.Refresh();
        Assert.False(h.Vm.IsRaidLinked);
        Assert.Equal(MainViewModel.RaidLinkRaidTab, 5);
    }
}
