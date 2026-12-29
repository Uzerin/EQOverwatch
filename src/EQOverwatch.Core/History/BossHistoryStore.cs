using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.History;

/// <summary>One finished fight, kept for the boss history.</summary>
/// <param name="Boss">The mob's name.</param>
/// <param name="Start">Log time the fight began (together with the boss it identifies the fight).</param>
/// <param name="Seconds">How long the fight lasted.</param>
/// <param name="Damage">Total damage the raid dealt.</param>
/// <param name="Players">How many attackers took part.</param>
/// <param name="Deaths">How many deaths there were.</param>
/// <param name="Killed">True when the boss died.</param>
/// <param name="Character">The character whose log the fight came from. Kept in the background and never shown; null for fights saved by older versions.</param>
/// <param name="Server">The server of that character's log (kept with <paramref name="Character"/>).</param>
/// <param name="Zone">The zone the fight was in ("You have entered ..."); null when it is not known.</param>
public sealed record BossFight(
    string Boss, DateTime Start, double Seconds, long Damage, int Players, int Deaths, bool Killed,
    string? Character = null, string? Server = null, string? Zone = null)
{
    /// <summary>The raid's damage per second over the fight.</summary>
    [JsonIgnore]
    public double Dps => Seconds > 0 ? Damage / Seconds : 0;
}

/// <summary>Every kill of one boss, fastest first, with the fights that ended without a kill and the figures the kills add up to.</summary>
public sealed record BossKillReport(
    string Boss, IReadOnlyList<BossFight> Kills, IReadOnlyList<BossFight> Attempts, double FastestSeconds, double AverageSeconds, double BestDps);

/// <summary>
/// How a boss's kills have gone over time. The recent kills are the latest half of the kills (at most five); the earlier ones are the
/// kills before them. Times are in seconds; DPS is the raid's damage per second.
/// </summary>
public sealed record BossTrend(
    int Kills, IReadOnlyList<BossFight> Chronological, double FirstSeconds, double LatestSeconds,
    int RecentCount, double RecentAverageSeconds, double EarlierAverageSeconds, double RecentDps, double EarlierDps)
{
    /// <summary>True when there are enough kills to compare recent ones with earlier ones.</summary>
    public bool CanCompare => Kills >= 3;

    /// <summary>One sentence about the trend, such as "Latest kill 2:58, 0:24 faster than the first (3:22). The last 3 kills averaged 3:01 against 3:15 before, raid DPS up 6%."</summary>
    public string Describe()
    {
        string latest = BossHistoryStore.FormatDuration(LatestSeconds);
        string first = BossHistoryStore.FormatDuration(FirstSeconds);
        double change = FirstSeconds - LatestSeconds;
        string versusFirst = Math.Abs(change) < 1
            ? $"about the same as the first ({first})"
            : $"{BossHistoryStore.FormatDuration(Math.Abs(change))} {(change > 0 ? "faster" : "slower")} than the first ({first})";
        string text = $"Latest kill {latest}, {versusFirst}.";
        if (!CanCompare)
        {
            return text;
        }

        string recent = BossHistoryStore.FormatDuration(RecentAverageSeconds);
        string earlier = BossHistoryStore.FormatDuration(EarlierAverageSeconds);
        text += $" The last {RecentCount} kills averaged {recent} against {earlier} before";
        if (EarlierDps > 0 && RecentDps > 0)
        {
            double percent = (RecentDps - EarlierDps) / EarlierDps * 100.0;
            text += Math.Abs(percent) < 1
                ? ", raid DPS about the same."
                : string.Create(CultureInfo.InvariantCulture, $", raid DPS {(percent > 0 ? "up" : "down")} {Math.Abs(percent):0}%.");
        }
        else
        {
            text += ".";
        }

        return text;
    }
}

/// <summary>One row of the boss history: how a boss has gone.</summary>
public sealed record BossSummary(
    string Boss, int Kills, int Attempts, double FastestSeconds, double AverageSeconds, double BestDps, int MostPlayers, DateTime LastFought);

/// <summary>
/// Remembers every finished fight (kill or not) in a JSON file, so the boss history keeps growing after old log days drop out of
/// the loaded window. A fight is stored once, identified by boss and start time.
/// </summary>
public sealed class BossHistoryStore
{
    private const int MaxFights = 20_000;

    /// <summary>
    /// Fights already recorded with the tag they were recorded under. Fights never change (a changed fight is a new one), and the whole
    /// list is offered again each time any fight changes: only new or changed fights are looked at.
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EncounterSnapshot, string> _seen = new();
    private const double MinSeconds = 5.0;
    private const double OverlapSlackSeconds = 8.0;

    private readonly object _gate = new();
    private readonly Dictionary<string, BossFight> _fights = new(StringComparer.OrdinalIgnoreCase);
    private string? _filePath;

    public event Action? Changed;

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _filePath = path;
            try
            {
                if (File.Exists(path))
                {
                    List<BossFight>? saved = JsonSerializer.Deserialize<List<BossFight>>(File.ReadAllText(path));
                    foreach (BossFight fight in saved ?? new List<BossFight>())
                    {
                        _fights[Key(fight)] = fight with { Zone = KillZone(fight.Zone) };
                    }

                    if (RemoveMisfiled(_fights) > 0)
                    {
                        Save();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // a damaged file starts empty
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Adds the finished fights in <paramref name="snapshots"/>, tagged with the <paramref name="character"/> and <paramref name="server"/> of the
    /// log they came from (the tag is kept in the background). With no character the fights came from every log combined: each keeps its
    /// own server, and replaces the same fight read from any one character's log. Returns how many were new.
    /// </summary>
    public int Record(IEnumerable<EncounterSnapshot> snapshots, string? character = null, string? server = null)
    {
        int added = 0;
        lock (_gate)
        {
            // Each boss's saved fights, so the overlap check below looks only at that boss (not every fight, for every fight)
            Dictionary<string, HashSet<string>>? byBoss = null;
            string tag = $"{character}|{server}";
            foreach (EncounterSnapshot s in snapshots)
            {
                if (s.IsActive || s.DurationSeconds < MinSeconds)
                {
                    continue;
                }

                if (_seen.TryGetValue(s, out string? seenTag) && (seenTag == tag || (string.IsNullOrWhiteSpace(character) && !seenTag.StartsWith('|'))))
                {
                    continue; // already filed, or filed under the log it was read from (not filed again as every log combined)
                }

                _seen.AddOrUpdate(s, tag);

                var fight = new BossFight(
                    s.TargetName, s.StartTime, s.DurationSeconds, s.TotalDamage,
                    s.Participants.Count, s.DeathRows.Count, s.Killed,
                    string.IsNullOrWhiteSpace(character) ? null : character.Trim(),
                    !string.IsNullOrWhiteSpace(server) ? server.Trim() : string.IsNullOrWhiteSpace(s.Server) ? null : s.Server.Trim(),
                    KillZone(s.Zone));
                string key = Key(fight);
                if (_fights.TryGetValue(key, out BossFight? same) && (same == fight || (fight.Zone is null && same.Zone is not null && same == fight with { Zone = same.Zone })))
                {
                    continue; // the same fight, or the same one read again without its zone
                }

                if (fight.Zone is null && same?.Zone is not null && same.Boss.Equals(fight.Boss, StringComparison.OrdinalIgnoreCase))
                {
                    fight = fight with { Zone = same.Zone }; // keep a zone found earlier
                }

                // The same boss in the same stretch of time (names compared without regard to capitals) is one fight. Older builds
                // could save a single fight in pieces, and a log read again should replace them rather than sit beside them.
                // Two characters' logs of the same fight are kept apart; a fight with no character (saved by an older build) is
                // replaced by the same fight from any character's log.
                double end = fight.Seconds + OverlapSlackSeconds;
                if (byBoss is null)
                {
                    byBoss = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, BossFight> saved in _fights)
                    {
                        BossKeys(byBoss, saved.Value.Boss).Add(saved.Key);
                    }
                }

                HashSet<string> sameBoss = BossKeys(byBoss, fight.Boss);
                List<string> overlapping = sameBoss
                    .Select(k => new KeyValuePair<string, BossFight>(k, _fights[k]))
                    .Where(f => SameSource(f.Value, fight)
                                && f.Value.Start <= fight.Start.AddSeconds(end)
                                && f.Value.Start.AddSeconds(f.Value.Seconds + OverlapSlackSeconds) >= fight.Start)
                    .Select(f => f.Key)
                    .ToList();
                if (!fight.Killed && overlapping.Any(k => _fights[k].Killed))
                {
                    continue; // a partial read must not undo a kill already on record
                }

                if (fight.Character is not null && overlapping.Any(k => IsCombined(_fights[k])))
                {
                    continue; // one character's log of a fight already read from every log combined
                }

                foreach (string old in overlapping)
                {
                    _fights.Remove(old);
                    sameBoss.Remove(old);
                }

                if (_fights.TryGetValue(key, out BossFight? replaced) && !replaced.Boss.Equals(fight.Boss, StringComparison.OrdinalIgnoreCase))
                {
                    BossKeys(byBoss, replaced.Boss).Remove(key);
                }

                _fights[key] = fight;
                sameBoss.Add(key);
                added++;
            }

            if (added > 0)
            {
                if (_fights.Count > MaxFights)
                {
                    foreach (string old in _fights.OrderBy(f => f.Value.Start).Take(_fights.Count - MaxFights).Select(f => f.Key).ToList())
                    {
                        _fights.Remove(old);
                    }
                }

                Save();
            }
        }

        if (added > 0)
        {
            Changed?.Invoke();
        }

        return added;
    }

    /// <summary>
    /// Takes out fights filed under one character's log that are copies of a fight read from every log combined (same mob, start, length
    /// and damage). 1.24.0 and earlier could file every saved fight under the last log read on its own, so each kill was listed twice.
    /// Returns how many were taken out.
    /// </summary>
    internal static int RemoveMisfiled(Dictionary<string, BossFight> fights)
    {
        var combined = new HashSet<(string, DateTime, double, long)>();
        foreach (BossFight f in fights.Values)
        {
            if (string.IsNullOrEmpty(f.Character))
            {
                combined.Add((f.Boss.ToUpperInvariant(), f.Start, f.Seconds, f.Damage));
            }
        }

        List<string> copies = fights
            .Where(f => !string.IsNullOrEmpty(f.Value.Character)
                        && combined.Contains((f.Value.Boss.ToUpperInvariant(), f.Value.Start, f.Value.Seconds, f.Value.Damage)))
            .Select(f => f.Key)
            .ToList();
        foreach (string key in copies)
        {
            fights.Remove(key);
        }

        return copies.Count;
    }

    private static HashSet<string> BossKeys(Dictionary<string, HashSet<string>> byBoss, string boss)
    {
        if (!byBoss.TryGetValue(boss, out HashSet<string>? keys))
        {
            keys = new HashSet<string>(StringComparer.Ordinal);
            byBoss[boss] = keys;
        }

        return keys;
    }

    /// <summary>
    /// Fills in the zone of saved fights that have none, using <paramref name="zoneOf"/> (null: still unknown). Saves once and returns how
    /// many fights got a zone.
    /// </summary>
    public int FillZones(Func<BossFight, string?> zoneOf)
    {
        ArgumentNullException.ThrowIfNull(zoneOf);
        int filled = 0;
        lock (_gate)
        {
            foreach (KeyValuePair<string, BossFight> pair in _fights.Where(f => f.Value.Zone is null).ToList())
            {
                if (KillZone(zoneOf(pair.Value)) is { } zone)
                {
                    _fights[pair.Key] = pair.Value with { Zone = zone };
                    filled++;
                }
            }

            if (filled > 0)
            {
                Save();
            }
        }

        if (filled > 0)
        {
            Changed?.Invoke();
        }

        return filled;
    }

    /// <summary>The zone a fight counts in: null when it isn't known, or nothing is fought there.</summary>
    private static string? KillZone(string? zone) => Maps.ZoneNames.ForKill(zone) is { Length: > 0 } known ? known : null;

    /// <summary>Once every log's visits are known: fights in the newer version of a zone get its name. Returns how many did.</summary>
    public int SplitZones()
    {
        int moved = 0;
        lock (_gate)
        {
            foreach (KeyValuePair<string, BossFight> pair in _fights.Where(f => Maps.ZoneVersions.Find(f.Value.Zone) is not null).ToList())
            {
                BossFight f = pair.Value;
                string zone = Maps.ZoneVisits.NameAt(f.Zone!, f.Start, f.Character, f.Server);
                zone = Maps.ZoneVersions.NameFor(zone, f.Boss) ?? zone;
                if (zone != f.Zone)
                {
                    _fights[pair.Key] = f with { Zone = zone };
                    moved++;
                }
            }

            if (moved > 0)
            {
                Save();
            }
        }

        if (moved > 0)
        {
            Changed?.Invoke();
        }

        return moved;
    }

    public IReadOnlyList<BossFight> Fights()
    {
        lock (_gate)
        {
            return _fights.Values.ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _fights.Clear();
            _seen.Clear();
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// True when two fights may be the same fight: on the same server (when both know it), and either has no character (read from every
    /// log combined, or saved by an older build) or both came from the same character's log.
    /// </summary>
    private static bool SameSource(BossFight a, BossFight b) =>
        (string.IsNullOrEmpty(a.Server) || string.IsNullOrEmpty(b.Server) || a.Server.Equals(b.Server, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrEmpty(a.Character) || string.IsNullOrEmpty(b.Character)
            || a.Character.Equals(b.Character, StringComparison.OrdinalIgnoreCase));

    /// <summary>A fight read from every log combined (1.0.63 on): no character, but a server.</summary>
    private static bool IsCombined(BossFight fight) => string.IsNullOrEmpty(fight.Character) && !string.IsNullOrEmpty(fight.Server);

    /// <summary>The fights on <paramref name="server"/> (fights whose server is not known count for every server); every fight with no server.</summary>
    public static IReadOnlyList<BossFight> OnServer(IEnumerable<BossFight> fights, string? server) =>
        string.IsNullOrWhiteSpace(server)
            ? fights.ToList()
            : fights.Where(f => string.IsNullOrEmpty(f.Server) || f.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The fights that belong to the log of <paramref name="character"/> on <paramref name="server"/>: the ones tagged with that character,
    /// plus fights with no character (saved by an older build), which count for every log until that log is read again. With no
    /// character, every fight.
    /// </summary>
    public static IReadOnlyList<BossFight> ForLog(IEnumerable<BossFight> fights, string? character, string? server)
    {
        if (string.IsNullOrWhiteSpace(character))
        {
            return fights.ToList();
        }

        return fights
            .Where(f => string.IsNullOrEmpty(f.Character)
                        || (f.Character.Equals(character, StringComparison.OrdinalIgnoreCase)
                            && (string.IsNullOrEmpty(f.Server) || string.IsNullOrWhiteSpace(server)
                                || f.Server.Equals(server, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }

    /// <summary>
    /// One summary per mob for the mob history. The mobs come from every fight in <paramref name="all"/> (so the list is the same whichever
    /// log is loaded); the figures come only from <paramref name="loaded"/>, the fights of the loaded log. A mob the loaded log never
    /// fought is listed with no kills and no attempts. Mobs fought in the loaded log come first, most recent first.
    /// </summary>
    public static IReadOnlyList<BossSummary> SummarizeMobs(IEnumerable<BossFight> all, IEnumerable<BossFight> loaded, int minPlayers = 1)
    {
        List<BossSummary> own = Summarize(loaded, minPlayers).ToList();
        var seen = new HashSet<string>(own.Select(s => s.Boss), StringComparer.OrdinalIgnoreCase);
        IEnumerable<BossSummary> others = all
            .Where(f => f.Players >= minPlayers && !seen.Contains(f.Boss))
            .GroupBy(f => f.Boss, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BossSummary(g.Key, 0, 0, 0, 0, 0, 0, default))
            .OrderBy(s => s.Boss, StringComparer.OrdinalIgnoreCase);
        return own.Concat(others).ToList();
    }

    /// <summary>One summary per boss, for fights of at least <paramref name="minPlayers"/> attackers, most recently fought first.</summary>
    public static IReadOnlyList<BossSummary> Summarize(IEnumerable<BossFight> fights, int minPlayers = 1)
    {
        return fights
            .Where(f => f.Players >= minPlayers)
            .GroupBy(f => f.Boss, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                List<BossFight> kills = g.Where(f => f.Killed).ToList();
                return new BossSummary(
                    g.Key,
                    kills.Count,
                    g.Count() - kills.Count,
                    kills.Count == 0 ? 0 : kills.Min(f => f.Seconds),
                    kills.Count == 0 ? 0 : kills.Average(f => f.Seconds),
                    (kills.Count == 0 ? g.ToList() : kills).Max(f => f.Seconds > 0 ? f.Damage / f.Seconds : 0),
                    g.Max(f => f.Players),
                    g.Max(f => f.Start));
            })
            .OrderByDescending(s => s.LastFought)
            .ToList();
    }

    /// <summary>
    /// The kills of <paramref name="boss"/> (names compared without regard to capitals), fastest first, from fights of at least
    /// <paramref name="minPlayers"/> attackers; the other fights are its attempts.
    /// </summary>
    public static BossKillReport KillReport(IEnumerable<BossFight> fights, string boss, int minPlayers = 1)
    {
        List<BossFight> all = fights
            .Where(f => f.Players >= minPlayers && f.Boss.Equals(boss, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Start)
            .ToList();
        List<BossFight> kills = all.Where(f => f.Killed).OrderBy(f => f.Seconds).ThenByDescending(f => f.Start).ToList();
        return new BossKillReport(
            boss,
            kills,
            all.Where(f => !f.Killed).ToList(),
            kills.Count == 0 ? 0 : kills.Min(f => f.Seconds),
            kills.Count == 0 ? 0 : kills.Average(f => f.Seconds),
            kills.Count == 0 ? 0 : kills.Max(f => f.Dps));
    }

    /// <summary>The trend of <paramref name="kills"/> (in any order), or null when there are none.</summary>
    public static BossTrend? Trend(IEnumerable<BossFight> kills)
    {
        List<BossFight> ordered = kills.Where(k => k.Killed).OrderBy(k => k.Start).ToList();
        if (ordered.Count == 0)
        {
            return null;
        }

        int recentCount = Math.Min(5, (ordered.Count + 1) / 2);
        List<BossFight> recent = ordered.Skip(ordered.Count - recentCount).ToList();
        List<BossFight> earlier = ordered.Take(ordered.Count - recentCount).ToList();
        return new BossTrend(
            ordered.Count, ordered, ordered[0].Seconds, ordered[^1].Seconds, recentCount,
            recent.Average(k => k.Seconds), earlier.Count == 0 ? 0 : earlier.Average(k => k.Seconds),
            recent.Average(k => k.Dps), earlier.Count == 0 ? 0 : earlier.Average(k => k.Dps));
    }

    /// <summary>"3:07" for 187 seconds; "—" for none.</summary>
    public static string FormatDuration(double seconds)
    {
        if (seconds <= 0)
        {
            return "—";
        }

        int total = (int)Math.Round(seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
    }

    private static string Key(BossFight fight) => $"{fight.Boss}|{fight.Start:O}|{fight.Character}";

    private void Save()
    {
        if (_filePath is null)
        {
            return;
        }

        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_fights.Values.OrderBy(f => f.Start).ToList()));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; the next change tries again
        }
    }
}
