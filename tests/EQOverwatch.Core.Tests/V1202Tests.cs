using System.IO;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1202Tests
{
    [Fact]
    public void Community_history_is_read_and_the_heat_map_moves_to_local_time()
    {
        var heat = new long[168];
        heat[1 * 24 + 3] = 50; // Monday 3:00 UTC
        string json = "{\"copper\":196858824,\"raids\":120,\"raidsWeek\":9,\"heat\":[" + string.Join(",", heat) + "]," +
                      "\"growth\":[{\"w\":\"2026-11-16\",\"k\":4000,\"p\":12},{\"w\":\"2026-11-23\",\"k\":6000,\"p\":30}]}";
        CommunityStats s = CommunityStats.Parse(json);
        Assert.Equal((196858824L, 120, 9), (s.Copper, s.RaidKills, s.RaidKillsWeek));
        Assert.Equal(new[] { new CommunityWeek("2026-11-16", 4000, 12), new CommunityWeek("2026-11-23", 6000, 30) }, s.Growth);

        long[,] pacific = s.HeatLocal(TimeSpan.FromHours(-8)); // Monday 3:00 UTC is Sunday 19:00 Pacific
        Assert.Equal(50, pacific[6, 19]);
        long[,] utc = s.HeatLocal(TimeSpan.Zero);
        Assert.Equal(50, utc[0, 3]);
    }

    [Fact]
    public void An_older_service_has_no_history()
    {
        CommunityStats s = CommunityStats.Parse("{}");
        Assert.Empty(s.HeatUtc);
        Assert.Empty(s.Growth);
        Assert.Equal(0, s.HeatLocal(TimeSpan.Zero)[0, 0]);
    }

    [Fact]
    public void A_folder_is_moved_in_once_and_the_old_one_backed_up()
    {
        string root = Path.Combine(Path.GetTempPath(), "eqo-move-" + Guid.NewGuid().ToString("N"));
        string from = Path.Combine(root, "Old");
        string to = Path.Combine(root, "Shared");
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        File.WriteAllText(Path.Combine(from, "settings.json"), "new");
        File.WriteAllText(Path.Combine(to, "settings.json"), "old");
        try
        {
            var day = new DateTime(2026, 12, 12);
            Assert.True(SettingsFolderImport.MoveOnce(from, to, day));
            Assert.Equal("new", File.ReadAllText(Path.Combine(to, "settings.json")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(root, "Shared.backup-2026-12-12", "settings.json")));
            Assert.True(File.Exists(Path.Combine(from, "settings.json"))); // left as a second backup

            File.WriteAllText(Path.Combine(to, "settings.json"), "changed later");
            Assert.False(SettingsFolderImport.MoveOnce(from, to, day.AddDays(1))); // only once
            Assert.Equal("changed later", File.ReadAllText(Path.Combine(to, "settings.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
