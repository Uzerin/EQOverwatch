using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.ViewModels;

/// <summary>One row of the Community tab's server table.</summary>
public sealed record CommunityServerView(string Server, string PlayersToday, string PlayersEver, string Kills, string Drops, string Items, string LevelingHours);

// The Community tab: EQ Overwatch's community counts (no names), read with the player count about once an hour.
public sealed partial class MainViewModel
{
    public ObservableCollection<CommunityServerView> CommunityServers { get; } = new();

    [ObservableProperty]
    private string _communityPlayersText = "—";

    [ObservableProperty]
    private string _communityDataText = "—";

    [ObservableProperty]
    private string _communityDownloadsText = "—";

    [ObservableProperty]
    private string _communitySinceText = "—";

    [ObservableProperty]
    private string _communityStatus = "Loading community stats…";

    /// <summary>Shows the community counts (also called by tests).</summary>
    public void SetCommunity(CommunityStats stats)
    {
        CultureInfo c = CultureInfo.CurrentCulture;
        string N(long n) => n.ToString("N0", c);
        CommunityPlayersText = $"{N(stats.PlayersToday)} today · {N(stats.PlayersWeek)} this week · {N(stats.PlayersEver)} all time";
        CommunityDataText = $"{N(stats.Kills)} kills · {N(stats.Drops)} drops · {N(stats.Items)} items · {N(stats.LevelingHours)} leveling hours";
        CommunityDownloadsText = stats.Releases == 0 ? "—"
            : $"{N(stats.Downloads)} · latest v{stats.Latest} on {CommunityStats.Day(stats.LatestDate)} · {N(stats.Releases)} releases";
        CommunitySinceText = stats.Since.Length > 0 ? CommunityStats.Day(stats.Since) : "—";
        CommunityServers.Clear();
        foreach (CommunityServer s in stats.Servers)
        {
            string name = s.Server.Equals("others", StringComparison.OrdinalIgnoreCase) ? "All others"
                : c.TextInfo.ToTitleCase(s.Server.ToLowerInvariant());
            CommunityServers.Add(new CommunityServerView(name, N(s.PlayersToday), N(s.PlayersEver), N(s.Kills), N(s.Drops), N(s.Items), N(s.LevelingHours)));
        }

        CommunityStatus = "Counts only, no names. Updated hourly; \"All others\" is every server with normal loot rules.";
    }
}
