using EQOverwatch.Core.Experience;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.34.2: the middle experience per kill, from each kill's own amount.</summary>
public sealed class V1342Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("eqo1342").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static MobZoneExperienceRow Row(params (double, int)[] values) => new(58, "a rat", "x", values.Sum(v => v.Item2), 0, values);

    [Fact]
    public void The_median_leaves_out_kills_that_gave_nothing()
    {
        Assert.Null(MobZoneExperienceRow.Median(Array.Empty<MobZoneExperienceRow>()));
        Assert.Null(MobZoneExperienceRow.Median(new[] { Row((0, 90)) }));
        Assert.Equal(2.0, MobZoneExperienceRow.Median(new[] { Row((0, 90), (2.0, 3)), Row((1.0, 1), (40, 1)) })!.Value, 6);
        Assert.Equal(1.5, MobZoneExperienceRow.Median(new[] { Row((1.0, 2), (2.0, 2)) })!.Value, 6);
    }

    private static string Log(string dir, params (string Zone, string Mob, string Xp)[] kills)
    {
        string path = Path.Combine(dir, "eqlog_Alba_vaniki.txt");
        var lines = new List<string> { "[Mon Dec 28 10:00:00 2026] You have gained a level! Welcome to level 58!" };
        int minute = 1;
        foreach ((string zone, string mob, string xp) in kills)
        {
            string at = $"[Mon Dec 28 10:{minute++:00}:";
            lines.Add(at + $"00 2026] You have entered {zone}.");
            lines.Add(at + $"30 2026] You gain party experience! ({xp}%)");
            lines.Add(at + $"30 2026] You have slain {mob}!");
        }

        File.WriteAllLines(path, lines);
        return path;
    }

    [Fact]
    public void Each_kills_amount_is_kept_after_a_restart()
    {
        string log = Log(_dir, ("The Maiden's Eye", "a rat", "1.980"), ("The Maiden's Eye", "a rat", "1.980"), ("The Maiden's Eye", "a rat", "0.000"),
            ("The Maiden's Eye", "a rat", "9.000"));
        string path = Path.Combine(_dir, "mobexperience.json");
        var store = new MobExperienceStore();
        store.SetStoragePath(path);
        Assert.True(store.ScanLog(log, "Alba", "vaniki", 58));
        store.Flush();
        Assert.Contains("\"Each\":\"1.98x2 0 9\"", File.ReadAllText(path));

        store = new MobExperienceStore();
        store.SetStoragePath(path);
        Assert.True(store.IsScanned("Alba", "vaniki"));
        MobZoneExperienceRow row = Assert.Single(store.ZoneRows("Alba", "vaniki"));
        Assert.Equal(4, row.Kills);
        Assert.Equal(1.98, MobZoneExperienceRow.Median(new[] { row })!.Value, 6);
    }

    [Fact]
    public void An_older_file_is_read_again_once_and_loses_nothing()
    {
        // Three kills in the file; the log only has one of them now. The other two stay, in their zone, as their average.
        string log = Log(_dir, ("The Maiden's Eye", "a rat", "3.000"));
        string path = Path.Combine(_dir, "mobexperience.json");
        File.WriteAllText(path, """
            {"NoRewards":true,"MercenariesCounted":true,"ByZone":true,"ByDay":true,"Scanned":["vaniki|Alba"],"UsualScanned":["vaniki|Alba"],
             "Entries":[{"Server":"vaniki","Character":"Alba","Level":58,"Mob":"a rat","Kills":3,"Percent":6,"Full":6,"Zone":"the maiden's eye"}],
             "Days":[{"Key":"vaniki|Alba","Level":58,"MobLevel":50,"Zone":"the maiden's eye","Group":6,"Day":20000,"Kills":2,"Percent":4}]}
            """);
        var store = new MobExperienceStore();
        store.SetStoragePath(path);
        Assert.False(store.IsScanned("Alba", "vaniki"));
        Assert.Equal(2, MobZoneExperienceRow.Median(store.ZoneRows("Alba", "vaniki"))!.Value, 6); // until then, the average

        Assert.True(store.ScanLog(log, "Alba", "vaniki", 58));
        Assert.True(store.IsScanned("Alba", "vaniki"));
        MobZoneExperienceRow row = Assert.Single(store.ZoneRows("Alba", "vaniki"));
        Assert.Equal(3, row.Kills);
        Assert.Equal(new[] { (2.0, 2), (3.0, 1) }, row.Values.Select(v => (Math.Round(v.Percent, 3), v.Kills)).Order());
        Assert.Equal(3, store.Rows("Alba", "vaniki").Sum(r => r.Kills));
        store.Flush();
        Assert.Contains("\"Day\":20000", File.ReadAllText(path));
    }
}
