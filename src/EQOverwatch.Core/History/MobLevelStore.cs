using System.Text.Json;
using System.Text.Json.Serialization;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.History;

/// <summary>
/// The lowest and highest level the logs have shown for one mob, in one zone (<see cref="Zone"/> null: zone not known), and what its
/// last /consider there said about it (rare, a raid mob, weak). <see cref="Typed"/> is true once a /consider and the line after it were
/// read there, so no traits then means a normal mob rather than "not known".
/// </summary>
public sealed record MobLevels(string Mob, int Lowest, int Highest, string? Zone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] MobTraits Traits = MobTraits.None,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Typed = false);

/// <summary>
/// A /consider found in a log: the mob, its level, the zone the log was in and what it said about the mob (null when the log ends before
/// the line that says how strong it is).
/// </summary>
public readonly record struct ConSighting(string Mob, int Level, string? Zone, MobTraits? Traits = null, DateTime Time = default);

/// <summary>
/// Remembers the level range of every mob seen on a <c>/consider</c> line, per zone, in a JSON file. It is shared by every character and
/// every log. The same mob name can have different levels in different zones, so each zone keeps its own range; ranges saved before
/// zones were kept (and lines seen before a log entered a zone) have no zone. A level only widens a range.
/// </summary>
public sealed class MobLevelStore
{
    private readonly object _gate = new();

    /// <summary>Mob name, then zone ("" for no zone), to its range.</summary>
    private readonly Dictionary<string, Dictionary<string, MobLevels>> _levels = new(StringComparer.OrdinalIgnoreCase);
    private string? _filePath;

    public event Action? Changed;

    /// <summary>True once the ranges have been rebuilt by zone from the logs (saved with the file).</summary>
    public bool ZonesRebuilt { get; private set; }

    /// <summary>True once the mobs' types (weak, rare, raid mob) have been read from the logs (saved with the file).</summary>
    public bool TypesRead { get; private set; }

    /// <summary>True once the archived logs have been read for types too (saved with the file).</summary>
    public bool ArchivesRead { get; private set; }

    private sealed record SavedFile(int Version, bool ZonesRebuilt, List<MobLevels> Levels, bool TypesRead = false, bool ArchivesRead = false);

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _filePath = path;
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    List<MobLevels>? saved;
                    if (json.TrimStart().StartsWith('['))
                    {
                        saved = JsonSerializer.Deserialize<List<MobLevels>>(json); // older files: a plain list without zones
                    }
                    else
                    {
                        SavedFile? file = JsonSerializer.Deserialize<SavedFile>(json);
                        saved = file?.Levels;
                        ZonesRebuilt = file?.ZonesRebuilt ?? false;
                        TypesRead = file?.TypesRead ?? false;
                        ArchivesRead = file?.ArchivesRead ?? false;
                    }

                    var marked = new List<MobLevels>();
                    foreach (MobLevels entry in saved ?? new List<MobLevels>())
                    {
                        if (!string.IsNullOrWhiteSpace(entry.Mob) && entry.Lowest > 0 && entry.Highest >= entry.Lowest)
                        {
                            string name = ConLineParser.WithoutRareMark(entry.Mob, out bool rare);
                            if (rare)
                            {
                                marked.Add(entry with { Mob = name });
                                continue;
                            }

                            foreach (MobLevels part in Versions(entry with { Zone = NullIfEmpty(Maps.ZoneNames.Clean(entry.Zone ?? string.Empty)) }))
                            {
                                Dictionary<string, MobLevels> zones = Zones(entry.Mob);
                                string key = ZoneKey(part.Zone);
                                zones[key] = zones.TryGetValue(key, out MobLevels? had)
                                    ? part with { Lowest = Math.Min(had.Lowest, part.Lowest), Highest = Math.Max(had.Highest, part.Highest) } : part;
                            }
                        }
                    }

                    // Before 1.31.0 a rare mob was saved as "Embra - a rare creature -": its levels belong to "Embra".
                    foreach (MobLevels entry in marked.Where(m => m.Mob.Length > 0))
                    {
                        ObserveLocked(entry.Mob, entry.Lowest, entry.Zone);
                        ObserveLocked(entry.Mob, entry.Highest, entry.Zone);
                        SetTraitsLocked(entry.Mob, entry.Zone, MobTraits.Rare, MobTraits.Rare, out _);
                    }

                    if (marked.Count > 0)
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

    /// <summary>Notes that <paramref name="mob"/> was seen at <paramref name="level"/> in <paramref name="zone"/>. Returns true when a range changed.</summary>
    public bool Observe(string mob, int level, string? zone = null)
    {
        bool changed;
        lock (_gate)
        {
            changed = ObserveLocked(mob, level, zone);
            if (changed)
            {
                Save();
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>
    /// Notes what a /consider said about a mob whose level was just seen in <paramref name="zone"/>: of the traits in
    /// <paramref name="mask"/>, it has exactly <paramref name="traits"/>. A mask with Raid means the line after the /consider was read,
    /// which settles the type. Returns true when the traits are new.
    /// </summary>
    public bool SetTraits(string mob, string? zone, MobTraits traits, MobTraits mask)
    {
        bool news;
        lock (_gate)
        {
            if (!SetTraitsLocked(mob, zone, traits, mask, out news))
            {
                return false;
            }

            Save();
        }

        Changed?.Invoke();
        return news;
    }

    /// <summary>True when anything changed; <paramref name="news"/> when the traits themselves did.</summary>
    private bool SetTraitsLocked(string mob, string? zone, MobTraits traits, MobTraits mask, out bool news)
    {
        news = false;
        if (!_levels.TryGetValue(mob, out Dictionary<string, MobLevels>? zones))
        {
            return false;
        }

        if (!zones.TryGetValue(ZoneKey(zone), out MobLevels? known))
        {
            // the level just seen may have shown it is the zone's newer version
            zone = Maps.ZoneVersions.Find(zone)?.Newer;
            if (zone is null || !zones.TryGetValue(ZoneKey(zone), out known))
            {
                return false;
            }
        }

        MobTraits now = (known.Traits & ~mask) | (traits & mask);
        bool typed = known.Typed || mask.HasFlag(MobTraits.Raid);
        news = now != known.Traits;
        if (!news && typed == known.Typed)
        {
            return false;
        }

        zones[ZoneKey(zone)] = known with { Traits = now, Typed = typed };
        return true;
    }

    /// <summary>
    /// Adds many sightings (a rebuild from the logs) with one save, and marks the store as rebuilt by zone. The newest sighting gives a
    /// mob its type, unless a live /consider or a newer log already did. <paramref name="archived"/>: from archived logs, which only fill
    /// in what is missing and never widen a known level range (a mob can have had other levels years ago).
    /// </summary>
    public void ObserveAll(IEnumerable<ConSighting> sightings, bool archived = false)
    {
        lock (_gate)
        {
            var newest = new Dictionary<(string Mob, string Zone), ConSighting>();
            HashSet<(string, string)>? before = archived
                ? _levels.SelectMany(m => m.Value.Keys.Select(z => (m.Key.ToLowerInvariant(), z.ToLowerInvariant()))).ToHashSet() : null;
            foreach (ConSighting seen in sightings)
            {
                (string, string) key = (seen.Mob.ToLowerInvariant(), ZoneKey(Maps.ZoneVersions.NameFor(seen.Zone, seen.Mob, seen.Level)).ToLowerInvariant());
                if (before?.Contains(key) != true)
                {
                    ObserveLocked(seen.Mob, seen.Level, seen.Zone);
                }

                if (seen.Traits is not null && (!newest.TryGetValue(key, out ConSighting known) || seen.Time >= known.Time))
                {
                    newest[key] = seen;
                }
            }

            foreach (ConSighting sighting in newest.Values)
            {
                ConSighting seen = sighting with { Zone = Maps.ZoneVersions.NameFor(sighting.Zone, sighting.Mob, sighting.Level) };
                if (_levels.TryGetValue(seen.Mob, out Dictionary<string, MobLevels>? zones) && zones.TryGetValue(ZoneKey(seen.Zone), out MobLevels? row) && !row.Typed)
                {
                    zones[ZoneKey(seen.Zone)] = row with { Traits = seen.Traits!.Value, Typed = true };
                }
            }

            if (archived)
            {
                ArchivesRead = true;
            }
            else
            {
                ZonesRebuilt = true;
                TypesRead = true;
            }

            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Every /consider in a log: the level, the zone the log was in at the time ("You have entered ..."; null before the first zone line)
    /// and the mob's type, whose strength is on the line right after.
    /// Reads the file shared, so EQ can keep writing it; <paramref name="pause"/> is called now and then, to hold the read during a fight.
    /// </summary>
    public static IEnumerable<ConSighting> ScanLog(string path, Action? pause = null)
    {
        Maps.ZoneVisits.Shared.Read(path);
        LogFileName.TryParse(path, out string character, out string server);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var reader = new StreamReader(stream);
        string? zone = null;
        string? line;
        ConSighting? open = null; // waits for the line after it
        int lines = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            if ((++lines & 0x3FFF) == 0)
            {
                pause?.Invoke();
            }

            int close = line.IndexOf("] ", StringComparison.Ordinal);
            if (line.Length == 0 || line[0] != '[' || close < 0)
            {
                continue;
            }

            ReadOnlySpan<char> message = line.AsSpan(close + 2).TrimEnd('\r');
            if (open is { } con)
            {
                open = null;
                yield return con with { Traits = con.Traits | ConLineParser.Strength(message) };
                message = line.AsSpan(close + 2).TrimEnd('\r'); // a span doesn't live across a yield
            }

            if (message.StartsWith("You have entered ", StringComparison.Ordinal))
            {
                zone = EQOverwatch.Core.Maps.ZoneTracker.ParseZone(message) ?? zone;
            }
            else if (EQOverwatch.Core.Parsing.ConLineParser.TryParse(message, out string mob, out int level, out bool rare))
            {
                LogLineFormat.TryParseTimestamp(line, out DateTime time);
                open = new ConSighting(mob, level, zone is null ? null : Maps.ZoneVisits.NameAt(zone, time, character, server), rare ? MobTraits.Rare : MobTraits.None, time);
            }
        }

        if (open is { } last)
        {
            yield return last with { Traits = null }; // the log ends here: only the level is sure
        }
    }

    /// <summary>A saved range of a zone with two versions, split where their levels part (saved before the two were told apart).</summary>
    private static IEnumerable<MobLevels> Versions(MobLevels entry)
    {
        string? low = Maps.ZoneVersions.NameFor(entry.Zone, entry.Mob, entry.Lowest);
        string? high = Maps.ZoneVersions.NameFor(entry.Zone, entry.Mob, entry.Highest);
        if (low == high)
        {
            yield return entry with { Zone = low };
            yield break;
        }

        yield return entry with { Zone = low, Highest = entry.Lowest };
        yield return entry with { Zone = high, Lowest = entry.Highest };
    }

    private bool ObserveLocked(string mob, int level, string? zone)
    {
        if (string.IsNullOrWhiteSpace(mob) || level <= 0)
        {
            return false;
        }

        zone = Maps.ZoneVersions.NameFor(zone, mob, level);
        Dictionary<string, MobLevels> zones = Zones(mob);
        string key = ZoneKey(zone);
        if (zones.TryGetValue(key, out MobLevels? known))
        {
            if (level >= known.Lowest && level <= known.Highest)
            {
                return false;
            }

            zones[key] = known with { Lowest = Math.Min(known.Lowest, level), Highest = Math.Max(known.Highest, level) };
        }
        else
        {
            zones[key] = new MobLevels(mob, level, level, NullIfEmpty(zone));
        }

        return true;
    }

    /// <summary>The range for <paramref name="mob"/> over every zone (names compared without regard to capitals), or null when no consider line has shown it.</summary>
    public MobLevels? Find(string mob)
    {
        lock (_gate)
        {
            return _levels.TryGetValue(mob, out Dictionary<string, MobLevels>? zones) ? Combined(zones.Values) : null;
        }
    }

    /// <summary>
    /// The range for <paramref name="mob"/> in <paramref name="zone"/>. When that zone has none yet (or the zone is not known), the range
    /// with no zone is used, then the range over every zone.
    /// </summary>
    public MobLevels? Find(string mob, string? zone)
    {
        lock (_gate)
        {
            if (!_levels.TryGetValue(mob, out Dictionary<string, MobLevels>? zones))
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(zone) && zones.TryGetValue(ZoneKey(zone), out MobLevels? here))
            {
                return here;
            }

            return zones.TryGetValue(string.Empty, out MobLevels? unzoned) ? unzoned : Combined(zones.Values);
        }
    }

    /// <summary>
    /// What is known about the mob's type in <paramref name="zone"/> itself (one name can be different mobs in different zones), or over
    /// every zone when the zone is not known. Null when no line has shown the mob there.
    /// </summary>
    public (MobTraits Traits, bool Typed)? TypeOf(string mob, string? zone)
    {
        lock (_gate)
        {
            if (!_levels.TryGetValue(mob, out Dictionary<string, MobLevels>? zones))
            {
                return null;
            }

            MobLevels? row = string.IsNullOrWhiteSpace(zone) ? zones.GetValueOrDefault(string.Empty) ?? Combined(zones.Values) : zones.GetValueOrDefault(ZoneKey(zone));
            return row is null ? null : (row.Traits, row.Typed);
        }
    }

    /// <summary>Every range, one per mob and zone.</summary>
    public IReadOnlyList<MobLevels> All()
    {
        lock (_gate)
        {
            return _levels.Values.SelectMany(z => z.Values).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _levels.Clear();
            Save();
        }

        Changed?.Invoke();
    }

    private Dictionary<string, MobLevels> Zones(string mob)
    {
        if (!_levels.TryGetValue(mob, out Dictionary<string, MobLevels>? zones))
        {
            zones = new Dictionary<string, MobLevels>(StringComparer.OrdinalIgnoreCase);
            _levels[mob] = zones;
        }

        return zones;
    }

    private static MobLevels? Combined(IEnumerable<MobLevels> ranges)
    {
        MobLevels? all = null;
        foreach (MobLevels r in ranges)
        {
            all = all is null ? r with { Zone = null } : all with { Lowest = Math.Min(all.Lowest, r.Lowest), Highest = Math.Max(all.Highest, r.Highest), Traits = all.Traits | r.Traits, Typed = all.Typed || r.Typed };
        }

        return all;
    }

    private static string ZoneKey(string? zone) => zone?.Trim() ?? string.Empty;

    private static string? NullIfEmpty(string? zone) => string.IsNullOrWhiteSpace(zone) ? null : zone.Trim();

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

            List<MobLevels> levels = _levels.Values.SelectMany(z => z.Values)
                .OrderBy(l => l.Mob, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Zone ?? string.Empty, StringComparer.OrdinalIgnoreCase).ToList();
            string temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new SavedFile(2, ZonesRebuilt, levels, TypesRead, ArchivesRead)));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; the next change tries again
        }
    }
}
