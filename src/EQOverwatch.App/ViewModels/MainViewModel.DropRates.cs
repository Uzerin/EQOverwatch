using System.Globalization;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.ViewModels;

// The Loot Log's Rate column: each looted item's drop rate from that mob, from the Drop Table (shared drops, pooled like the table);
// and "Best mobs for this item" (right-click in the Loot Log or the Drop Table): the Drop Table's By Item view for that item.
public sealed partial class MainViewModel
{
    /// <summary>The Loot tab's Drop Table sub-tab.</summary>
    public const int DropTableTab = 1;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void BestMobsFor(object? row)
    {
        string? item = row switch
        {
            LootLineRow l => l.Item,
            LootBucketItemRow b => b.Item,
            DropRowView d => d.StatsItem ?? (IsDropsByItem && d.IsHeading ? d.Name : null),
            string s => s,
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(item))
        {
            return;
        }

        IsDropsByItem = true;
        DropSearch = item;
        SelectedMainTab = LootTab;
        SelectedLootTab = DropTableTab;
    }

    private readonly Dictionary<string, (long Version, Dictionary<(string Mob, string Item), string> Rates)> _dropRates =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"12.5%" when the Drop Table knows how often <paramref name="item"/> drops from <paramref name="mob"/>, else empty.</summary>
    private string DropRate(string server, string mob, string item)
    {
        if (server.Length == 0 || mob.Length == 0)
        {
            return string.Empty;
        }

        long version = _pipeline.Drops.Version;
        if (!_dropRates.TryGetValue(server, out var cached) || cached.Version != version)
        {
            var rates = new Dictionary<(string, string), string>();
            var byMob = DropTableFor(server)
                .GroupBy(r => r.Mob, StringComparer.OrdinalIgnoreCase);
            foreach (var mobRows in byMob)
            {
                int kills = mobRows.Sum(r => r.Kills);
                if (kills <= 0)
                {
                    continue;
                }

                foreach (var dropped in mobRows.SelectMany(r => r.Items).GroupBy(i => i.Item, StringComparer.OrdinalIgnoreCase))
                {
                    int drops = dropped.Sum(i => i.Drops);
                    if (drops == 0)
                    {
                        continue; // only seen on other servers
                    }

                    double rate = Math.Min(100, 100.0 * drops / kills);
                    rates[(mobRows.Key.ToLowerInvariant(), dropped.Key.ToLowerInvariant())] =
                        (rate >= 10 ? rate.ToString("0", CultureInfo.CurrentCulture) : rate.ToString("0.0", CultureInfo.CurrentCulture)) + "%";
                }
            }

            cached = (version, rates);
            _dropRates[server] = cached;
        }

        return cached.Rates.TryGetValue((mob.ToLowerInvariant(), item.ToLowerInvariant()), out string? found) ? found : string.Empty;
    }
}
