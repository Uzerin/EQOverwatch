namespace EQOverwatch.Core.Drops;

// One drop table for every server but the random loot ones: they share the same drops, and special loot only changes how often.
public sealed partial class DropStore
{
    /// <summary>
    /// The shared drop table: every mob and item seen on any server of <paramref name="servers"/> whose loot isn't random. The normal rate
    /// comes from normal servers and from doubled ones, whose drops count as half; servers with a loot bonus only add which items drop.
    /// With <paramref name="here"/> null the kills and drops are those behind the normal rate; with a server, they are that server's own
    /// (0 for what it hasn't seen).
    /// </summary>
    public IReadOnlyList<DropMobRow> SharedTable(string? here, IEnumerable<string> servers, DropScope scope)
    {
        List<string> all = servers.Append(here ?? string.Empty).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate)
        {
            Counted normal = Of(LootKind.Normal), doubled = Of(LootKind.Doubled), bonus = Of(LootKind.Bonus);
            Counted? own = here is null ? null : KeptLocked(new[] { here }, scope);
            var rows = new List<DropMobRow>();
            foreach ((int Zone, int Mob) mob in normal.Drops.Keys.Concat(doubled.Drops.Keys).Concat(bonus.Drops.Keys).Distinct())
            {
                int kills = normal.KillsOf(mob) + doubled.KillsOf(mob);
                var items = new List<DropItemRow>();
                foreach (int item in Items(normal, mob).Concat(Items(doubled, mob)).Concat(Items(bonus, mob)).Distinct())
                {
                    double drops = normal.DropsOf(mob, item) + doubled.DropsOf(mob, item) / 2.0;
                    items.Add(new DropItemRow(_names.ItemName(item),
                        own?.DropsOf(mob, item) ?? (int)Math.Round(drops, MidpointRounding.AwayFromZero))
                    {
                        NormalRate = drops > 0 && kills > 0 ? drops / kills : null,
                    });
                }

                rows.Add(new DropMobRow(_names.ZoneName(mob.Zone), _names.MobName(mob.Mob), own?.KillsOf(mob) ?? kills,
                    items.OrderByDescending(i => i.Drops).ThenByDescending(i => i.NormalRate ?? 0).ThenBy(i => i.Item, StringComparer.OrdinalIgnoreCase).ToList(),
                    (own ?? normal).Coin.GetValueOrDefault(mob)));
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
