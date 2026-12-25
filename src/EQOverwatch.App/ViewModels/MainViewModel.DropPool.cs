using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// Drop Table pooling: every server but the random loot ones has the same drop table, so each adds the shared drops of the others. The
// rates of a server with special loot (doubled, a loot bonus, Resource Hunter, personal loot) stay its own, next to the normal rate.
public partial class MainViewModel
{
    private static readonly TimeSpan MergedServersEvery = TimeSpan.FromHours(6);

    private IReadOnlyList<MergedServer> _mergedServers = Array.Empty<MergedServer>();
    private DateTime _nextMergedServersUtc = DateTime.MinValue;

    /// <summary>Add the other servers' shared drops to the Drop Table.</summary>
    [ObservableProperty]
    private bool _poolNormalLootDrops = true;

    /// <summary>"Pooled with Tormax, Yelinak and Aradune · 14 players", or why the table is this server's alone.</summary>
    [ObservableProperty]
    private string _dropPoolText = string.Empty;

    partial void OnPoolNormalLootDropsChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        if (value)
        {
            SharedDropsTask = SyncSharedDropsAsync(force: true);
        }

        RebuildDrops(tableToo: true);
    }

    /// <summary>True when drops on <paramref name="server"/> are normal: TLPs by their rules, every other server (Live) always.</summary>
    public static bool HasNormalLoot(string server) => Core.Drops.DropServers.CanShare(server) && (TlpServers.Find(server)?.PlainLoot ?? true);

    /// <summary>True when <paramref name="server"/> has the same drops as the normal servers, at rates of its own.</summary>
    public static bool HasOwnRates(string server) => Core.Drops.DropServers.Kind(server) is LootKind.Doubled or LootKind.Bonus;

    private static bool SharesDropTable(string server) => HasNormalLoot(server) || HasOwnRates(server);

    /// <summary>The Drop Table's entry for every server whose loot is normal, pooled together (as on the phone page).</summary>
    public const string AllOtherServers = "others";

    /// <summary>The Drop Table's server list: All others, then each server with its own loot rules, then servers that are never shared.</summary>
    public static List<string> DropServerList(IEnumerable<string> servers)
    {
        List<string> list = servers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new List<string>();
        if (list.Any(HasNormalLoot))
        {
            result.Add(AllOtherServers);
        }

        result.AddRange(list.Where(s => Core.Drops.DropServers.CanShare(s) && !HasNormalLoot(s)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        result.AddRange(list.Where(s => !Core.Drops.DropServers.CanShare(s)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>The Drop Table entry a server is shown under: All others for a normal-loot server, else itself.</summary>
    public static string DropServerKey(string server) =>
        server.Equals(AllOtherServers, StringComparison.OrdinalIgnoreCase) || HasNormalLoot(server) ? AllOtherServers : server;

    private static IReadOnlyList<string> TableServers(string key, IEnumerable<string> all) =>
        key == AllOtherServers ? all.Where(HasNormalLoot).ToList() : new[] { key };

    /// <summary>The other servers whose shared drops are pooled with <paramref name="server"/>'s (none when its loot is random).</summary>
    public IReadOnlyList<string> PoolFor(string server)
    {
        if (server == AllOtherServers)
        {
            return UseSharedDrops ? _mergedServers.Select(m => m.Server).Where(SharesDropTable).ToList() : Array.Empty<string>();
        }

        if (!UseSharedDrops || !PoolNormalLootDrops || !SharesDropTable(server))
        {
            return Array.Empty<string>();
        }

        return _mergedServers.Select(m => m.Server)
            .Where(s => !s.Equals(server, StringComparison.OrdinalIgnoreCase) && SharesDropTable(s))
            .ToList();
    }

    /// <summary>
    /// The drop table of <paramref name="key"/> ("others" or a server): for every server but the random loot ones, the shared table;
    /// otherwise that server's own.
    /// </summary>
    private IReadOnlyList<DropMobRow> DropTableFor(string key)
    {
        DropStore store = _pipeline.Drops;
        if (SelectedDropScope != DropScope.Everyone || !PoolNormalLootDrops || (key != AllOtherServers && !SharesDropTable(key)))
        {
            return store.Table(TableServers(key, store.Servers()), SelectedDropScope);
        }

        return store.SharedTable(key == AllOtherServers || HasNormalLoot(key) ? null : key, store.Servers().Where(SharesDropTable).Concat(PoolFor(key)), SelectedDropScope);
    }

    private readonly Dictionary<string, (long Version, IReadOnlyList<DropMobRow> Rows)> _dropTables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><see cref="DropTableFor"/>, kept until a kill or drop changes it (mob cards ask for it on every /con).</summary>
    private IReadOnlyList<DropMobRow> CachedDropTable(string server)
    {
        long version = _pipeline.Drops.Version;
        if (!_dropTables.TryGetValue(server, out var cached) || cached.Version != version)
        {
            cached = (version, DropTableFor(server));
            _dropTables[server] = cached;
        }

        return cached.Rows;
    }

    /// <summary>Takes the service's list of servers with a merged table (every few hours, or when forced).</summary>
    private async Task RefreshMergedServersAsync(bool force)
    {
        if (_sharedDrops is null || !PoolNormalLootDrops || (!force && DateTime.UtcNow < _nextMergedServersUtc))
        {
            return;
        }

        _mergedServers = await _sharedDrops.MergedServersAsync();
        _nextMergedServersUtc = DateTime.UtcNow + MergedServersEvery;
    }

    private string PoolText(string? server, IReadOnlyList<string> pool)
    {
        if (server is null || !UseSharedDrops || SelectedDropScope != DropScope.Everyone)
        {
            return string.Empty;
        }

        if (server == AllOtherServers)
        {
            List<string> with = pool.Concat(_pipeline.Drops.Servers()).Where(SharesDropTable).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string Named(Func<string, bool> which) => Join(with.Where(which).Select(ServerTitle).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList());
            string normal = Named(HasNormalLoot), doubled = Named(s => Core.Drops.DropServers.Kind(s) == LootKind.Doubled),
                bonus = Named(s => Core.Drops.DropServers.Kind(s) == LootKind.Bonus);
            return string.Join(" ", new[]
            {
                normal.Length > 0 ? $"Rates from every server with normal loot ({normal})." : string.Empty,
                doubled.Length > 0 ? $"{doubled}'s double drops count as single." : string.Empty,
                bonus.Length > 0 ? $"{bonus} only add{(bonus.Contains(" and ", StringComparison.Ordinal) ? string.Empty : "s")} which items drop." : string.Empty,
            }.Where(t => t.Length > 0));
        }

        if (!Core.Drops.DropServers.CanShare(server))
        {
            return $"{ServerTitle(server)} isn't supported for shared data, so its drops aren't shared or pooled.";
        }

        if (!SharesDropTable(server))
        {
            return $"{ServerTitle(server)} has random loot, so its drop table is its own.";
        }

        if (PoolNormalLootDrops)
        {
            return $"Same drops as every server without random loot. Rate Here is {ServerTitle(server)}'s own; grey items haven't dropped there yet.";
        }

        return string.Empty;
    }

    private static string ServerTitle(string server) =>
        TlpServers.Find(server)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(server.ToLowerInvariant());

    private static string Join(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
}
