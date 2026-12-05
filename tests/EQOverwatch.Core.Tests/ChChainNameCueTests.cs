using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>A chain run in auction chat that calls "111 Complete Heal inc" and cues the next cleric by name ("Grumpie GO NOW!").</summary>
public sealed class ChChainNameCueTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 4, 19, 15, 0, DateTimeKind.Utc);

    private readonly TriggerEngineService _engine = new();
    private readonly ChChainService _chain;
    private readonly List<int> _heard = new();

    public ChChainNameCueTests()
    {
        var settings = new ChChainSettings { PositionTagFormat = "{N}{N}{N}", CueKeyword = "GO NOW", Channels = new() { "auction" } };
        _chain = new ChChainService(_engine, settings, autoTick: false);
        _chain.SetPositions(new[] { new KeyValuePair<string, int>("Grumpie", 2), new KeyValuePair<string, int>("Noamlyfe", 4) });
        _chain.CallHeard += (slot, _) => _heard.Add(slot);
    }

    public void Dispose() => _chain.Dispose();

    private IEnumerable<string> Bars => _engine.Snapshot.Timers.Select(t => t.Text);

    [Fact]
    public void Auction_calls_start_bars_and_a_name_cue_wakes_that_cleric()
    {
        _chain.OnLine("Noamlyfe", "Grumpy auctions, '111 Complete Heal inc >> Dudsy << 111'", T0);
        _chain.OnLine("Noamlyfe", "Grumpy auctions, '>> Grumpie GO NOW! '", T0.AddSeconds(1));
        Assert.Contains("Grumpy: Complete Heal 1", Bars);
        Assert.True(_chain.IsAwaitingCast("Grumpie"));
        Assert.Equal(new[] { 2 }, _heard);

        _chain.OnLine("Grumpie", "You begin casting Complete Heal.", T0.AddSeconds(2));
        Assert.False(_chain.IsAwaitingCast("Grumpie"));

        // Grumpie's own call is read from Grumpie's own log; it names Noamlyfe, not Grumpie.
        _chain.OnLine("Grumpie", "You auction, '222 Complete Heal inc >> Dudsy << 222'", T0.AddSeconds(3));
        _chain.OnLine("Grumpie", "You auction, 'Noamlyfe GO NOW!'", T0.AddSeconds(4));
        Assert.Contains("Grumpie: Complete Heal 2", Bars);
        Assert.True(_chain.IsAwaitingCast("Noamlyfe"));
        Assert.False(_chain.IsAwaitingCast("Grumpie"));
    }

    [Fact]
    public void Similar_names_the_speaker_and_auction_spam_do_not_count()
    {
        _chain.OnLine("Noamlyfe", "Grumpie auctions, 'Grumpy GO NOW!'", T0);
        _chain.OnLine("Noamlyfe", "Grumpie auctions, 'Grumpie GO NOW!'", T0);
        Assert.False(_chain.IsAwaitingCast("Grumpie"));

        _chain.OnLine("Noamlyfe", "Trader auctions, 'WTS Rubicite Breastplate 333pp'", T0);
        Assert.Empty(Bars);

        // A stranger's name cue still paces the chain once their position is known.
        _chain.OnLine("Noamlyfe", "Boazs auctions, '333 CH inc >> Dudsy << 333'", T0.AddSeconds(1));
        _chain.OnLine("Noamlyfe", "Noamhealz auctions, '>> Boazs GO NOW!'", T0.AddSeconds(2));
        Assert.Contains("Boazs: Complete Heal 3", Bars);
        Assert.Equal(new[] { 3 }, _heard);
    }

    [Fact]
    public void The_try_a_line_box_finds_name_cues()
    {
        var settings = new ChChainSettings { PositionTagFormat = "{N}{N}{N}", CueKeyword = "GO NOW", Channels = new() { "auction" } };
        Assert.Equal("Noamlyfe", ChChainService.CuedName(settings, "[Fri Dec 04 19:15:46 2026] Grumpie auctions, 'Noamlyfe GO NOW!'", new[] { "Noamlyfe" }));
        Assert.Null(ChChainService.CuedName(settings, "Noamlyfe auctions, 'Noamlyfe GO NOW!'", new[] { "Noamlyfe" }));
        Assert.Equal(4, ChChainService.CuedPosition(settings, "Grumpie auctions, '444 GO NOW'"));
    }
}
