using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Experience;

/// <summary>One row of the Experience by mob table: what one mob gave one character at one level.</summary>
/// <param name="Level">The character's level when the kills happened, or 0 when it was not known.</param>
/// <param name="Mob">The mob's name, or empty for gains with no kill line next to them.</param>
public sealed record MobExperienceRow(int Level, string Mob, int Kills, double TotalPercent, DateTime LastKillUtc)
{
    /// <summary>Percent of a level per kill (gains with no percent count as 0%).</summary>
    public double AveragePercent => Kills == 0 ? 0 : TotalPercent / Kills;
}

/// <summary>What one mob gave one character at one level in one zone, as each kill would in a full group (raid kills as they were).</summary>
/// <param name="Zone">The zone as the game's zone line writes it.</param>
/// <param name="Values">How many kills gave each amount (see <see cref="Median"/>).</param>
public sealed record MobZoneExperienceRow(int Level, string Mob, string Zone, int Kills, double FullGroupPercent, IReadOnlyList<(double Percent, int Kills)> Values)
{
    /// <summary>
    /// The middle experience of the kills in <paramref name="rows"/> that gave any, or null when none did. Kills that gave none (at the
    /// level cap, for one) say nothing about the mob, so they are left out.
    /// </summary>
    public static double? Median(IEnumerable<MobZoneExperienceRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<(double Percent, int Kills)> kills = rows.SelectMany(r => r.Values).Where(v => v is { Percent: > 0, Kills: > 0 }).OrderBy(v => v.Percent).ToList();
        long count = kills.Sum(k => (long)k.Kills);
        if (count == 0)
        {
            return null;
        }

        double At(long index)
        {
            foreach ((double percent, int number) in kills)
            {
                if (index < number)
                {
                    return percent;
                }

                index -= number;
            }

            return kills[^1].Percent;
        }

        return (At((count - 1) / 2) + At(count / 2)) / 2;
    }
}

/// <summary>A character that has experience by mob, with the server of its log.</summary>
public sealed record MobExperienceCharacter(string Character, string Server);

/// <summary>Saved form of one row.</summary>
public sealed class MobExperienceEntry
{
    public string Server { get; set; } = string.Empty;
    public string Character { get; set; } = string.Empty;
    public int Level { get; set; }
    public string Mob { get; set; } = string.Empty;
    public int Kills { get; set; }
    public double Percent { get; set; }
    public DateTime LastUtc { get; set; }

    /// <summary>Where the kills were; empty for kills the log no longer has.</summary>
    public string Zone { get; set; } = string.Empty;

    /// <summary>The same kills' experience had they been made in a full group.</summary>
    public double Full { get; set; }

    /// <summary>What each of the kills gave in a full group: "1.98x3 2.01" is three kills of 1.98% and one of 2.01%.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? Each { get; set; }
}

/// <summary>Saved form of the usual experience of kills that are alike (for the bonus experience check only).</summary>
public sealed class UsualExperienceEntry
{
    public string Key { get; set; } = string.Empty;
    public int Level { get; set; }
    public int MobLevel { get; set; }
    public bool Weak { get; set; }
    public string Zone { get; set; } = string.Empty;
    public int Group { get; set; }
    public int Kills { get; set; }
    public double Percent { get; set; }
}

/// <summary>Saved form of <see cref="DayKill"/>.</summary>
public sealed class DayKillEntry
{
    public string Key { get; set; } = string.Empty;
    public int Level { get; set; }
    public int MobLevel { get; set; }
    public string Zone { get; set; } = string.Empty;
    public int Group { get; set; }
    public int Day { get; set; }
    public int Kills { get; set; }
    public double Percent { get; set; }
}

/// <summary>Saved form of the whole store.</summary>
public sealed class MobExperienceFile
{
    public List<MobExperienceEntry> Entries { get; set; } = new();

    /// <summary>The usual experience of a kill per character level, mob level and kind, zone and group size.</summary>
    public List<UsualExperienceEntry> Usual { get; set; } = new();

    /// <summary>"server|character" of every log whose usual amounts have been read (none in files from before 1.32.3).</summary>
    public List<string> UsualScanned { get; set; } = new();

    /// <summary>False in files from before 1.33.7, whose group sizes left mercenaries out: the usual amounts are read again once.</summary>
    public bool MercenariesCounted { get; set; }

    /// <summary>False in files from before 1.33.7, which don't have the zones and counted Lesson of the Devoted as over after a death: every
    /// log is read again once.</summary>
    public bool ByZone { get; set; }

    /// <summary>What normal mobs of a known level gave, per day (from 1.34.0; older files' logs are read again once).</summary>
    public List<DayKillEntry> Days { get; set; } = new();

    public bool ByDay { get; set; }

    /// <summary>False in files from before 1.34.2, which only have the kills' total: every log is read again once.</summary>
    public bool ByKill { get; set; }

    /// <summary>False in files from before 1.34.3, which missed most lost levels and counted kills with an experience potion's bonus: every
    /// log is read again once.</summary>
    public bool LevelsAndPotions { get; set; }

    /// <summary>False in files from before 1.34.3, which counted a level-up's kill as a percent of the old level: every log is read again once.</summary>
    public bool LevelUps { get; set; }

    /// <summary>Where each character was and with whom, to go on after a restart.</summary>
    public List<KillSettingEntry> Settings { get; set; } = new();

    /// <summary>"server|character" of every log whose history has been read.</summary>
    public List<string> Scanned { get; set; } = new();

    /// <summary>False in files from before task rewards were left out: every log is then read again once.</summary>
    public bool NoRewards { get; set; }
}

/// <summary>
/// Experience by mob, per character, server and character level. Each experience line ("You gain party experience! (7.800%)") is matched
/// with the kill line from the same second a few lines away ("Orc pawn was slain by Jannder!", "You have slain orc pawn!"); a kill line
/// after the experience line is preferred, then one just before it. A gain with no kill line beside it is kept as an unknown mob rather
/// than guessed, unless it is a task's reward (plain experience in the same second as a task update), which is left out. Live lines are counted as they arrive, and <see cref="ScanLog"/> rebuilds a character from its whole log.
/// </summary>
public sealed partial class MobExperienceStore : ITriggerLineSink
{
    /// <summary>How many lines apart an experience line and its kill line may be.</summary>
    public const int LineWindow = 8;

    private static readonly TimeSpan LiveTolerance = TimeSpan.FromSeconds(1.5);

    [GeneratedRegex(@"^You gain(?:ed)? (?:(?:party|raid) )?experience(?: \(with a bonus\))?!(?: \((?<p>\d+(?:\.\d+)?)%\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex XpLine();

    [GeneratedRegex(@"^(?:You have slain (?<mob>.+)|(?<mob>.+?) (?:was|has been) slain by .+)!$", RegexOptions.CultureInvariant)]
    private static partial Regex KillLine();

    [GeneratedRegex(@"^You have gained (?:a level|(?<count>\d+) levels)! Welcome to level (?<level>\d+)!$", RegexOptions.CultureInvariant)]
    private static partial Regex LevelLine();

    [GeneratedRegex(@"^\[(?<level>\d+) (?<class>[^\]]*)\] (?<name>[A-Za-z]+)(?: |$)", RegexOptions.CultureInvariant)]
    private static partial Regex WhoLine();

    /// <summary>The class a /who line shows ("Myrmidon (Warrior)" → "Warrior"): the persona that is on.</summary>
    private static string WhoClass(Match who)
    {
        string shown = who.Groups["class"].Value.Trim();
        int open = shown.IndexOf('(');
        return open >= 0 && shown.EndsWith(')') ? shown[(open + 1)..^1].Trim() : shown;
    }

    [GeneratedRegex(@"^You (?:successfully loaded|loaded only part of) your (?<persona>.+?) equipment set\.", RegexOptions.CultureInvariant)]
    private static partial Regex PersonaLoadedLine();

    [GeneratedRegex(@"^Your (?<persona>.+) equipment set has been saved\.$", RegexOptions.CultureInvariant)]
    private static partial Regex PersonaSavedLine();

    /// <summary>
    /// The class persona a line switches to ("You successfully loaded your Bard equipment set."), or null. Each persona has its own level,
    /// so the kills after a switch are counted at that persona's level, not the character's.
    /// </summary>
    internal static string? PersonaLoaded(ReadOnlySpan<char> message)
    {
        if (message.Length < 30 || message[0] != 'Y' || !message.EndsWith("equipment set.", StringComparison.Ordinal))
        {
            return null;
        }

        Match match = PersonaLoadedLine().Match(message.ToString());
        return match.Success ? match.Groups["persona"].Value.Trim() : null;
    }

    /// <summary>"It will take you about 30 seconds to create a new persona.": a new persona, which starts at level 1, is on its way.</summary>
    internal static bool PersonaCreated(ReadOnlySpan<char> message) =>
        message.StartsWith("It will take you about ", StringComparison.Ordinal) && message.Contains("create a new persona", StringComparison.Ordinal);

    /// <summary>The level a new class persona starts at.</summary>
    internal const int NewPersonaLevel = 1;

    /// <summary>The name a new persona goes by until a "Your X equipment set has been saved." line names it.</summary>
    internal const string UnnamedPersona = "?";

    /// <summary>The persona a "Your Cleric equipment set has been saved." line names (the one on at that moment), or null.</summary>
    internal static string? PersonaSaved(ReadOnlySpan<char> message)
    {
        if (message.Length < 30 || message[0] != 'Y' || !message.EndsWith("has been saved.", StringComparison.Ordinal))
        {
            return null;
        }

        Match match = PersonaSavedLine().Match(message.ToString());
        return match.Success ? match.Groups["persona"].Value.Trim() : null;
    }

    /// <summary>A character's class personas seen live: the one on, and each one's known level.</summary>
    private sealed class PersonaState
    {
        public string Current { get; set; } = string.Empty;
        public bool Switched { get; set; }
        public DateTime? Leaving { get; set; }
        public Dictionary<string, int> Levels { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, PersonaState> _personas = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Kill(string Mob, DateTime Time, long Line)
    {
        public bool Claimed { get; set; }
    }

    private sealed record Gain(double Percent, int Level, DateTime Time, long Line, Kill? Before, bool Plain, bool Raid, bool MayBeReward);

    /// <summary>Matches experience lines to kill lines for one log. Not thread-safe on its own.</summary>
    private sealed class Matcher
    {
        private readonly TimeSpan _tolerance;
        private readonly Action<Gain, string> _record;
        private Gain? _gain;
        private Kill? _kill;
        private long _line;
        private DateTime? _taskUpdated;

        public Matcher(TimeSpan tolerance, Action<Gain, string> record)
        {
            _tolerance = tolerance;
            _record = (gain, mob) =>
            {
                if (!double.IsNaN(gain.Percent)) // a level-up's kill whose worth isn't known
                {
                    record(gain, mob);
                }
            };
        }

        public void Expire(DateTime time)
        {
            if (_gain is not null && (_line - _gain.Line > LineWindow || (time - _gain.Time).Duration() > _tolerance))
            {
                Resolve();
            }
        }

        /// <summary>"Your task 'X' has been updated.": a reward's experience line follows in the same second.</summary>
        public void TaskUpdated(DateTime time)
        {
            Other(time);
            _taskUpdated = time;
        }

        /// <summary>Counts a line that is neither a gain nor a kill.</summary>
        public void Other(DateTime time)
        {
            _line++;
            Expire(time);
        }

        public void OnKill(string mob, DateTime time)
        {
            _line++;
            Expire(time);
            var kill = new Kill(mob, time, _line);
            if (_gain is not null)
            {
                kill.Claimed = true;
                _record(_gain, mob);
                _gain = null;
            }

            _kill = kill;
        }

        private int _levelUpFrom;
        private long _levelUpLine;
        private DateTime _levelUpTime;

        /// <summary>
        /// A level-up line. EQ writes it just before the experience line of the kill that caused it, so that next gain is counted at
        /// <paramref name="previousLevel"/>, the level the character had when it made the kill.
        /// </summary>
        public void LevelUp(int previousLevel, DateTime time)
        {
            _line++;
            Expire(time);
            _levelUpFrom = previousLevel;
            _levelUpLine = _line;
            _levelUpTime = time;
        }

        /// <param name="plain">Experience that is not party or raid experience, as a task's reward always is.</param>
        public void OnGain(double percent, int level, DateTime time, bool plain, bool raid = false)
        {
            _line++;
            Expire(time);
            bool mayBeReward = plain && _taskUpdated is { } updated && (time - updated).Duration() <= _tolerance;
            if (_gain is { MayBeReward: true })
            {
                _gain = null; // the reward comes first, then the kill's own experience
            }
            else if (_gain is { Plain: false } && mayBeReward)
            {
                return; // the waiting party experience is the kill's
            }
            else if (_gain is not null)
            {
                Resolve();
            }

            if (_levelUpFrom > 0 && _line - _levelUpLine <= LineWindow && (time - _levelUpTime).Duration() <= _tolerance)
            {
                level = _levelUpFrom;
                percent = LevelUpExp.AtOldLevel(percent, level + 1) ?? double.NaN; // shown as a percent of the new level
            }

            _levelUpFrom = 0;

            Kill? before = _kill is { Claimed: false } k && _line - k.Line <= LineWindow && (time - k.Time).Duration() <= _tolerance ? k : null;
            _gain = new Gain(percent, level, time, _line, before, plain, raid, mayBeReward);
        }

        /// <summary>Settles a waiting gain: the unclaimed kill just before it, a task's reward (left out), or an unknown mob.</summary>
        public void Resolve()
        {
            if (_gain is not { } gain)
            {
                return;
            }

            _gain = null;
            if (gain.Before is { Claimed: false } before)
            {
                before.Claimed = true;
                _record(gain, before.Mob);
            }
            else if (!gain.MayBeReward)
            {
                _record(gain, string.Empty);
            }
        }
    }

    private sealed class Row
    {
        public string Display = string.Empty;
        public int Kills;
        public double Percent;
        public double Full;
        public DateTime LastUtc;

        /// <summary>What each kill gave in a full group (three digits are plenty for a middle value) and how many gave it.</summary>
        public List<(double Percent, int Kills)>? Each;

        public void Count(double full, int kills)
        {
            double value = ThreeDigits(full);
            Each ??= new List<(double, int)>(1);
            int at = Each.FindIndex(e => e.Percent == value);
            if (at < 0)
            {
                Each.Add((value, kills));
            }
            else
            {
                Each[at] = (value, Each[at].Kills + kills);
            }
        }

        /// <summary>The kills by what they gave; those only known as a total (from before 1.34.2) each count as their average.</summary>
        public IReadOnlyList<(double Percent, int Kills)> Values()
        {
            int unknown = Kills - (Each?.Sum(e => e.Kills) ?? 0);
            double known = Each?.Sum(e => e.Percent * e.Kills) ?? 0;
            double left = Full - known;
            left = left <= (known * 0.005) + 0.0001 ? 0 : left; // no more than the rounding: they gave nothing
            var values = new List<(double, int)>(Each ?? new());
            if (unknown > 0)
            {
                values.Add((Math.Max(0, left) / unknown, unknown));
            }

            return values;
        }

        public string? SaveEach() => Each is null ? null : string.Join(' ', Each.Select(e =>
            e.Percent.ToString("R", CultureInfo.InvariantCulture) + (e.Kills == 1 ? string.Empty : "x" + e.Kills.ToString(CultureInfo.InvariantCulture))));

        public void LoadEach(string? saved)
        {
            foreach (string part in (saved ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] pair = part.Split('x');
                int kills = 1;
                if (double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double percent) && double.IsFinite(percent)
                    && (pair.Length == 1 || int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out kills)) && kills > 0)
                {
                    Count(percent, kills);
                }
            }
        }

        private static double ThreeDigits(double value)
        {
            if (value <= 0)
            {
                return 0;
            }

            int decimals = Math.Clamp(2 - (int)Math.Floor(Math.Log10(value)), 0, 15);
            return Math.Round(value, decimals);
        }
    }

    private sealed record LiveRecord(int Level, string Mob, double Percent, DateTime Utc, KillLike? Like, string Zone, double Full, DayKill? Day = null);

    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<(int Level, string Mob, string Zone), Row>> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Matcher> _matchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<LiveRecord>> _liveDuringScan = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _scanned = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, string, int>? _levelProvider;
    private string? _filePath;
    private bool _dirty;
    private bool _recorded;
    private long _version;

    /// <summary>Changes whenever a row changes.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Where a live gain looks up the character's level: (name, server) to level, 0 when not known.</summary>
    public void SetLevelProvider(Func<string, string, int> levelProvider) => _levelProvider = levelProvider;

    private Func<string, string, DateTime, double>? _boostProbe;

    /// <summary>Says what Lesson of the Devoted or a potion multiplies a live character's experience by (0: not known): its kills are kept at
    /// their normal experience, or left out.</summary>
    public void SetBoostProbe(Func<string, string, DateTime, double> boostProbe) => _boostProbe = boostProbe;

    private readonly KillKinds _kinds = new();
    private readonly Dictionary<string, Dictionary<(int Level, KillLike Like), (int Kills, double Percent)>> _usual = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<DayKill, (int Kills, double Percent)>> _days = new(StringComparer.OrdinalIgnoreCase);
    private long _daysVersion;
    private readonly HashSet<string> _usualScanned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, KillSetting> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _settingSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A group seen longer ago than this may have changed while the app was closed.</summary>
    private static readonly TimeSpan GroupLasts = TimeSpan.FromHours(1);

    /// <summary>What a kill's experience depends on, or null when the mob's level, its kind or the zone isn't known.</summary>
    /// <param name="party">The size of the character's group, 0 when it isn't known.</param>
    private static KillLike? LikeOf((int Level, bool Weak)? kind, KillSetting setting, Gain gain, int party) =>
        kind is { } k && setting.Zone.Length > 0 && gain.Level > 0 && gain.Percent > 0
            ? new KillLike(k.Level, k.Weak, setting.Zone.ToLowerInvariant(), gain.Raid ? -1 : gain.Plain ? 1 : Math.Min(party, GroupShare.Full))
            : null;

    /// <summary>The size of a character's group: from its own log, or from the log of another of your characters that it is grouped with.</summary>
    private int PartySizeLocked(string key, string character, string server)
    {
        if (_settings[key].PartySize is > 0 and int own)
        {
            return own;
        }

        string prefix = server + "|";
        DateTime now = _settingSeen.GetValueOrDefault(key);
        foreach ((string other, KillSetting setting) in _settings)
        {
            if (setting.PartySize > 0 && other.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && setting.Has(character)
                && (now - _settingSeen.GetValueOrDefault(other)).Duration() < TimeSpan.FromMinutes(5))
            {
                return setting.PartySize;
            }
        }

        return 0;
    }

    private readonly List<(string Server, string Key, string Character, string Mob, DateTime Time)> _partyKills = new();

    /// <summary>Your characters that get party experience for the same kill are in one group.</summary>
    private void GroupedLocked(string key, string server, string character, string mob, Gain gain)
    {
        if (mob.Length == 0 || gain.Plain || gain.Raid)
        {
            return;
        }

        _partyKills.RemoveAll(k => (gain.Time - k.Time).Duration() > LiveTolerance);
        foreach (var other in _partyKills.Where(k => k.Key != key && k.Server.Equals(server, StringComparison.OrdinalIgnoreCase)
            && k.Mob.Equals(mob, StringComparison.OrdinalIgnoreCase) && _settings[k.Key].Zone == _settings[key].Zone))
        {
            _settings[key].SeenWith(other.Character);
            _settings[other.Key].SeenWith(character);
        }

        _partyKills.Add((server, key, character, mob, gain.Time));
    }

    /// <summary>Where a kill counts for the experience by level, or null when its group's size isn't known or the cap hides its real amount.</summary>
    private static DayKill? DayKillOf(KillLike? like, KillSetting setting, string mob, Gain gain, DateTime utc) =>
        like is { Weak: false, Group: > 0 } known && gain.Percent < ExpByLevel.Cap
            ? new DayKill(gain.Level, known.MobLevel, Maps.ZoneVersions.NameFor(setting.Zone, mob, known.MobLevel) ?? setting.Zone, known.Group, ExpByLevel.Day(utc))
            : null;

    private void AddDayLocked(string key, DayKill kill, double percent)
    {
        if (!_days.TryGetValue(key, out var days))
        {
            _days[key] = days = new();
        }

        (int Kills, double Percent) had = days.GetValueOrDefault(kill);
        days[kill] = (had.Kills + 1, had.Percent + percent);
        _daysVersion++;
        _dirty = true;
    }

    /// <summary>Changes whenever <see cref="DayKills"/> does.</summary>
    public long DaysVersion
    {
        get
        {
            lock (_gate)
            {
                return _daysVersion;
            }
        }
    }

    /// <summary>Every kill of a normal mob whose level and group size are known, summed per day (experience as the log shows it).</summary>
    public IReadOnlyList<DayKillRow> DayKills()
    {
        lock (_gate)
        {
            return _days.SelectMany(c => c.Value.Select(d =>
            {
                int bar = c.Key.IndexOf('|');
                return new DayKillRow(c.Key[..bar].ToLowerInvariant(), c.Key[(bar + 1)..], d.Key, d.Value.Kills, d.Value.Percent);
            })).ToList();
        }
    }

    /// <summary>What a kill would give in a full group. Raid experience is shared another way and stays as it is.</summary>
    private static double InFullGroup(Gain gain, int party) =>
        gain.Raid ? gain.Percent : gain.Percent * GroupShare.ToAlone(gain.Plain ? 1 : party) / GroupShare.FullFactor;

    private void AddUsualLocked(string key, int level, KillLike like, double percent)
    {
        if (!_usual.TryGetValue(key, out var usual))
        {
            _usual[key] = usual = new();
        }

        (int Kills, double Percent) had = usual.GetValueOrDefault((level, like));
        usual[(level, like)] = (had.Kills + 1, had.Percent + percent);
        _dirty = true;
    }

    /// <summary>Compares a live kill with the usual for kills just like it, and tells about it once.</summary>
    private void CompareLocked(string key, Gain gain, KillLike like, Action markTold, bool told)
    {
        if (!told && _usual.TryGetValue(key, out var known) && known.TryGetValue((gain.Level, like), out (int Kills, double Percent) usual)
            && usual.Kills > 0 && usual.Percent > 0)
        {
            markTold();
            _liveKills.Add((gain.Percent / (usual.Percent / usual.Kills), usual.Kills, gain.Time));
        }
    }

    private static string Key(string character, string server) => $"{server}|{character}";

    /// <summary>The stored name of a mob: one that starts with a lower-case letter wins, as EQ writes it mid-sentence.</summary>
    private static string BetterName(string known, string seen)
    {
        if (seen.StartsWith("A ", StringComparison.Ordinal) || seen.StartsWith("An ", StringComparison.Ordinal))
        {
            seen = char.ToLowerInvariant(seen[0]) + seen[1..];
        }

        return known.Length == 0 || (char.IsUpper(known[0]) && seen.Length > 0 && char.IsLower(seen[0])) ? seen : known;
    }

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _filePath = path;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<MobExperienceFile>(File.ReadAllText(path)) is { } saved)
                {
                    foreach (MobExperienceEntry entry in saved.Entries)
                    {
                        if (string.IsNullOrWhiteSpace(entry.Character) || entry.Kills <= 0 || Parsing.LogFileName.IsCopyOfServer(entry.Server))
                        {
                            continue;
                        }

                        Row row = RowFor(Key(entry.Character, entry.Server ?? string.Empty), entry.Level, entry.Mob ?? string.Empty, Maps.ZoneNames.ForKill(entry.Zone));
                        row.Kills += entry.Kills;
                        row.Percent += entry.Percent;
                        row.Full += entry.Full;
                        row.LoadEach(entry.Each);
                        row.LastUtc = entry.LastUtc > row.LastUtc ? entry.LastUtc : row.LastUtc;
                    }

                    bool current = saved.MercenariesCounted && saved.ByZone && saved.ByDay;
                    foreach (UsualExperienceEntry entry in current ? saved.Usual ?? new List<UsualExperienceEntry>() : new List<UsualExperienceEntry>())
                    {
                        string zone = Maps.ZoneNames.ForKill(entry.Zone).ToLowerInvariant();
                        if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Kills > 0 && zone.Length > 0)
                        {
                            if (!_usual.TryGetValue(entry.Key, out var usual))
                            {
                                _usual[entry.Key] = usual = new();
                            }

                            (int Level, KillLike) like = (entry.Level, new KillLike(entry.MobLevel, entry.Weak, zone, entry.Group));
                            (int Kills, double Percent) had = usual.GetValueOrDefault(like); // a zone's two names are one zone since 1.34.1
                            usual[like] = (had.Kills + entry.Kills, had.Percent + entry.Percent);
                        }
                    }

                    foreach (DayKillEntry entry in current ? saved.Days ?? new List<DayKillEntry>() : new List<DayKillEntry>())
                    {
                        string zone = Maps.ZoneNames.ForKill(entry.Zone);
                        if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Key.Contains('|') && entry.Kills > 0 && zone.Length > 0)
                        {
                            if (!_days.TryGetValue(entry.Key, out var days))
                            {
                                _days[entry.Key] = days = new();
                            }

                            var kill = new DayKill(entry.Level, entry.MobLevel, zone, entry.Group, entry.Day);
                            (int Kills, double Percent) had = days.GetValueOrDefault(kill);
                            days[kill] = (had.Kills + entry.Kills, had.Percent + entry.Percent);
                        }
                    }

                    _daysVersion++;
                    foreach (KillSettingEntry entry in saved.Settings ?? new List<KillSettingEntry>())
                    {
                        if (!string.IsNullOrWhiteSpace(entry.Key))
                        {
                            _settings[entry.Key] = KillSetting.From(entry, (DateTime.UtcNow - entry.Seen).Duration() < GroupLasts);
                            _settingSeen[entry.Key] = entry.Seen;
                        }
                    }

                    _usualScanned.UnionWith(saved.NoRewards && current && saved.ByKill && saved.LevelsAndPotions && saved.LevelUps ? saved.UsualScanned ?? new List<string>() : new List<string>());

                    foreach (string key in saved.NoRewards ? saved.Scanned : new List<string>())
                    {
                        _scanned.Add(key);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // a damaged file starts empty
            }
        }

        Interlocked.Increment(ref _version);
    }

    private Row RowFor(string key, int level, string mob, string zone)
    {
        if (!_rows.TryGetValue(key, out Dictionary<(int, string, string), Row>? rows))
        {
            rows = new Dictionary<(int, string, string), Row>();
            _rows[key] = rows;
        }

        (int, string, string) id = (level, mob.ToLowerInvariant(), zone.ToLowerInvariant());
        if (!rows.TryGetValue(id, out Row? row))
        {
            row = new Row();
            rows[id] = row;
        }

        row.Display = BetterName(row.Display, mob);
        return row;
    }

    private void AddLocked(string key, int level, string mob, string zone, double percent, double full, DateTime utc)
    {
        Row row = RowFor(key, level, mob, zone);
        row.Kills++;
        row.Percent += percent;
        row.Full += full;
        if (mob.Length > 0 && zone.Length > 0)
        {
            row.Count(full, 1);
        }

        if (utc > row.LastUtc)
        {
            row.LastUtc = utc;
        }

        _dirty = true;
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (string.IsNullOrWhiteSpace(characterName))
        {
            return;
        }

        string server = serverName ?? string.Empty;
        string key = Key(characterName, server);
        if (TrackPersonaLive(key, characterName, server, message, receivedUtc))
        {
            return;
        }

        Line kind = Classify(message, out double percent, out string mob);
        if (kind == Line.Kill && DeathLines.IsNoKill(message, receivedUtc))
        {
            kind = Line.Other;
        }

        if (kind == Line.Gain && _boostProbe?.Invoke(characterName, server, receivedUtc) is { } boost)
        {
            if (boost > 0)
            {
                percent /= boost;
            }
            else
            {
                kind = Line.Other;
            }
        }

        bool changed;
        (double, int, DateTime)[]? kills = null;
        lock (_gate)
        {
            _recorded = false;
            _kinds.OnLine(key, server, message, receivedUtc);
            if (!_settings.TryGetValue(key, out KillSetting? setting))
            {
                _settings[key] = setting = new KillSetting();
            }

            setting.OnLine(message, receivedUtc);
            _settingSeen[key] = receivedUtc;
            if (!_matchers.TryGetValue(key, out Matcher? matcher))
            {
                matcher = new Matcher(LiveTolerance, (gain, killed) =>
                {
                    KillLike? like = null;
                    DayKill? day = null;
                    string zone = _settings[key].Zone;
                    GroupedLocked(key, server, characterName, killed, gain);
                    double full = InFullGroup(gain, PartySizeLocked(key, characterName, server));
                    if (killed.Length > 0)
                    {
                        (int, bool)? kind = _kinds.Kill(key, server, killed, gain.Time, out Action markTold, out bool told);
                        like = LikeOf(kind, _settings[key], gain, PartySizeLocked(key, characterName, server));
                        if (like is { } known)
                        {
                            CompareLocked(key, gain, known, markTold, told);
                            AddUsualLocked(key, gain.Level, known, gain.Percent);
                            day = DayKillOf(known, _settings[key], killed, gain, gain.Time);
                            if (day is not null && !_kinds.CountOnce(server, killed, gain.Time, gain.Level))
                            {
                                day = null;
                            }

                            if (day is { } counted)
                            {
                                AddDayLocked(key, counted, gain.Percent);
                            }
                        }
                    }

                    AddLocked(key, gain.Level, killed, zone, gain.Percent, full, gain.Time);
                    if (_liveDuringScan.TryGetValue(key, out List<LiveRecord>? live))
                    {
                        live.Add(new LiveRecord(gain.Level, killed, gain.Percent, gain.Time, like, zone, full, day));
                    }

                    _recorded = true;
                });
                _matchers[key] = matcher;
            }

            switch (kind)
            {
                case Line.LevelUp:
                    matcher.LevelUp((int)percent, receivedUtc);
                    if (_personas.TryGetValue(key, out PersonaState? leveled) && leveled.Switched)
                    {
                        leveled.Levels[leveled.Current] = NewLevel(message);
                    }

                    break;
                case Line.LevelLoss:
                    matcher.Other(receivedUtc);
                    if (_personas.TryGetValue(key, out PersonaState? lowered) && lowered.Switched)
                    {
                        lowered.Levels[lowered.Current] = (int)percent;
                    }

                    break;
                case Line.Gain:
                    matcher.OnGain(percent, LiveLevel(key, characterName, server, receivedUtc), receivedUtc, IsPlain(message), IsRaid(message));
                    break;
                case Line.Kill:
                    matcher.OnKill(mob, receivedUtc);
                    break;
                default:
                    if (KillPace.IsTaskUpdate(message))
                    {
                        matcher.TaskUpdated(receivedUtc);
                        break;
                    }

                    matcher.Other(receivedUtc);
                    break;
            }

            changed = _recorded;
            if (_liveKills.Count > 0)
            {
                kills = _liveKills.ToArray();
                _liveKills.Clear();
            }
        }

        if (changed)
        {
            Interlocked.Increment(ref _version);
        }

        foreach ((double ratio, int usualKills, DateTime time) in kills ?? Array.Empty<(double, int, DateTime)>())
        {
            LiveKill?.Invoke(ratio, usualKills, time);
        }
    }

    /// <summary>
    /// A live kill's experience against the usual for kills like it (same character level, mob level and kind, zone and group size), once per
    /// kill however many of your characters logged it: the ratio (1.0 = as usual),
    /// how many kills the usual is from, and when. Raised outside the store's lock.
    /// </summary>
    public event Action<double, int, DateTime>? LiveKill;

    private readonly List<(double Ratio, int UsualKills, DateTime Time)> _liveKills = new();

    /// <summary>Settles gains still waiting for a kill line once their time has passed (a quiet log has no next line to do it).</summary>
    public void ResolveExpired(DateTime nowUtc)
    {
        bool changed;
        lock (_gate)
        {
            _recorded = false;
            foreach (Matcher matcher in _matchers.Values)
            {
                matcher.Expire(nowUtc);
            }

            changed = _recorded;
        }

        if (changed)
        {
            Interlocked.Increment(ref _version);
        }
    }

    private enum Line
    {
        Other,
        Gain,
        Kill,
        LevelUp,
        LevelLoss,
    }

    private static bool IsPlain(ReadOnlySpan<char> message) =>
        !message.Contains(" party ", StringComparison.Ordinal) && !message.Contains(" raid ", StringComparison.Ordinal);

    private static bool IsRaid(ReadOnlySpan<char> message) => message.Contains(" raid ", StringComparison.Ordinal);

    private static Line Classify(ReadOnlySpan<char> message, out double percent, out string mob)
    {
        percent = 0;
        mob = string.Empty;
        if (message.Length < 12 || message[^1] != '!' && message[^1] != ')')
        {
            return Line.Other;
        }

        if (message[^1] == '!' && message.StartsWith("You have gained ", StringComparison.Ordinal) && message.Contains("Welcome to level ", StringComparison.Ordinal))
        {
            // The level before the level-up, passed back in percent.
            Match level = LevelLine().Match(message.ToString());
            if (level.Success && int.TryParse(level.Groups["level"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int newLevel))
            {
                int gained = level.Groups["count"].Success && int.TryParse(level.Groups["count"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 1;
                percent = Math.Max(0, newLevel - gained);
                return Line.LevelUp;
            }

            return Line.Other;
        }

        if (Roster.RosterLineParser.TryParseLevelLoss(message, out int lowered))
        {
            percent = lowered; // the level it is now
            return Line.LevelLoss;
        }

        if (message.StartsWith("You gain", StringComparison.Ordinal) && message.Contains("experience", StringComparison.Ordinal))
        {
            Match xp = XpLine().Match(message.ToString());
            if (!xp.Success)
            {
                return Line.Other;
            }

            if (xp.Groups["p"].Success)
            {
                percent = double.Parse(xp.Groups["p"].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            }

            return Line.Gain;
        }

        if (message[^1] == '!' && message.Contains(" slain ", StringComparison.Ordinal))
        {
            Match kill = KillLine().Match(message.ToString());
            if (kill.Success)
            {
                mob = kill.Groups["mob"].Value.Trim();
                return mob.Length == 0 ? Line.Other : Line.Kill;
            }
        }

        return Line.Other;
    }

    /// <summary>Characters with any rows, in name order.</summary>
    public IReadOnlyList<MobExperienceCharacter> Characters()
    {
        lock (_gate)
        {
            return _rows
                .Where(p => p.Value.Count > 0)
                .Select(p =>
                {
                    int bar = p.Key.IndexOf('|');
                    return new MobExperienceCharacter(p.Key[(bar + 1)..], p.Key[..bar]);
                })
                .OrderBy(c => c.Character, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Server, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>One character's rows: highest level first, then most experience per kill.</summary>
    public IReadOnlyList<MobExperienceRow> Rows(string character, string server)
    {
        lock (_gate)
        {
            if (!_rows.TryGetValue(Key(character, server), out Dictionary<(int, string, string), Row>? rows))
            {
                return Array.Empty<MobExperienceRow>();
            }

            return rows
                .GroupBy(p => (p.Key.Item1, p.Key.Item2))
                .Select(g => new MobExperienceRow(g.Key.Item1, g.Select(p => p.Value.Display).Aggregate(BetterName), g.Sum(p => p.Value.Kills),
                    g.Sum(p => p.Value.Percent), g.Max(p => p.Value.LastUtc)))
                .OrderByDescending(r => r.Level)
                .ThenByDescending(r => r.AveragePercent)
                .ThenBy(r => r.Mob, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>One character's kills with a known mob and zone, per level.</summary>
    public IReadOnlyList<MobZoneExperienceRow> ZoneRows(string character, string server)
    {
        lock (_gate)
        {
            return !_rows.TryGetValue(Key(character, server), out Dictionary<(int Level, string Mob, string Zone), Row>? rows)
                ? Array.Empty<MobZoneExperienceRow>()
                : rows.Where(p => p.Key.Mob.Length > 0 && p.Key.Zone.Length > 0)
                    .Select(p => new MobZoneExperienceRow(p.Key.Level, p.Value.Display, p.Key.Zone, p.Value.Kills, p.Value.Full, p.Value.Values())).ToList();
        }
    }

    /// <summary>
    /// After an update's reread: kills the log no longer has stay in the table, in the zone they were known to be in. A mob is only looked at as a whole, as the
    /// level of a kill can be read differently from a log than live.
    /// </summary>
    private void KeepLostLocked(string key, Dictionary<(int Level, string Mob, string Zone), Row> old)
    {
        Dictionary<string, List<KeyValuePair<(int Level, string Mob, string Zone), Row>>> now = _rows.GetValueOrDefault(key, new())
            .GroupBy(p => p.Key.Mob).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var mob in old.Where(p => p.Key.Mob.Length > 0).GroupBy(p => p.Key.Mob))
        {
            List<KeyValuePair<(int Level, string Mob, string Zone), Row>> found = now.GetValueOrDefault(mob.Key, new());
            int lost = mob.Sum(p => p.Value.Kills) - found.Sum(p => p.Value.Kills);
            foreach (var level in mob.GroupBy(p => p.Key.Level).OrderBy(g => g.Key))
            {
                int had = level.Sum(p => p.Value.Kills);
                int gone = Math.Min(lost, had - found.Where(p => p.Key.Level == level.Key).Sum(p => p.Value.Kills));
                if (gone <= 0)
                {
                    continue;
                }

                lost -= gone;
                foreach (((int Level, string Mob, string Zone) id, Row before) in level.OrderByDescending(p => p.Key.Zone.Length > 0))
                {
                    int here = Math.Min(gone, before.Kills - found.Where(p => p.Key == id).Sum(p => p.Value.Kills));
                    if (here <= 0)
                    {
                        continue;
                    }

                    Row row = RowFor(key, id.Level, before.Display, id.Zone);
                    row.Kills += here;
                    row.Percent += before.Percent * here / before.Kills;
                    row.Full += before.Full * here / before.Kills;
                    row.LastUtc = before.LastUtc > row.LastUtc ? before.LastUtc : row.LastUtc;
                    gone -= here;
                }
            }
        }
    }

    /// <summary>True once the history of this character's log has been read.</summary>
    public bool IsScanned(string character, string server)
    {
        lock (_gate)
        {
            return _scanned.Contains(Key(character, server)) && _usualScanned.Contains(Key(character, server));
        }
    }

    /// <summary>
    /// Rebuilds one character from its whole log, replacing what was kept for it. Gains that arrive live while the log is read are
    /// kept when they are newer than the last line read. <paramref name="currentLevel"/> is the character's level now, used only for a
    /// log with no level-up or /who of the character at all (so its level never changed in that log).
    /// </summary>
    public bool ScanLog(string path, string character, string server, int currentLevel, CancellationToken cancellation = default)
    {
        string key = Key(character, server);
        lock (_gate)
        {
            _liveDuringScan[key] = new List<LiveRecord>();
        }

        var found = new List<LiveRecord>();
        var setting = new KillSetting();
        DateTime lastLineUtc = DateTime.MinValue;
        bool ok = false;
        try
        {
            ok = ReadHistory(path, character, currentLevel, found, setting, out lastLineUtc, cancellation);
        }
        finally
        {
            lock (_gate)
            {
                _liveDuringScan.Remove(key, out List<LiveRecord>? live);
                if (ok)
                {
                    // Read before, by an older version: what the log no longer has is kept.
                    bool updated = _scanned.Contains(key) && !_usualScanned.Contains(key);
                    _rows.Remove(key, out Dictionary<(int, string, string), Row>? old);
                    _usual.Remove(key);
                    _days.Remove(key, out var oldDays);
                    _daysVersion++;
                    int firstDay = found.Select(f => ExpByLevel.Day(f.Utc)).DefaultIfEmpty(int.MaxValue).Min();
                    foreach ((DayKill kill, (int kills, double percent)) in oldDays ?? new())
                    {
                        if (kill.Day < firstDay) // the log no longer goes back that far (old logs are moved to the archive)
                        {
                            (_days.TryGetValue(key, out var kept) ? kept : _days[key] = new())[kill] = (kills, percent);
                        }
                    }

                    void Keep(LiveRecord record)
                    {
                        AddLocked(key, record.Level, record.Mob, record.Zone, record.Percent, record.Full, record.Utc);
                        if (record is { Like: { } like, Level: > 0 })
                        {
                            AddUsualLocked(key, record.Level, like, record.Percent);
                        }

                        if (record is { Day: { } day, Level: > 0 })
                        {
                            AddDayLocked(key, day with { Level = record.Level }, record.Percent);
                        }
                    }

                    foreach (LiveRecord record in found)
                    {
                        Keep(record);
                    }

                    if ((!_settings.TryGetValue(key, out KillSetting? now) || !now.Touched) && (DateTime.UtcNow - lastLineUtc).Duration() < GroupLasts)
                    {
                        _settings[key] = setting;
                    }

                    foreach (LiveRecord record in live ?? new List<LiveRecord>())
                    {
                        if (record.Utc > lastLineUtc.AddSeconds(1))
                        {
                            Keep(record);
                        }
                    }

                    if (updated && old is not null)
                    {
                        KeepLostLocked(key, old);
                    }

                    _usualScanned.Add(key);
                    _scanned.Add(key);
                    _dirty = true;
                }
            }
        }

        if (ok)
        {
            Interlocked.Increment(ref _version);
            Flush();
        }

        return ok;
    }

    private static bool ReadHistory(
        string path, string character, int currentLevel, List<LiveRecord> found, KillSetting setting, out DateTime lastLineUtc, CancellationToken cancellation)
    {
        lastLineUtc = DateTime.MinValue;
        int level = 0;
        // Each class persona has its own level. Gains made before a persona's level is known wait for its first level-up or /who.
        string persona = string.Empty;
        bool switched = false;
        var personaLevels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var waiting = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase); // indexes in found, by persona
        var firstLevel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);    // the level those gains were made at
        var kinds = new KillKinds();
        var matcher = new Matcher(TimeSpan.Zero, (gain, mob) =>
        {
            int gainLevel = gain.Level > 0 ? gain.Level : firstLevel.GetValueOrDefault(persona);
            if (gainLevel == 0)
            {
                if (!waiting.TryGetValue(persona, out List<int>? list))
                {
                    waiting[persona] = list = new List<int>();
                }

                list.Add(found.Count);
            }

            // A level not known yet is filled in later; the kill counts for the usual amounts once it is.
            KillLike? like = mob.Length > 0
                ? LikeOf(kinds.Kill(string.Empty, string.Empty, mob, gain.Time, out _, out _), setting, gain with { Level = Math.Max(1, gainLevel) },
                    setting.PartySize) : null;
            DateTime utc = DateTime.SpecifyKind(gain.Time, DateTimeKind.Local).ToUniversalTime();
            DayKill? day = DayKillOf(like, setting, mob, gain, utc);
            found.Add(new LiveRecord(gainLevel, mob, gain.Percent, utc, like, setting.Zone, InFullGroup(gain, setting.PartySize),
                day is not null && kinds.CountOnce(string.Empty, mob, gain.Time, 0) ? day : null));
        });

        void LevelKnown(int levelBefore)
        {
            if (firstLevel.ContainsKey(persona) || levelBefore <= 0)
            {
                return;
            }

            firstLevel[persona] = levelBefore;
            if (waiting.Remove(persona, out List<int>? list))
            {
                foreach (int index in list)
                {
                    found[index] = found[index] with { Level = levelBefore };
                }
            }
        }

        void Rename(string name)
        {
            if (persona.Length > 0 && persona != UnnamedPersona)
            {
                // EQ names another persona than the one thought to be on: it was switched to without a "loaded" line (its set was
                // empty). The level tracked was the old one's; this one's is what it last was, or unknown.
                matcher.Resolve();
                personaLevels[persona] = level;
                switched = true;
                persona = name;
                level = personaLevels.GetValueOrDefault(name);
                firstLevel.Remove(name);
                waiting.Remove(name);
                if (level > 0)
                {
                    firstLevel[name] = level;
                }

                return;
            }

            // The persona on until now turns out to be <name>: what was learned about it is its.
            string from = persona;
            persona = name;
            firstLevel.Remove(name); // from an earlier stint on it
            waiting.Remove(name);
            if (firstLevel.Remove(from, out int known))
            {
                firstLevel[name] = known;
            }

            if (waiting.Remove(from, out List<int>? before))
            {
                waiting[name] = before;
            }

            if (level == 0 && personaLevels.GetValueOrDefault(name) is > 0 and int had)
            {
                level = had;
                LevelKnown(had);
            }
        }

        void SwitchPersona(string next, int nextLevel)
        {
            matcher.Resolve();
            if (next.Equals(persona, StringComparison.OrdinalIgnoreCase) && next != UnnamedPersona)
            {
                return; // the same persona loaded again
            }

            if (persona != UnnamedPersona || level > 0)
            {
                personaLevels[persona] = level;
            }

            switched = true;
            persona = next;
            level = nextLevel;
            firstLevel.Remove(next);
            waiting.Remove(next);
            if (nextLevel > 0)
            {
                firstLevel[next] = nextLevel;
            }
        }

        // "Your Bard equipment set has been saved." is written as a persona is left. A "loaded" line names the next one; without it the
        // next persona is unknown until its own "saved" line (and a save with no switch at all reads the same way, then names it again).
        DateTime time = DateTime.MinValue;
        DateTime? leaving = null;
        void Settle()
        {
            if (leaving is { } since && (time - since).TotalSeconds > 10)
            {
                leaving = null;
                SwitchPersona(UnnamedPersona, 0);
            }
        }

        try
        {
            using IDisposable reading = Pipeline.LogCutGate.Read(path);
            long count = 0;
            var lesson = new LessonClock();
            foreach (string line in Progress.LogHistoryReader.Lines(path))
            {
                if ((++count & 0xFFF) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Pipeline.HistoryThrottle.Wait(cancellation); // a live fight comes first
                }

                if (line.Length <= LogLineFormat.MessageOffset)
                {
                    continue;
                }

                ReadOnlySpan<char> message = line.AsSpan(LogLineFormat.MessageOffset);
                lesson.FeedLine(line);
                DateTime at = time;
                if ((KillSetting.Wants(message) || (message[^1] == ')' && message.Contains("(Lvl: ", StringComparison.Ordinal)))
                    && LogLineFormat.TryParseTimestamp(line, out DateTime now))
                {
                    at = now;
                    setting.OnLine(message, at);
                }

                kinds.OnLine(string.Empty, string.Empty, message, at);
                if (PersonaLoaded(message) is { } loadedPersona)
                {
                    leaving = null;
                    SwitchPersona(loadedPersona, personaLevels.GetValueOrDefault(loadedPersona));
                    matcher.Other(time);
                    continue;
                }

                if (PersonaCreated(message))
                {
                    leaving = null;
                    SwitchPersona(UnnamedPersona, NewPersonaLevel);
                    matcher.Other(time);
                    continue;
                }

                if (PersonaSaved(message) is { } savedPersona)
                {
                    if (LogLineFormat.TryParseTimestamp(line, out DateTime savedAt))
                    {
                        time = savedAt;
                    }

                    if (!savedPersona.Equals(persona, StringComparison.OrdinalIgnoreCase))
                    {
                        Rename(savedPersona);
                    }

                    leaving = time;
                    matcher.Other(time);
                    continue;
                }

                bool who = message.Length > 4 && message[0] == '[' && char.IsAsciiDigit(message[1]);
                double value = 0;
                string mob = string.Empty;
                Line kind = who ? Line.Other : Classify(message, out value, out mob);
                if (kind == Line.Kill && LogLineFormat.TryParseTimestamp(line, out DateTime died)
                    && DeathLines.IsNoKill(message, DateTime.SpecifyKind(died, DateTimeKind.Local).ToUniversalTime()))
                {
                    kind = Line.Other;
                }

                if (kind == Line.Other && !who)
                {
                    if (KillPace.IsTaskUpdate(message) && LogLineFormat.TryParseTimestamp(line, out DateTime updated))
                    {
                        time = updated;
                        matcher.TaskUpdated(time);
                        continue;
                    }

                    matcher.Other(time);
                    continue;
                }

                if (LogLineFormat.TryParseTimestamp(line, out DateTime stamp))
                {
                    time = stamp;
                }

                Settle();
                switch (kind)
                {
                    case Line.LevelUp:
                        int before = (int)value;
                        LevelKnown(before);
                        matcher.LevelUp(before, time);
                        level = NewLevel(message);
                        break;
                    case Line.LevelLoss:
                        matcher.Resolve(); // a kill still waiting was made at the old level
                        matcher.Other(time);
                        LevelKnown(level > 0 ? level : LostFrom(message));
                        level = (int)value;
                        break;
                    case Line.Gain:
                        if (lesson.Normal(value, time) is { } normal)
                        {
                            matcher.OnGain(normal, level, time, IsPlain(message), IsRaid(message));
                        }
                        else
                        {
                            matcher.Other(time);
                        }

                        break;
                    case Line.Kill:
                        matcher.OnKill(mob, time);
                        break;
                    default:
                        matcher.Other(time);
                        Match match = WhoLine().Match(message.ToString());
                        if (match.Success && match.Groups["name"].Value.Equals(character, StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(match.Groups["level"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int whoLevel) && whoLevel > 0)
                        {
                            // /who shows the class that is on, which names the persona for sure.
                            string shownClass = WhoClass(match);
                            if (shownClass.Length > 0 && !shownClass.Equals("ANONYMOUS", StringComparison.OrdinalIgnoreCase)
                                && !shownClass.Equals(persona, StringComparison.OrdinalIgnoreCase))
                            {
                                if (persona.Length == 0 || persona == UnnamedPersona)
                                {
                                    Rename(shownClass);
                                }
                                else
                                {
                                    Rename(shownClass); // on another persona than thought
                                }
                            }

                            leaving = null;
                            LevelKnown(whoLevel);
                            level = whoLevel;
                        }

                        break;
                }
            }

            matcher.Resolve();
            if (currentLevel > 0 && !switched)
            {
                LevelKnown(currentLevel); // with personas, the character's level now may be another persona's
            }

            if (time != DateTime.MinValue)
            {
                lastLineUtc = DateTime.SpecifyKind(time, DateTimeKind.Local).ToUniversalTime();
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The level a live gain is counted at: the persona's own after a persona switch (0 until it is known), else the character's.</summary>
    private int LiveLevel(string key, string character, string server, DateTime nowUtc)
    {
        if (!_personas.TryGetValue(key, out PersonaState? state))
        {
            return _levelProvider?.Invoke(character, server) ?? 0;
        }

        if (state.Leaving is { } since && (nowUtc - since).TotalSeconds > 10)
        {
            // Left a persona with no "loaded" line: on one not named yet.
            state.Leaving = null;
            state.Switched = true;
            state.Current = UnnamedPersona;
            state.Levels.Remove(UnnamedPersona);
        }

        return state.Switched ? state.Levels.GetValueOrDefault(state.Current) : _levelProvider?.Invoke(character, server) ?? 0;
    }

    /// <summary>Persona switches and /who lines of the character seen live. True when the line was a persona line (nothing else to do).</summary>
    private bool TrackPersonaLive(string key, string character, string server, ReadOnlySpan<char> message, DateTime nowUtc)
    {
        if (message.Length > 4 && message[0] == '[' && char.IsAsciiDigit(message[1]))
        {
            Match who = WhoLine().Match(message.ToString());
            if (who.Success && who.Groups["name"].Value.Equals(character, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(who.Groups["level"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int whoLevel) && whoLevel > 0)
            {
                lock (_gate)
                {
                    if (_personas.TryGetValue(key, out PersonaState? state) && state.Switched)
                    {
                        state.Levels[state.Current] = whoLevel;
                    }
                }
            }

            return false;
        }

        string? loaded = PersonaLoaded(message);
        string? saved = loaded is null ? PersonaSaved(message) : null;
        bool created = loaded is null && saved is null && PersonaCreated(message);
        if (loaded is null && saved is null && !created)
        {
            return false;
        }

        int characterLevel = _levelProvider?.Invoke(character, server) ?? 0;
        lock (_gate)
        {
            if (!_personas.TryGetValue(key, out PersonaState? state))
            {
                _personas[key] = state = new PersonaState();
            }

            if (saved is not null)
            {
                // The persona being left: it is the one on until now.
                if (!state.Switched)
                {
                    if (characterLevel > 0)
                    {
                        state.Levels[saved] = characterLevel;
                    }
                }
                else if (!saved.Equals(state.Current, StringComparison.OrdinalIgnoreCase))
                {
                    if (state.Levels.Remove(state.Current, out int level) && level > 0)
                    {
                        state.Levels[saved] = level;
                    }
                }

                state.Current = saved;
                state.Leaving = nowUtc;
                return true;
            }

            state.Leaving = null;
            state.Switched = true;
            state.Current = created ? UnnamedPersona : loaded!;
            if (created)
            {
                state.Levels[UnnamedPersona] = NewPersonaLevel;
            }
        }

        return true;
    }

    /// <summary>The level a level-up line welcomes the character to.</summary>
    private static int NewLevel(ReadOnlySpan<char> message)
    {
        Match match = LevelLine().Match(message.ToString());
        return match.Success && int.TryParse(match.Groups["level"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int level) ? level : 0;
    }

    /// <summary>The level a "You LOST 41 levels!" line was lowered from.</summary>
    private static int LostFrom(ReadOnlySpan<char> message) =>
        Roster.RosterLineParser.TryParseLevelLoss(message, out int lost, out int level) ? level + lost : 0;

    /// <summary>Forgets every row (and which logs were read).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _rows.Clear();
            _usual.Clear();
            _days.Clear();
            _daysVersion++;
            _usualScanned.Clear();
            _personas.Clear();
            _scanned.Clear();
            _dirty = true;
        }

        Interlocked.Increment(ref _version);
        Flush();
    }

    /// <summary>Writes the file when anything changed since the last write.</summary>
    public void Flush()
    {
        string json;
        string? path;
        lock (_gate)
        {
            if (!_dirty || _filePath is null)
            {
                return;
            }

            _dirty = false;
            path = _filePath;
            var file = new MobExperienceFile { NoRewards = true, MercenariesCounted = true, ByZone = true, ByDay = true, ByKill = true, LevelsAndPotions = true, LevelUps = true, Scanned = _scanned.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() };
            foreach ((string key, Dictionary<(int Level, string Mob, string Zone), Row> rows) in _rows)
            {
                int bar = key.IndexOf('|');
                foreach (((int level, string _, string zone), Row row) in rows)
                {
                    file.Entries.Add(new MobExperienceEntry
                    {
                        Server = key[..bar],
                        Character = key[(bar + 1)..],
                        Level = level,
                        Mob = row.Display,
                        Kills = row.Kills,
                        Percent = Math.Round(row.Percent, 3),
                        LastUtc = row.LastUtc,
                        Zone = zone,
                        Full = Math.Round(row.Full, 4),
                        Each = row.SaveEach(),
                    });
                }
            }

            foreach ((string key, var usual) in _usual)
            {
                foreach (((int level, KillLike like), (int kills, double percent)) in usual)
                {
                    file.Usual.Add(new UsualExperienceEntry
                    {
                        Key = key, Level = level, MobLevel = like.MobLevel, Weak = like.Weak, Zone = like.Zone, Group = like.Group,
                        Kills = kills, Percent = Math.Round(percent, 3),
                    });
                }
            }

            foreach ((string key, var days) in _days)
            {
                foreach ((DayKill kill, (int kills, double percent)) in days)
                {
                    file.Days.Add(new DayKillEntry
                    {
                        Key = key, Level = kill.Level, MobLevel = kill.MobLevel, Zone = kill.Zone, Group = kill.Group, Day = kill.Day,
                        Kills = kills, Percent = Math.Round(percent, 3),
                    });
                }
            }

            file.UsualScanned = _usualScanned.Order(StringComparer.OrdinalIgnoreCase).ToList();
            file.Settings = _settings.Where(p => p.Value.Zone.Length > 0).Select(p => p.Value.Save(p.Key, _settingSeen.GetValueOrDefault(p.Key))).ToList();
            json = JsonSerializer.Serialize(file);
        }

        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _dirty = true;
            }
        }
    }
}
