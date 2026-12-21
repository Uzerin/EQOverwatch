using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.28.0: the Procs tab's rows.</summary>
public class MainViewModelV1280Tests
{
    [Fact]
    public void Procs_list_each_player_then_their_procs_per_minute_of_melee()
    {
        var procs = new[]
        {
            new ProcSnapshot("Oodles", "Injection of Poison", false, 6, 1800, 430, 120),
            new ProcSnapshot("Oodles", "Remote Healing Blessing", true, 2, 1000, 600, 120),
            new ProcSnapshot("Stackprime", "Injection of Poison", false, 3, 900, 300, 0), // no melee: the whole fight counts
        };

        IReadOnlyList<ProcDisplayRow> rows = MainViewModel.BuildProcRows(procs, 180);
        Assert.Equal(5, rows.Count);
        Assert.True(rows[0].IsPlayer);
        Assert.Equal("Oodles", rows[0].Name);
        Assert.Equal(8, rows[0].Count);
        Assert.Equal(4.0.ToString("0.0"), rows[0].PerMinute);
        Assert.Equal("     Injection of Poison", rows[1].Name);
        Assert.Equal(3.0.ToString("0.0"), rows[1].PerMinute);
        Assert.Equal(("Heal", true), (rows[2].Kind, rows[2].IsHeal));
        Assert.Equal("Stackprime", rows[3].Name);
        Assert.Equal(1.0.ToString("0.0"), rows[4].PerMinute);
    }
}
