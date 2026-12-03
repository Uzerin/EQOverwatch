using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Class_rank_uses_sdps_like_the_shared_fights()
    {
        using var h = new Harness();
        var firsts = (Dictionary<string, ServerFirsts>)typeof(EQOverwatch.App.ViewModels.MainViewModel)
            .GetField("_firsts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(h.Vm)!;
        firsts["oakwynd"] = new ServerFirsts(Array.Empty<ServerFirstEntry>(),
            new[] { new ClassBenchmark("Lord Vyemm", "RNG", 20, new double[] { 100, 110, 120, 130, 140, 150, 160, 170, 180 }, 0, 0) }, 1);

        var start = new DateTime(2026, 12, 2, 20, 0, 0);
        var fight = new EncounterSnapshot(1, "Lord Vyemm", start, start.AddMinutes(10), 600, 80_400, false, Array.Empty<ParticipantSnapshot>()) { Server = "oakwynd" };
        // Active for part of the fight: 181 DPS of its own time, but 134 over the whole fight.
        var player = new ParticipantSnapshot("Myriadiiv", 80_400, 10, 181.1, 134.0, 900, 400, 50, 0.9, Class: "RNG");

        Assert.Equal(string.Empty, h.Vm.BenchmarkBadge(fight, player)); // 134 is below the middle (140)
        Assert.Equal("Top 25% RNG", h.Vm.BenchmarkBadge(fight, player with { ScaledDps = 166.7 }));
    }
}
