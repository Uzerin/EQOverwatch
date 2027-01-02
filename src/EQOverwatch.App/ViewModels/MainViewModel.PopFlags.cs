using System.Globalization;
using EQOverwatch.Core.Drops;
using Checklist = EQOverwatch.Core.Progress.PopFlags;

namespace EQOverwatch.App.ViewModels;

// The Planes of Power checklist (Progress tab).
public sealed partial class MainViewModel
{
    public const int PopFlagsProgressTab = 7;
    private PopFlagsViewModel? _popFlags;

    public PopFlagsViewModel PopFlags => _popFlags ??= new PopFlagsViewModel(new PopHost
    {
        Progress = _pipeline.Progress,
        Characters = () => Logs.Where(l => !l.IsRetired).Select(l => (l.CharacterName, l.ServerName)).ToList(),
        IsActive = name => _pipeline.Activity.IsActive(name, DateTime.UtcNow),
        Copy = text => _clipboard.SetText(text),
        Save = SaveUnlessRestoring,
        Drops = PopDrops,
        ShowDrops = ShowPopDrops,
    });

    public void ShowPopDrops(string server, string item)
    {
        SelectedDropServer = DropServerKey(server);
        BestMobsFor(item.Trim());
    }

    private const int MaxPopDrops = 10;
    private static readonly TimeSpan PopTableFor = TimeSpan.FromMinutes(1);
    private (string Key, long Version, DateTime AtUtc, IReadOnlyList<DropMobRow> Rows)? _popTable;

    /// <summary>Everyone's drop table for a server, kept a minute while kills come in so that moving over the items stays quick.</summary>
    private IReadOnlyList<DropMobRow> PopTable(string server)
    {
        string key = $"{DropServerKey(server)}|{PoolNormalLootDrops}";
        long version = _pipeline.Drops.Version;
        if (_popTable is not { } kept || kept.Key != key || (kept.Version != version && DateTime.UtcNow - kept.AtUtc > PopTableFor))
        {
            _popTable = kept = (key, version, DateTime.UtcNow, DropTableFor(server, DropScope.Everyone));
        }

        return kept.Rows;
    }

    /// <summary>The mobs known to drop an item, best rate first, from everyone's drops for the server's kind of loot.</summary>
    public PopDropsView PopDrops(string server, string item)
    {
        List<PopDropView> mobs = PopTable(server)
            .SelectMany(r => r.Items.Where(i => Checklist.IsItem(item, i.Item, r.Zone)).Select(i => (Row: r, Item: i)))
            .GroupBy(d => (Mob: d.Row.Mob.ToLowerInvariant(), Zone: d.Row.Zone.ToLowerInvariant(), Item: d.Item.Item.ToLowerInvariant()))
            .Select(g => (First: g.First(), Kills: g.Sum(d => d.Row.Kills), Drops: g.Sum(d => d.Item.Drops)))
            .Select(d => (d.First, d.Kills, d.Drops, Rate: d.Drops == 0 || d.Kills == 0 ? 0 : Math.Min(1, (double)d.Drops / d.Kills)))
            .OrderByDescending(d => d.Drops > 0).ThenByDescending(d => d.Rate).ThenByDescending(d => d.Kills).ThenBy(d => d.First.Row.Mob, StringComparer.OrdinalIgnoreCase)
            .Select(d => new PopDropView(
                item == Checklist.AnyMark ? $"{d.First.Item.Item}: {d.First.Row.Mob}" : d.First.Row.Mob,
                d.First.Row.Zone,
                d.Drops == 0 ? "Seen on another server" : string.Format(CultureInfo.CurrentCulture, "{0:0.0}% ({1:N0} of {2:N0} {3})", 100 * d.Rate, d.Drops, d.Kills, d.Kills == 1 ? "kill" : "kills"),
                d.Drops > 0))
            .ToList();
        string more = mobs.Count == 0 ? "No known drops yet" : mobs.Count > MaxPopDrops ? $"and {mobs.Count - MaxPopDrops:N0} more" : string.Empty;
        return new PopDropsView(item == Checklist.AnyMark ? "The trials' marks" : item, mobs.Take(MaxPopDrops).ToList(), more);
    }

    private void RefreshPopFlags()
    {
        if (SelectedMainTab == ProgressTab && SelectedProgressTab == PopFlagsProgressTab)
        {
            PopFlags.OnTimer();
        }
    }
}
