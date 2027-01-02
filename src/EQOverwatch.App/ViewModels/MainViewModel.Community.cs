using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.ViewModels;

/// <summary>One hour of the Busiest Times heat map: how strong its color is (0 to 1) and its tooltip.</summary>
public sealed record CommunityHeatCell(double Strength, string Tip);

/// <summary>One row of the Community tab's server table.</summary>
public sealed record CommunityServerView(string Server, string PlayersToday, string PlayersEver, string Kills, string Drops, string Items, string LevelingHours,
    string Tasks = "0")
{
    /// <summary>"5 / 49": players in the last 24 hours / all time.</summary>
    public string ActivePlayers => PlayersToday + " / " + PlayersEver;
}

// The Community tab: EQ Overwatch's community counts (no names), read with the player count about once an hour.
public sealed partial class MainViewModel
{
    public ObservableCollection<CommunityServerView> CommunityServers { get; } = new();

    [ObservableProperty]
    private string _communityPlayersText = "—";

    [ObservableProperty]
    private string _communityLatestText = "—";

    [ObservableProperty]
    private string _communityDataText = "—";

    [ObservableProperty]
    private string _communityStatus = "Loading community stats…";

    [ObservableProperty]
    private string _communityPlatinumText = "—";

    [ObservableProperty]
    private string _communityRaidText = "—";

    [ObservableProperty]
    private string _communityWeekText = "—";

    /// <summary>"This week (12/28/26)", with the week's first day.</summary>
    [ObservableProperty]
    private string _communityWeekLabel = "This week";

    /// <summary>The service's last answer, for the phone view (drawn there by the shared Community script).</summary>
    private string _communityRaw = string.Empty;

    /// <summary>The Busiest Times heat map in your local time: 7 rows of 24 hours, Monday first.</summary>
    public ObservableCollection<CommunityHeatCell> CommunityHeat { get; } = new();

    [ObservableProperty]
    private IReadOnlyList<CommunityWeek>? _communityGrowth;

    /// <summary>Shows the community counts (also called by tests).</summary>
    public void SetCommunity(CommunityStats stats)
    {
        CultureInfo c = CultureInfo.CurrentCulture;
        string N(long n) => n.ToString("N0", c);
        CommunityPlayersText = $"{N(stats.PlayersToday)} today · {N(stats.PlayersWeek)} last 7 days · {N(stats.PlayersEver)} all time"
            + (stats.NewPlayers30 > 0 ? $" · +{N(stats.NewPlayers30)} in the last 30 days" : string.Empty);
        CommunityLatestText = stats.Latest.Length == 0 ? "—"
            : $"v{stats.Latest} on {CommunityStats.Day(stats.LatestDate)}"
                + (stats.LatestDownloads is int updated ? $" - Clients updated {N(updated)}/{N(stats.PlayersEver)}" : string.Empty);
        CommunityWeekText = $"{N(stats.WeekKills)} kills · {N(stats.WeekRaids)} raid bosses · {N(stats.WeekNewPlayers)} new players";
        _communityRaw = stats.Raw;
        CommunityDataText = $"{N(stats.Kills)} kills · {N(stats.Drops)} drops · {N(stats.Items)} unique items · {N(stats.LevelingHours)} leveling hours · {N(stats.Tasks)} tasks";
        CommunityPlatinumText = $"{N(stats.Copper / 1000)} pp all time";
        CommunityRaidText = $"{N(stats.RaidKills)} all time · {N(stats.RaidKillsWeek)} last 7 days";
        CommunityGrowth = stats.Growth;
        CommunityWeekLabel = stats.Growth is { Count: > 0 } growth ? $"This week ({CommunityWeek.ShortDay(growth[^1].Start)})" : "This week";
        CommunityHeat.Clear();
        if (stats.HeatUtc.Count == 168)
        {
            long[,] grid = stats.HeatLocal(TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow));
            long most = Math.Max(1, grid.Cast<long>().Max());
            string[] days = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };
            for (int row = 0; row < 7; row++)
            {
                for (int hour = 0; hour < 24; hour++)
                {
                    long kills = grid[row, hour];
                    string time = DateTime.Today.AddHours(hour).ToString("h tt", c);
                    CommunityHeat.Add(new CommunityHeatCell(0.08 + (0.92 * kills / most), $"{days[row]} {time}: {N(kills)} kills"));
                }
            }
        }
        CommunityServers.Clear();
        foreach (CommunityServer s in stats.Servers)
        {
            string name = s.Server.Equals("others", StringComparison.OrdinalIgnoreCase) ? "All others"
                : c.TextInfo.ToTitleCase(s.Server.ToLowerInvariant());
            CommunityServers.Add(new CommunityServerView(name, N(s.PlayersToday), N(s.PlayersEver), N(s.Kills), N(s.Drops), N(s.Items), N(s.LevelingHours), N(s.Tasks)));
        }

        CommunityStatus = "Updated hourly; \"All others\" is every server with normal loot rules.";
    }
}
