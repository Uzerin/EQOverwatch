using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Leveling;

/// <summary>A level's hot zone quest: the zones it rotates between and the expansion that opens it on a progression server.</summary>
public sealed record HotZoneLevel(int Level, int Expansion, IReadOnlyList<HotZoneName> Zones);

/// <summary>A zone as the tab shows it, as the log names it, and other names players type.</summary>
public sealed record HotZoneName(string Name, string LogName, params string[] Aliases);

/// <summary>
/// A hot zone seen on a server: named in group chat at <see cref="Seen"/>, or from a hot zone task picked up at <see cref="Seen"/> and
/// finished at <see cref="Done"/> (Unix seconds, UTC; <see cref="Done"/> is 0 for one that was named).
/// </summary>
public sealed record HotZoneSighting(string Server, int Level, string Zone, long Seen, long Done)
{
    public bool IsNamed => Done == 0;
}

/// <summary>What the Hot Zones tab says about a level.</summary>
/// <param name="Zone">The hot zone, or the last one known when <paramref name="IsOld"/>; null when none was seen.</param>
/// <param name="IsOld">Only seen before the last game update, which may have changed it.</param>
public sealed record HotZoneNow(HotZoneLevel Level, string? Zone, bool IsOld, long Seen, long Confirmed);

/// <summary>The hot zones of every level, and which is hot now from what was seen.</summary>
public static partial class HotZones
{
    /// <summary>The character whose group chat names the hot zones ("HZ Barren Coast, Arcstone").</summary>
    public const string Announcer = "Stackprime";

    private sealed record Row(string v, int l, string z, long t, long d);

    /// <summary>The upload body: level, zone, seen and done; no names.</summary>
    public static string Pack(IEnumerable<HotZoneSighting> sightings) =>
        System.Text.Json.JsonSerializer.Serialize(new { zones = sightings.Select(s => new { l = s.Level, z = s.Zone, t = s.Seen, d = s.Done }) });

    /// <summary>The service's answer: { zones: [{ v, l, z, t, d }] }.</summary>
    public static IReadOnlyList<HotZoneSighting> Parse(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return System.Text.Json.JsonSerializer.Deserialize<List<Row>>(doc.RootElement.GetProperty("zones"))!
            .Select(r => new HotZoneSighting(r.v, r.l, r.z, r.t, r.d)).ToList();
    }

    private static HotZoneName Z(string name, string? logName = null, params string[] aliases) => new(name, logName ?? name, aliases);

    public static IReadOnlyList<HotZoneLevel> Levels { get; } = new HotZoneLevel[]
    {
        new(20, 13, new[] { Z("Upper Guk", "The City of Guk"), Z("South Karana", "The Southern Plains of Karana"), Z("Paludal Caverns", null, "Paludal") }),
        new(25, 13, new[] { Z("Stonebrunt Mountains", "The Stonebrunt Mountains", "Stonebrunt"), Z("Lake of Ill Omen"), Z("Nedaria's Landing", null, "Nedaria") }),
        new(30, 13, new[] { Z("Blightfire Moors", null, "Blightfire"), Z("Solusek's Eye"), Z("Crypt of Dalnir", "The Crypt of Dalnir", "Dalnir") }),
        new(35, 13, new[] { Z("Great Divide", "The Great Divide"), Z("Stone Hive"), Z("Dreadlands", "The Dreadlands") }),
        new(40, 13, new[] { Z("Mons Letalis"), Z("City of Mist", "The City of Mist"), Z("Emerald Jungle", "The Emerald Jungle") }),
        new(45, 13, new[] { Z("Dulak's Harbor", null, "Dulak"), Z("Dranik's Scar"), Z("Scarlet Desert", "The Scarlet Desert") }),
        new(50, 13, new[] { Z("Velketor's Labyrinth", null, "Velketor", "Velks"), Z("Old Sebilis", "The Ruins of Sebilis", "Sebilis", "Old Seb"), Z("Skyfire Mountains", "The Skyfire Mountains", "Skyfire") }),
        new(55, 13, new[] { Z("The Deep"), Z("Plane of Innovation", "The Plane of Innovation", "PoI"), Z("Riwwi", "Riwwi, Coliseum of Games") }),
        new(60, 13, new[] { Z("Veksar"), Z("Blackfeather Roost", null, "Blackfeather"), Z("Barindu", "Barindu, Hanging Gardens") }),
        new(65, 13, new[] { Z("Barren Coast"), Z("Drunder", "Drunder, the Fortress of Zek", "Plane of Tactics"), Z("Torden", "Torden, the Bastion of Thunder", "Bastion of Thunder", "BoT") }),
        new(70, 15, new[] { Z("Arcstone", "Arcstone, Isle of Spirits"), Z("The Hive"), Z("Stoneroot Falls", null, "Stoneroot") }),
        new(75, 16, new[] { Z("Direwind Cliffs", null, "Direwind"), Z("Jewel of Atiiki"), Z("The Buried Sea") }),
        new(80, 18, new[] { Z("Valdeholm"), Z("Fortress Mechanotus", null, "Mechanotus"), Z("New Chelsith", "Silyssar, New Chelsith", "Silyssar", "Chelsith") }),
        new(85, 19, new[] { Z("Meldrath's Majestic Mansion", null, "Meldrath's Mansion", "Majestic Mansion"), Z("The Foundation"), Z("Gyrospire Zeka", null, "Zeka") }),
        new(90, 20, new[] { Z("Fear Itself"), Z("Arthicrex"), Z("Argath", "Argath, Bastion of Illdaera") }),
        new(95, 22, new[] { Z("Pillars of Alra"), Z("Sarith", "Sarith, City of Tides"), Z("Resplendent Temple", "The Resplendent Temple") }),
        new(100, 25, new[] { Z("Shard's Landing"), Z("Tempest Temple") }),
        new(105, 27, new[] { Z("Neriak Fourth Gate", "Neriak - Fourth Gate", "Neriak 4th Gate"), Z("Tower of Rot") }),
    };

    [GeneratedRegex(@"\b(?:hz|hot ?zones?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HotZoneWord();

    [GeneratedRegex(@"\b(?:not|isn'?t|was|wasn'?t|were|no longer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherWord();

    // Every name a zone goes by, longest first, so "Stone Hive" is never "The Hive".
    private static readonly (string Plain, int Level, string Name)[] Spoken = Levels
        .SelectMany(l => l.Zones.SelectMany(z => z.Aliases.Append(z.Name).Append(z.LogName).Select(n => (Plain(n), l.Level, z.Name))))
        .Distinct().OrderByDescending(n => n.Item1.Length).ToArray();

    /// <summary>Lower case with only letters, digits and single spaces, a space at each end; "the" and apostrophes are dropped.</summary>
    private static string Plain(string text)
    {
        var plain = new System.Text.StringBuilder(" ");
        foreach (char c in text.ToLowerInvariant())
        {
            if (c is '\'' or '`' or '’')
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                plain.Append(c);
            }
            else if (plain[^1] != ' ')
            {
                plain.Append(' ');
            }
        }

        if (plain[^1] != ' ')
        {
            plain.Append(' ');
        }

        return plain.ToString().Replace(" the ", " ", StringComparison.Ordinal);
    }

    /// <summary>The list's name for a zone the log entered, when it is one of <paramref name="level"/>'s; null otherwise.</summary>
    public static string? Match(int level, string logName)
    {
        string plain = Plain(logName);
        return Levels.FirstOrDefault(l => l.Level == level)?.Zones.FirstOrDefault(z => Plain(z.LogName) == plain || Plain(z.Name) == plain)?.Name;
    }

    /// <summary>
    /// The hot zones a chat line names. It has to say "HZ" or "hot zone" and be no question; a zone belongs to one level only, so the
    /// level may be left out.
    /// </summary>
    public static IReadOnlyList<(int Level, string Zone)> Named(string text)
    {
        if (text.Contains('?') || !HotZoneWord().IsMatch(text) || OtherWord().IsMatch(text))
        {
            return Array.Empty<(int, string)>();
        }

        string plain = Plain(text);
        var found = new List<(int, string)>();
        foreach ((string name, int level, string zone) in Spoken)
        {
            int at = plain.IndexOf(name, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            plain = plain.Remove(at, name.Length).Insert(at, " | ");
            if (!found.Contains((level, zone)))
            {
                found.Add((level, zone));
            }
        }

        // two zones of one level: it can't be told which is meant
        return found.GroupBy(f => f.Item1).Where(g => g.Count() == 1).Select(g => g.First()).OrderBy(f => f.Item1).ToList();
    }

    /// <summary>
    /// Which zone is hot at each level of a server. Only what was seen since the last game update counts: the newest zone named in chat,
    /// else the one of the most recently picked up task. A finished task from the same zone confirms it.
    /// </summary>
    public static IReadOnlyList<HotZoneNow> Now(IEnumerable<HotZoneSighting> sightings, DateTime? lastUpdateUtc)
    {
        long since = lastUpdateUtc is { } update ? new DateTimeOffset(DateTime.SpecifyKind(update, DateTimeKind.Utc)).ToUnixTimeSeconds() : 0;
        ILookup<int, HotZoneSighting> byLevel = sightings.ToLookup(s => s.Level);
        return Levels.Select(level =>
        {
            List<HotZoneSighting> all = byLevel[level.Level].Where(s => level.Zones.Any(z => z.Name == s.Zone)).ToList();
            List<HotZoneSighting> fresh = all.Where(s => s.Seen >= since).ToList();
            bool old = fresh.Count == 0;
            HotZoneSighting? pick = old
                ? all.MaxBy(s => s.Seen)
                : fresh.Where(s => s.IsNamed).MaxBy(s => s.Seen) ?? fresh.MaxBy(s => s.Seen);
            if (pick is null)
            {
                return new HotZoneNow(level, null, false, 0, 0);
            }

            List<HotZoneSighting> same = (old ? all : fresh).Where(s => s.Zone == pick.Zone).ToList();
            return new HotZoneNow(level, pick.Zone, old, same.Max(s => s.Seen), old ? 0 : same.Max(s => s.Done));
        }).ToList();
    }
}
