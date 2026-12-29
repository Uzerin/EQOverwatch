using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Experience;

/// <summary>What decides a normal kill's experience, and the day it was made on (its server's rate and hot zones follow from that).</summary>
/// <param name="Group">1 to 5; 5 stands for a full group (5 or 6).</param>
/// <param name="Day">The Pacific day (<see cref="DateOnly.DayNumber"/>).</param>
public readonly record struct DayKill(int Level, int MobLevel, string Zone, int Group, int Day);

/// <summary>One character's kills of a kind on a day; <paramref name="Percent"/> is their experience together, as the log shows it.</summary>
public sealed record DayKillRow(string Server, string Character, DayKill Kill, int Kills, double Percent);

/// <summary>Whether a zone was the hot zone of its level when a kill was made.</summary>
public enum ZoneHeat
{
    Normal = 0,
    Hot = 1,

    /// <summary>It is in a hot zone rotation, and nobody saw which zone was hot then.</summary>
    Unknown = 2,
}

/// <summary>What one player got per kill for a character level, mob level and zone on a server.</summary>
/// <param name="Average">Percent of a level per kill in a full group, without the perk, at a 100% rate when <paramref name="Rated"/>.</param>
/// <param name="Rated">The server's experience rate is published, and taken out.</param>
public sealed record ExpCell(string Server, string Player, int Level, int MobLevel, string Zone, ZoneHeat Heat, int Kills, double Average, bool Rated);

/// <summary>A zone's experience compared with the middle zone (1.00).</summary>
/// <param name="Matchups">Character and mob level pairs it was compared on with another zone.</param>
/// <param name="Linked">False while no matchup connects it with the other zones.</param>
public sealed record ZoneModifier(string Zone, ZoneHeat Heat, double Value, int Matchups, bool Linked)
{
    public bool Known => Linked && Matchups >= ExpByLevel.MatchupsNeeded;
}

/// <summary>The zones' modifiers, and what else was worked out with them.</summary>
/// <param name="Offsets">How much more than its server's published rate each (server, player) gets; for servers without one, the rate itself.</param>
public sealed record ZoneModifiers(IReadOnlyList<ZoneModifier> Zones, IReadOnlyDictionary<(string Server, string Player), double> Offsets)
{
    public static ZoneModifiers None { get; } = new(Array.Empty<ZoneModifier>(), new Dictionary<(string, string), double>());

    public ZoneModifier? Of(string zone, ZoneHeat heat) =>
        Zones.FirstOrDefault(z => z.Heat == heat && z.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase));

    /// <summary>The hot zone bonus (1.25 is 25% more), from zones known both while hot and not; null until there is one.</summary>
    public double? HotBonus
    {
        get
        {
            List<double> ratios = Zones.Where(z => z is { Heat: ZoneHeat.Hot, Known: true })
                .Select(hot => Of(hot.Zone, ZoneHeat.Normal) is { Known: true } normal ? hot.Value / normal.Value : 0).Where(r => r > 0).Order().ToList();
            return ratios.Count == 0 ? null : ratios[ratios.Count / 2];
        }
    }
}

/// <summary>
/// Experience per kill by character level, mob level and zone, and the zones' experience modifiers. The log only shows percentages of a
/// level, so a modifier says how a zone compares with the others, not the game's own number.
/// </summary>
public static class ExpByLevel
{
    /// <summary>A kill never gives more than 7.5% of a level before bonuses; kills near it hide what they were worth.</summary>
    public const double Cap = 7.4;

    /// <summary>The Adventurer's Perk multiplies experience by this.</summary>
    public const double Perk = 1.05;

    /// <summary>Matchups before a modifier is shown.</summary>
    public const int MatchupsNeeded = 3;

    /// <summary>Kills before an amount counts as well known.</summary>
    public const int KillsNeeded = 5;

    public static int Day(DateTime utc) => TlpServers.Today(utc).DayNumber;

    /// <summary>One player's amounts per server, from kills per day.</summary>
    /// <param name="heat">Whether a zone was hot on a server on a day.</param>
    /// <param name="skip">Days a zone gave bonus experience (Resource Hunter servers): left out.</param>
    public static IReadOnlyList<ExpCell> Cells(IEnumerable<DayKillRow> rows, string player, bool hasPerk, Func<string, string, int, ZoneHeat> heat,
        Func<string, string, int, bool> skip)
    {
        rows = WithoutOddDays(rows as IReadOnlyList<DayKillRow> ?? rows.ToList());
        var sums = new Dictionary<(string Server, int Level, int MobLevel, string Zone, ZoneHeat Heat), (int Kills, double Percent, bool Rated)>();
        foreach (DayKillRow row in rows)
        {
            DayKill k = row.Kill;
            if (skip(row.Server, k.Zone, k.Day))
            {
                continue;
            }

            double? rate = RateOn(row.Server, k.Day);
            double percent = row.Percent * GroupShare.ToAlone(k.Group) / GroupShare.FullFactor / (hasPerk ? Perk : 1) / (rate ?? 1);
            var id = (row.Server, k.Level, k.MobLevel, k.Zone, heat(row.Server, k.Zone, k.Day));
            (int Kills, double Percent, bool Rated) had = sums.GetValueOrDefault(id);
            sums[id] = (had.Kills + row.Kills, had.Percent + percent, rate is not null);
        }

        return sums.Select(s => new ExpCell(s.Key.Server, player, s.Key.Level, s.Key.MobLevel, s.Key.Zone, s.Key.Heat, s.Value.Kills,
            s.Value.Percent / s.Value.Kills, s.Value.Rated)).ToList();
    }

    /// <summary>
    /// Leaves out a server's days whose kills all gave more (or less) than the same kills on other days, after the published rate: a bonus
    /// weekend. It takes three days with the same kills and five kills on the odd day to tell.
    /// </summary>
    public static IReadOnlyList<DayKillRow> WithoutOddDays(IReadOnlyList<DayKillRow> rows)
    {
        var odd = new HashSet<(string, int)>();
        foreach (var server in rows.GroupBy(r => r.Server))
        {
            var off = new Dictionary<int, List<(double Ratio, int Kills)>>();
            foreach (var same in server.GroupBy(r => (r.Kill.Level, r.Kill.MobLevel, r.Kill.Zone, r.Kill.Group)))
            {
                var days = same.GroupBy(r => r.Kill.Day)
                    .Select(d => (Day: d.Key, Kills: d.Sum(r => r.Kills), Average: d.Sum(r => r.Percent) / d.Sum(r => r.Kills) / (RateOn(server.Key, d.Key) ?? 1))).ToList();
                if (days.Count < 3)
                {
                    continue;
                }

                double usual = days.Select(d => d.Average).Order().ElementAt(days.Count / 2);
                foreach (var d in days.Where(_ => usual > 0))
                {
                    if (!off.TryGetValue(d.Day, out var list))
                    {
                        off[d.Day] = list = new();
                    }

                    list.Add((d.Average / usual, d.Kills));
                }
            }

            foreach ((int day, var list) in off)
            {
                int kills = list.Sum(l => l.Kills), seen = 0;
                double ratio = list.OrderBy(l => l.Ratio).First(l => (seen += l.Kills) * 2 >= kills).Ratio;
                if (kills >= 5 && ratio is < 0.87 or > 1.15)
                {
                    odd.Add((server.Key, day));
                }
            }
        }

        return odd.Count == 0 ? rows : rows.Where(r => !odd.Contains((r.Server, r.Kill.Day))).ToList();
    }

    /// <summary>A server's published experience rate on a day (1 is normal), or null when it publishes none.</summary>
    public static double? RateOn(string server, int day) =>
        TlpServers.Find(server)?.ExperienceOn(DateOnly.FromDayNumber(day)) is > 0 and double rate ? rate / 100 : null;

    /// <summary>
    /// Fits every amount as (what the two levels give) x (the zone) x (the player's server). The published rates are already out, so a
    /// player's own factor stays near 1 on those servers and is free on others. Amounts that don't fit (a potion, a named mob nobody
    /// marked) lose their weight, so they can't pull a zone.
    /// </summary>
    public static ZoneModifiers Fit(IReadOnlyList<ExpCell> cells)
    {
        List<ExpCell> used = cells.Where(c => c.Heat != ZoneHeat.Unknown && c.Average > 0 && c.Kills > 0).ToList();
        if (used.Count == 0)
        {
            return ZoneModifiers.None;
        }

        var levels = new Dictionary<(int, int), int>();
        var zones = new Dictionary<(string Zone, ZoneHeat Heat), int>();
        var players = new Dictionary<(string Server, string Player), int>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static int Id<T>(Dictionary<T, int> ids, T key) where T : notnull
        {
            if (!ids.TryGetValue(key, out int id))
            {
                ids[key] = id = ids.Count;
            }

            return id;
        }

        var obs = new (int A, int B, int U, double Y, double N)[used.Count];
        var rated = new List<bool>();
        for (int i = 0; i < used.Count; i++)
        {
            ExpCell c = used[i];
            string name = names.TryGetValue(c.Zone, out string? known) ? known : names[c.Zone] = c.Zone;
            int u = Id(players, (c.Server, c.Player));
            if (u == rated.Count)
            {
                rated.Add(c.Rated);
            }

            obs[i] = (Id(levels, (c.Level, c.MobLevel)), Id(zones, (name, c.Heat)), u, Math.Log(c.Average), Math.Min(c.Kills, 20));
        }

        var a = new double[levels.Count];
        var b = new double[zones.Count];
        var p = new double[players.Count];
        var w = obs.Select(o => o.N).ToArray();
        double moved = 0;
        void Step(double[] x, Func<int, int> index, Func<int, double> hold)
        {
            var sum = new double[x.Length];
            var weight = new double[x.Length];
            for (int i = 0; i < obs.Length; i++)
            {
                var o = obs[i];
                int at = index(i);
                sum[at] += w[i] * (o.Y - a[o.A] - b[o.B] - p[o.U] + x[at]);
                weight[at] += w[i];
            }

            for (int i = 0; i < x.Length; i++)
            {
                double to = sum[i] / (weight[i] + hold(i));
                moved = Math.Max(moved, Math.Abs(to - x[i]));
                x[i] = to;
            }
        }

        const double Fine = 0.03; // amounts within 3% of the fit count in full
        for (int round = 0; round < 40; round++)
        {
            for (int i = 0; round > 0 && i < obs.Length; i++)
            {
                var o = obs[i];
                w[i] = o.N * Fine / Math.Max(Fine, Math.Abs(o.Y - a[o.A] - b[o.B] - p[o.U]));
            }

            moved = 1;
            for (int sweep = 0; sweep < 100 && moved > 1e-6; sweep++)
            {
                moved = 0;
                Step(a, i => obs[i].A, _ => 1e-9);
                Step(b, i => obs[i].B, _ => 1e-3);
                Step(p, i => obs[i].U, i => rated[i] ? 50 : 1e-2);
            }
        }

        // A matchup of a zone: a pair of levels another zone has too. Zones are linked when matchups connect them.
        var parent = Enumerable.Range(0, zones.Count).ToArray();
        int Root(int z) => parent[z] == z ? z : parent[z] = Root(parent[z]);
        var matchups = new int[zones.Count];
        foreach (var pair in obs.GroupBy(o => o.A))
        {
            List<int> there = pair.GroupBy(o => o.B).Where(g => g.Sum(o => o.N) >= 2).Select(g => g.Key).ToList();
            if (there.Count < 2)
            {
                continue;
            }

            foreach (int z in there)
            {
                matchups[z]++;
                parent[Root(z)] = Root(there[0]);
            }
        }

        // Zones that aren't connected (low and high level ones, say) can't be compared: the group with the most known zones is shown.
        var normal = zones.Where(z => z.Key.Heat == ZoneHeat.Normal).Select(z => z.Value).ToHashSet();
        int main = Enumerable.Range(0, zones.Count).GroupBy(Root).OrderByDescending(g => g.Any(z => normal.Contains(z) && matchups[z] >= MatchupsNeeded))
            .ThenByDescending(g => g.Count(z => matchups[z] >= MatchupsNeeded)).ThenByDescending(g => g.Sum(z => matchups[z])).First().Key;
        List<double> middle = zones.Where(z => z.Key.Heat == ZoneHeat.Normal && Root(z.Value) == main && matchups[z.Value] >= MatchupsNeeded)
            .Select(z => b[z.Value]).Order().ToList();
        double one = middle.Count == 0 ? 0 : middle.Count % 2 == 1 ? middle[middle.Count / 2] : (middle[(middle.Count / 2) - 1] + middle[middle.Count / 2]) / 2;
        return new ZoneModifiers(
            zones.Select(z => new ZoneModifier(z.Key.Zone, z.Key.Heat, Math.Exp(b[z.Value] - one), matchups[z.Value], middle.Count > 0 && Root(z.Value) == main))
                .OrderBy(z => z.Zone, StringComparer.OrdinalIgnoreCase).ThenBy(z => z.Heat).ToList(),
            players.ToDictionary(x => x.Key, x => Math.Exp(p[x.Value])));
    }

    /// <summary>
    /// The experience per kill by character and mob level in one zone: on one server, or on every server at a 100% rate
    /// (<paramref name="server"/> null; servers without a published rate join in once the fit knows theirs).
    /// </summary>
    /// <param name="hot">The kills made while the zone was hot, instead of the others.</param>
    public static IReadOnlyDictionary<(int Level, int MobLevel), (double Average, int Kills)> Table(
        IEnumerable<ExpCell> cells, ZoneModifiers fit, string? server, string zone, bool hot)
    {
        var table = new Dictionary<(int, int), (double Average, int Kills)>();
        foreach (ExpCell c in cells)
        {
            if (!c.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase) || (c.Heat == ZoneHeat.Hot) != hot
                || (server is not null && !c.Server.Equals(server, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            double average = c.Average;
            if (server is null && !c.Rated)
            {
                if (!fit.Offsets.TryGetValue((c.Server, c.Player), out double offset) || fit.Of(c.Zone, c.Heat) is not { Known: true })
                {
                    continue;
                }

                average /= offset;
            }

            (double Average, int Kills) had = table.GetValueOrDefault((c.Level, c.MobLevel));
            int kills = had.Kills + c.Kills;
            table[(c.Level, c.MobLevel)] = (((had.Average * had.Kills) + (average * c.Kills)) / kills, kills);
        }

        return table;
    }

    /// <summary>The upload: gzip JSON { format, rated, rows: [[zone, heat, level, mob level, kills, average], …] }; no names.</summary>
    public static byte[] Pack(IEnumerable<ExpCell> cells)
    {
        List<ExpCell> all = cells.ToList();
        string json = JsonSerializer.Serialize(new
        {
            format = Format,
            rated = all.Count > 0 && all[0].Rated ? 1 : 0,
            rows = all.OrderBy(c => c.Zone, StringComparer.Ordinal).ThenBy(c => c.Level).ThenBy(c => c.MobLevel).Take(MaxRows)
                .Select(c => new object[] { c.Zone, (int)c.Heat, c.Level, c.MobLevel, c.Kills, Math.Round(c.Average, 4) }),
        });
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(json));
        }

        return output.ToArray();
    }

    public const string Format = "EQOverwatchExpByLevel";

    /// <summary>The most rows one install shares per server.</summary>
    public const int MaxRows = 6000;

    /// <summary>The service's answer: { players: [{ v, r, rows }] }, each a player on a server, not named.</summary>
    public static IReadOnlyList<ExpCell> Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var cells = new List<ExpCell>();
        int player = 0;
        foreach (JsonElement one in doc.RootElement.GetProperty("players").EnumerateArray())
        {
            string server = one.GetProperty("v").GetString() ?? string.Empty;
            bool rated = one.GetProperty("r").GetInt32() == 1;
            string name = "p" + (++player).ToString(CultureInfo.InvariantCulture);
            foreach (JsonElement row in one.GetProperty("rows").EnumerateArray())
            {
                cells.Add(new ExpCell(server, name, row[2].GetInt32(), row[3].GetInt32(), row[0].GetString() ?? string.Empty,
                    (ZoneHeat)row[1].GetInt32(), row[4].GetInt32(), row[5].GetDouble(), rated));
            }
        }

        return cells;
    }
}

/// <summary>Which zones were hot on which day, from the hot zones seen: they only change with a game update.</summary>
public sealed class HotZoneDays
{
    private const int SerpentsSpine = 13; // the expansion that brought hot zones

    private readonly List<DateOnly> _updates;
    private readonly ILookup<string, HotZoneSighting> _sightings;
    private readonly Dictionary<(string Server, string Zone, int Period), ZoneHeat> _known = new();

    /// <param name="updates">The days of the game updates known, in any order. Before the first of them, updates count as made on third Wednesdays.</param>
    public HotZoneDays(IEnumerable<HotZoneSighting> sightings, IEnumerable<DateOnly> updates)
    {
        _updates = updates.Distinct().Order().ToList();
        _sightings = sightings.ToLookup(s => s.Server, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The day the hot zones of <paramref name="day"/> came in.</summary>
    public DateOnly Since(DateOnly day)
    {
        if (_updates.Count > 0 && day >= _updates[0])
        {
            return _updates.Last(u => u <= day);
        }

        DateOnly third = ThirdWednesday(day.Year, day.Month);
        DateOnly before = day.AddMonths(-1);
        return third <= day ? third : ThirdWednesday(before.Year, before.Month);
    }

    private static DateOnly ThirdWednesday(int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        return first.AddDays((((int)DayOfWeek.Wednesday - (int)first.DayOfWeek + 7) % 7) + 14);
    }

    public ZoneHeat On(string server, string zone, int day)
    {
        DateOnly date = DateOnly.FromDayNumber(day);
        DateOnly since = Since(date);
        if (_known.TryGetValue((server, zone, since.DayNumber), out ZoneHeat heat))
        {
            return heat;
        }

        return _known[(server, zone, since.DayNumber)] = Find(server, zone, since, date);
    }

    private ZoneHeat Find(string server, string zone, DateOnly since, DateOnly date)
    {
        HotZoneLevel? level = HotZones.Levels.FirstOrDefault(l => HotZones.Match(l.Level, zone) is not null);
        if (level is null || (TlpServers.Find(server) is { } tlp && !tlp.OpenExpansions(date).Contains(Math.Max(SerpentsSpine, level.Expansion))))
        {
            return ZoneHeat.Normal;
        }

        string name = HotZones.Match(level.Level, zone)!;
        List<HotZoneSighting> seen = _sightings[server].Where(s => s.Level == level.Level && level.Zones.Any(z => z.Name == s.Zone)
            && Since(TlpServers.Today(DateTimeOffset.FromUnixTimeSeconds(s.Seen).UtcDateTime)) == since).ToList();
        HotZoneSighting? pick = seen.Where(s => s.IsNamed).MaxBy(s => s.Seen) ?? seen.MaxBy(s => s.Seen);
        return pick is null ? ZoneHeat.Unknown : pick.Zone == name ? ZoneHeat.Hot : ZoneHeat.Normal;
    }
}
