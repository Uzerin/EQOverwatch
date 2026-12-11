using System.IO;
using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Roster;
using EQOverwatch.Core.Spells;

namespace EQOverwatch.App.ViewModels;

// When a spell was out, and each player's class over time:
// - Spell scrolls seen dropping, bought from merchants or made by Research are stamped with the expansion their TLP server was in, so
//   Missing Spells can hide what a server hasn't reached; the earliest expansions are shared with the mob stats.
// - A one-time background read of every log (and archived month) dates every old /who class, persona switch and raid/guild dump, so
//   every past fight shows the class each player had then; it also finds old Research combines.
public sealed partial class MainViewModel
{
    private bool _historySightingsRead;
    private int _historySightingsRunning;
    private readonly Dictionary<string, (string Stamp, IReadOnlyDictionary<string, SpellAvailability> Map)> _spellEras = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Dating class changes and spell research: 3 of 40 logs…" while the one-time read runs, then empty.</summary>
    public string HistorySightingsStatus { get; private set; } = string.Empty;

    /// <summary>The last one-time read (for tests).</summary>
    public Task HistorySightingsTask { get; private set; } = Task.CompletedTask;

    private void InitializeResearch()
    {
        if (_dataDirectory is not null)
        {
            _pipeline.Research.SetStoragePath(Path.Combine(_dataDirectory, "research.json"));
        }
    }

    /// <summary>Every spell scroll sighting this PC knows: drops (own, imported and shared files), purchases and Research.</summary>
    internal IReadOnlyList<SpellSighting> SpellSightings()
    {
        var all = new List<SpellSighting>();
        all.AddRange(_pipeline.Drops.FirstDrops(SpellEras.IsScroll).Select(d => new SpellSighting(d.Server, d.Item, SpellSource.Drop, d.FirstUtc)));
        all.AddRange(_vendors.Purchases().Where(p => SpellEras.IsScroll(p.Item))
            .Select(p => new SpellSighting(p.Server, p.Item, SpellSource.Merchant, DateTime.SpecifyKind(p.Time, DateTimeKind.Local).ToUniversalTime())));
        all.AddRange(_pipeline.Research.Sightings());
        return all;
    }

    /// <summary>Each spell's availability on a server (by its key), worked out again when anything it comes from changed.</summary>
    internal IReadOnlyDictionary<string, SpellAvailability> SpellAvailabilityOn(string server)
    {
        SharedMobStats? shared = SharedMobs(server);
        string stamp = string.Join("|", _pipeline.Drops.Version, _vendors.Version, _pipeline.Research.Sightings().Count, shared?.Updated ?? 0,
            DateTime.UtcNow.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        lock (_spellEras)
        {
            if (_spellEras.TryGetValue(server, out var cached) && cached.Stamp == stamp)
            {
                return cached.Map;
            }
        }

        IReadOnlyDictionary<string, SpellAvailability> map = SpellEras.Build(SpellSightings(), shared?.Eras ?? Array.Empty<SharedSpellEra>(), server, DateTime.UtcNow);
        lock (_spellEras)
        {
            _spellEras[server] = (stamp, map);
        }

        return map;
    }

    /// <summary>This install's spell eras on a server, sent with the mob stats.</summary>
    private IReadOnlyList<SharedSpellEra> SharedEras(string server) =>
        SpellEras.ForUpload(SpellSightings(), server).Take(20_000).ToList();

    /// <summary>Every tick: starts the one-time read once the history load is done.</summary>
    private void RefreshHistorySightings()
    {
        if (_historySightingsRead || !_startupLoadDone || _reloadingAll || Logs.Count == 0
            || Interlocked.CompareExchange(ref _historySightingsRunning, 1, 0) != 0)
        {
            return;
        }

        HistorySightingsTask = ReadHistorySightingsAsync();
    }

    private async Task ReadHistorySightingsAsync()
    {
        object? job = null;
        try
        {
            List<(string Path, string Server)> logs = (await Task.Run(TrackedLogPaths))
                .Select(p => (Path: p, Who: ArchiveLogs.Parse(Path.GetFileName(p))))
                .Where(p => p.Who is not null && File.Exists(p.Path))
                .Select(p => (p.Path, p.Who!.Value.Server))
                .ToList();
            job = StartReadJob("Dating class changes and spell research", logs.Select(l => l.Path).ToList());
            PlayerRoster roster = _pipeline.Roster;
            SpellResearchStore research = _pipeline.Research;
            for (int i = 0; i < logs.Count; i++)
            {
                (string path, string server) = logs[i];
                ReadJobAt(i, path);
                HistorySightingsStatus = $"Dating class changes and spell research: {i + 1} of {logs.Count} logs…";
                await HistoryThrottle.Run(() =>
                {
                    HistoryThrottle.Wait();
                    try
                    {
                        ReadSightings(path, server, roster, research);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }

                    return 0;
                });
            }

            // Persona switches and every raid and guild dump
            foreach (var log in Logs.ToList())
            {
                foreach ((string persona, DateTime at) in _pipeline.Progress.PersonaSwitches(log.CharacterName, log.ServerName))
                {
                    roster.LearnClassAt(log.CharacterName, persona, log.ServerName, at);
                }
            }

            string? eqFolder = Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath);
            await Task.Run(() => DumpRosterImport.LearnClassHistory(roster, eqFolder, _raidRoster.Records()));

            _historySightingsRead = true;
            research.Flush();
            roster.NotifyChanged(); // every fight list and picture shows the classes again
            _nextMobStatsUpload.Clear(); // share the spell eras found
            RequestSave();
        }
        catch (Exception)
        {
            // read again at the next start
        }
        finally
        {
            EndReadJob(job);
            HistorySightingsStatus = string.Empty;
            Interlocked.Exchange(ref _historySightingsRunning, 0);
            RefreshOpenMissingSpells();
        }
    }

    /// <summary>One log's /who classes and Research lines, each dated by its line.</summary>
    public static void ReadSightings(string path, string server, PlayerRoster roster, SpellResearchStore research)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var reader = new StreamReader(stream);
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (++count % 200_000 == 0)
            {
                HistoryThrottle.Wait();
            }

            if (line.Length <= LogLineFormat.MessageOffset)
            {
                continue;
            }

            ReadOnlySpan<char> message = LogLineFormat.GetMessage(line);
            bool who = message.Length > 0 && message[0] == '[';
            bool made = !who && (message.StartsWith("You have fashioned", StringComparison.Ordinal) || message.StartsWith("You lacked the skills", StringComparison.Ordinal));
            if ((!who && !made) || !LogLineFormat.TryParseTimestamp(line, out DateTime stamp))
            {
                continue;
            }

            if (who)
            {
                if (RosterLineParser.TryParse(message, out RosterObservation seen) && seen.Kind != RosterObservationKind.Pet && seen.Class is { Length: > 0 } cls)
                {
                    roster.LearnClassAt(seen.Name, cls, server, stamp);
                }
            }
            else
            {
                research.Note(server, message, DateTime.SpecifyKind(stamp, DateTimeKind.Local).ToUniversalTime());
            }
        }
    }
}
