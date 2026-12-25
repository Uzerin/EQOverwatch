using System.IO;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Maps;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.4: what was saved before a zone's versions were told apart goes under the right one.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Saved_drops_and_fights_go_to_the_zone_version_they_were_in()
    {
        using var h = new Harness();
        string folder = Directory.CreateTempSubdirectory("eqo-zones").FullName;
        string path = Path.Combine(folder, "eqlog_Zonetest_lethar.txt");
        string[] lines =
        {
            "[Mon Dec 14 10:00:00 2026] You have entered The Feerrott.",
            "[Mon Dec 14 10:00:30 2026] You have slain a Tae Ew disciple!",
            "[Mon Dec 14 10:00:40 2026] --You have looted a Dream Rock from a Tae Ew disciple's corpse.--",
        };
        File.WriteAllLines(path, lines);
        h.Pipeline.Drops.ScanLog(path, "Zonetest", "lethar");
        Assert.Equal("The Feerrott", Assert.Single(h.Pipeline.Drops.Table("lethar", false)).Zone);

        // the log says later which version it was
        File.AppendAllText(path, "[Mon Dec 14 10:05:00 2026] a blighted gorilla was slain by Zonetest!" + Environment.NewLine);
        ZoneVisits.Shared.Read(path);
        h.Vm.ApplyZoneVersions();
        Assert.Equal("Feerrott, the Dream", Assert.Single(h.Pipeline.Drops.Table("lethar", false)).Zone);
        Directory.Delete(folder, recursive: true);
    }
}
