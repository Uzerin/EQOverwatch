using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Drops;

// One drop table for every server but the random loot ones: they share the same drops, and special loot only changes how often. The random
// loot servers' table also lists what the others have seen, but gives them nothing.
public sealed partial class DropStore
{
    /// <summary>
    /// The shared drop table: every mob and item seen on any server of <paramref name="servers"/> whose loot isn't random. With
    /// <paramref name="here"/> null the kills and drops are those of the normal loot servers; with a server, that server's own; with
    /// <see cref="ServerNames.RandomLoot"/>, those of the random loot servers, whose own mobs and items are listed too. What only other
    /// servers have seen is listed with 0 drops.
    /// </summary>
    public IReadOnlyList<DropMobRow> SharedTable(string? here, IEnumerable<string> servers, DropScope scope)
    {
        List<string> all = servers.Append(here ?? string.Empty).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate)
        {
            Counted normal = Of(LootKind.Normal), bonus = Of(LootKind.Bonus);
            bool random = string.Equals(here, ServerNames.RandomLoot, StringComparison.OrdinalIgnoreCase);
            Counted own = here is null ? normal : random ? Of(LootKind.Random) : KeptLocked(new[] { here }, scope);
            Counted? also = random ? own : null;
            var rows = new List<DropMobRow>();
            foreach ((int Zone, int Mob) mob in normal.Drops.Keys.Concat(bonus.Drops.Keys).Concat(also?.Drops.Keys.AsEnumerable() ?? Array.Empty<(int, int)>()).Distinct())
            {
                List<DropItemRow> items = Items(normal, mob).Concat(Items(bonus, mob)).Concat(also is null ? Enumerable.Empty<int>() : Items(also, mob)).Distinct()
                    .Select(item => new DropItemRow(_names.ItemName(item), own.DropsOf(mob, item)))
                    .OrderByDescending(i => i.Drops).ThenBy(i => i.Item, StringComparer.OrdinalIgnoreCase).ToList();
                rows.Add(new DropMobRow(_names.ZoneName(mob.Zone), _names.MobName(mob.Mob), own.KillsOf(mob), items, own.Coin.GetValueOrDefault(mob)));
            }

            return rows.OrderByDescending(r => r.Kills).ThenBy(r => r.Mob, StringComparer.OrdinalIgnoreCase).ToList();
        }

        Counted Of(LootKind kind) => KeptLocked(all.Where(s => DropServers.Kind(s) == kind).ToList(), scope);

        static IEnumerable<int> Items(Counted counted, (int, int) mob) =>
            counted.Drops.TryGetValue(mob, out Dictionary<int, int>? items) ? items.Keys : Enumerable.Empty<int>();
    }

    private readonly Dictionary<string, (long State, Counted Counted)> _kept = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The servers' counts, kept until one of their own kills, drops or merged tables changes: a kill on one server counts only that
    /// server again, not all of them.
    /// </summary>
    private Counted KeptLocked(IReadOnlyCollection<string> servers, DropScope scope)
    {
        var ids = new HashSet<int>(servers.Select(s => _names.FindServer(s)).Where(id => id >= 0));
        long state = 17;
        foreach (Event e in _events)
        {
            if (ids.Contains(e.Server))
            {
                state = unchecked((state * 31) + e.GetHashCode());
            }
        }

        foreach (int id in ids.Order())
        {
            state = unchecked((state * 31) + id);
            if (_merged.TryGetValue(id, out Merged? merged))
            {
                state = unchecked((((state * 31) + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(merged)) * 31) + OwnSinceLocked(id, merged));
            }
        }

        string key = scope + "|" + string.Join("|", servers.Order(StringComparer.OrdinalIgnoreCase));
        if (!_kept.TryGetValue(key, out (long State, Counted Counted) kept) || kept.State != state)
        {
            kept = (state, CountLocked(servers, scope));
            _kept[key] = kept;
        }

        return kept.Counted;
    }
}
