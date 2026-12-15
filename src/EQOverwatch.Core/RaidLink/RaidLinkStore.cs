using System.IO.Compression;
using System.Text.Json;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.RaidLink;

/// <summary>One fight from one app's report, with its times turned into this PC's local time.</summary>
public sealed record RaidLinkFight(string App, IReadOnlyList<string> Characters, int Connected, EncounterSnapshot Fight);

/// <summary>
/// Every fight the raid's apps reported (this app's own reports too), kept two weeks so the Encounter list stays merged after a restart.
/// A later report of the same fight from the same app replaces the earlier one. Thread-safe.
/// </summary>
public sealed class RaidLinkStore
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);

    /// <summary>How far apart two apps' ends of the same fight can be (their PC clocks differ a little).</summary>
    public const double SameFightSeconds = 30.0;

    private sealed record SavedFight(string App, List<string> Characters, int Connected, EncounterSnapshot Fight);

    private sealed record Envelope(int Version, List<SavedFight> Fights);

    private readonly object _gate = new();
    private readonly List<RaidLinkFight> _fights = new();
    private long _version;

    /// <summary>Changes whenever a fight is added (the merged parses are worked out again).</summary>
    public long Version => Interlocked.Read(ref _version);

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _fights.Count;
            }
        }
    }

    /// <summary>Adds a report's fights, its times moved into this PC's local time. Returns how many fights were new or changed.</summary>
    public int Add(RaidLinkReport report, TimeSpan localOffset)
    {
        ArgumentNullException.ThrowIfNull(report);
        TimeSpan shift = localOffset - TimeSpan.FromMinutes(report.UtcOffsetMinutes);
        int changed = 0;
        lock (_gate)
        {
            foreach (EncounterSnapshot sent in report.Fights.Take(RaidLinkReport.MaxFights))
            {
                EncounterSnapshot fight = shift == TimeSpan.Zero ? sent : sent with { StartTime = sent.StartTime + shift, EndTime = sent.EndTime + shift };
                int old = _fights.FindIndex(f => f.App == report.App && Resent(f.Fight, fight));
                var entry = new RaidLinkFight(report.App, report.Characters, report.Connected, fight);
                if (old >= 0)
                {
                    if (_fights[old].Fight == fight && _fights[old].Connected == report.Connected)
                    {
                        continue;
                    }

                    _fights[old] = entry;
                }
                else
                {
                    _fights.Add(entry);
                }

                changed++;
            }

            if (changed > 0)
            {
                _version++;
            }
        }

        return changed;
    }

    /// <summary>A fight sent again by the same app (from the same log, so it starts and ends at the same times give or take a second or two).</summary>
    private static bool Resent(EncounterSnapshot a, EncounterSnapshot b) =>
        string.Equals(a.TargetName, b.TargetName, StringComparison.OrdinalIgnoreCase)
        && Math.Abs((a.StartTime - b.StartTime).TotalSeconds) <= 2 && Math.Abs((a.EndTime - b.EndTime).TotalSeconds) <= 2;

    /// <summary>How far two copies of a fight are apart: their starts and ends.</summary>
    private static double Apart(EncounterSnapshot a, EncounterSnapshot b) =>
        Math.Abs((a.EndTime - b.EndTime).TotalSeconds) + Math.Abs((a.StartTime - b.StartTime).TotalSeconds);

    /// <summary>The same fight: same mob, ending within <see cref="SameFightSeconds"/>.</summary>
    public static bool Same(EncounterSnapshot a, EncounterSnapshot b) =>
        string.Equals(a.TargetName, b.TargetName, StringComparison.OrdinalIgnoreCase) && Math.Abs((a.EndTime - b.EndTime).TotalSeconds) <= SameFightSeconds;

    private HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private long _namesVersion = -1;

    /// <summary>True when some report has a fight with <paramref name="mob"/> (a quick check before <see cref="Find"/>).</summary>
    public bool Mentions(string mob)
    {
        lock (_gate)
        {
            if (_namesVersion != _version)
            {
                _names = new HashSet<string>(_fights.Select(f => f.Fight.TargetName), StringComparer.OrdinalIgnoreCase);
                _namesVersion = _version;
            }

            return _names.Contains(mob);
        }
    }

    /// <summary>The reported copies of <paramref name="fight"/>: per app, the one ending closest to it.</summary>
    public IReadOnlyList<RaidLinkFight> Find(EncounterSnapshot fight)
    {
        lock (_gate)
        {
            return _fights.Where(f => Same(f.Fight, fight))
                .GroupBy(f => f.App)
                .Select(g => g.OrderBy(f => Apart(f.Fight, fight)).First())
                .ToList();
        }
    }

    /// <summary>True when any app reported a kill of <paramref name="mob"/> ending near <paramref name="endLocal"/>.</summary>
    public bool HasKill(string mob, DateTime endLocal)
    {
        lock (_gate)
        {
            return _fights.Any(f => f.Fight.Killed && string.Equals(f.Fight.TargetName, mob, StringComparison.OrdinalIgnoreCase)
                && Math.Abs((f.Fight.EndTime - endLocal).TotalSeconds) <= 120);
        }
    }

    /// <summary>Raid boss kills other apps reported that ended after <paramref name="afterLocal"/>, as (mob, end).</summary>
    public IReadOnlyList<(string Mob, DateTime End)> KillsAfter(DateTime afterLocal, string ownApp)
    {
        lock (_gate)
        {
            return _fights.Where(f => f.App != ownApp && f.Fight.Killed && f.Fight.EndTime > afterLocal)
                .Select(f => (f.Fight.TargetName, f.Fight.EndTime))
                .ToList();
        }
    }

    /// <summary>Drops fights older than <see cref="KeepFor"/>.</summary>
    public void Prune(DateTime nowLocal)
    {
        lock (_gate)
        {
            if (_fights.RemoveAll(f => nowLocal - f.Fight.EndTime > KeepFor) > 0)
            {
                _version++;
            }
        }
    }

    public void Save(string path)
    {
        Envelope envelope;
        lock (_gate)
        {
            envelope = new Envelope(1, _fights.Select(f => new SavedFight(f.App, f.Characters.ToList(), f.Connected, f.Fight)).ToList());
        }

        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            JsonSerializer.Serialize(gzip, envelope, FightCache.JsonOptions);
        }

        File.Move(temp, path, overwrite: true);
    }

    public void Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            Envelope? envelope = JsonSerializer.Deserialize<Envelope>(gzip, FightCache.JsonOptions);
            if (envelope?.Fights is null)
            {
                return;
            }

            lock (_gate)
            {
                _fights.Clear();
                _fights.AddRange(envelope.Fights.Where(f => f.Fight is not null)
                    .Select(f => new RaidLinkFight(f.App, f.Characters ?? new List<string>(), f.Connected, FightCache.WithValueLists(f.Fight))));
                _version++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
        }
    }
}
