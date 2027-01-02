using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// Drop Table pooling: the normal loot servers are one entry and the random loot servers another. A server with special loot (doubled,
// personal, Resource Hunter) drops the same things as the normal ones, so it lists what they have seen, with only its own rates.
// The random loot servers list what every server has seen, also with only their own rates, and give the others nothing.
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

    /// <summary>True when <paramref name="server"/> is one of the Normal Loot Servers.</summary>
    public static bool HasNormalLoot(string server) => Core.Drops.DropServers.Kind(server) == LootKind.Normal;

    /// <summary>True when <paramref name="server"/> is one of the Random Loot Servers.</summary>
    public static bool HasRandomLoot(string server) => Core.Drops.DropServers.Kind(server) == LootKind.Random;

    /// <summary>True when <paramref name="server"/> has the same drops as the normal servers, at rates of its own.</summary>
    public static bool HasOwnRates(string server) => Core.Drops.DropServers.Kind(server) == LootKind.Bonus;

    private static bool SharesDropTable(string server) => HasNormalLoot(server) || HasOwnRates(server);

    /// <summary>The Drop Table's entry for every server whose loot is normal, pooled together (as on the phone page).</summary>
    public const string AllOtherServers = ServerNames.AllOthers;

    /// <summary>The Drop Table's entry for the random loot servers, pooled together.</summary>
    public const string RandomLootServers = ServerNames.RandomLoot;

    /// <summary>The Drop Table's server list: Normal Loot Servers, Random Loot Servers, each server with its own rates, then servers that are never shared.</summary>
    public static List<string> DropServerList(IEnumerable<string> servers)
    {
        List<string> list = servers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = new List<string>();
        if (list.Any(HasNormalLoot))
        {
            result.Add(AllOtherServers);
        }

        if (list.Any(HasRandomLoot))
        {
            result.Add(RandomLootServers);
        }

        result.AddRange(list.Where(HasOwnRates).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        result.AddRange(list.Where(s => !Core.Drops.DropServers.CanShare(s)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>The Drop Table entry a server is shown under: its group's for normal and random loot, else itself.</summary>
    public static string DropServerKey(string server) =>
        server.Equals(AllOtherServers, StringComparison.OrdinalIgnoreCase) || HasNormalLoot(server) ? AllOtherServers
        : server.Equals(RandomLootServers, StringComparison.OrdinalIgnoreCase) || HasRandomLoot(server) ? RandomLootServers : server;

    private static IReadOnlyList<string> TableServers(string key, IEnumerable<string> all) =>
        key is AllOtherServers or RandomLootServers ? all.Where(s => DropServerKey(s) == key).ToList() : new[] { key };

    /// <summary>The other servers whose shared drops belong in <paramref name="server"/>'s table (a server or one of the groups).</summary>
    public IReadOnlyList<string> PoolFor(string server)
    {
        string key = DropServerKey(server);
        if (!UseSharedDrops || !PoolNormalLootDrops || (key != RandomLootServers && key != AllOtherServers && !SharesDropTable(key)))
        {
            return Array.Empty<string>();
        }

        return _mergedServers.Select(m => m.Server)
            .Where(s => !s.Equals(server, StringComparison.OrdinalIgnoreCase) && (SharesDropTable(s) || (key == RandomLootServers && HasRandomLoot(s))))
            .ToList();
    }

    /// <summary>The drop table a server (or group) is shown with: its group's, or with special loot its own counts of the shared table.</summary>
    private IReadOnlyList<DropMobRow> DropTableFor(string server) => DropTableFor(server, SelectedDropScope);

    private IReadOnlyList<DropMobRow> DropTableFor(string server, DropScope scope)
    {
        DropStore store = _pipeline.Drops;
        string key = DropServerKey(server);
        if (scope != DropScope.Everyone || !PoolNormalLootDrops || (key is not (AllOtherServers or RandomLootServers) && !SharesDropTable(key)))
        {
            return store.Table(TableServers(key, store.Servers()), scope);
        }

        return store.SharedTable(key == AllOtherServers ? null : key, store.Servers().Where(s => SharesDropTable(s) || (key == RandomLootServers && HasRandomLoot(s))), scope);
    }

    /// <summary>The server whose merchants price a drop table: the one shown, or for a group the server of it you are on.</summary>
    private string? PriceServer(string key) =>
        key is not (AllOtherServers or RandomLootServers) ? key
        : new[] { SelectedToolsServer, LastLoginServer() }.FirstOrDefault(s => s is not null && s != AllServers && DropServerKey(s) == key);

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

        if (server is AllOtherServers or RandomLootServers)
        {
            List<string> with = pool.Concat(_pipeline.Drops.Servers()).Where(s => DropServerKey(s) == server).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(ServerTitle).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            return (with.Count > 0 ? $"From {Join(with)}." : string.Empty)
                + (server == AllOtherServers ? " Grey items have only dropped on servers with special loot so far."
                    : UseSharedDrops && PoolNormalLootDrops ? " Grey mobs and items are known from other servers, not seen on these yet." : string.Empty);
        }

        if (!Core.Drops.DropServers.CanShare(server))
        {
            return $"{ServerTitle(server)} isn't supported for shared data, so its drops aren't shared or pooled.";
        }

        return $"The rates are {ServerTitle(server)}'s own. Grey items haven't dropped there yet.";
    }

    private static string ServerTitle(string server) =>
        TlpServers.Find(server)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(server.ToLowerInvariant());

    private static string Join(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
}
