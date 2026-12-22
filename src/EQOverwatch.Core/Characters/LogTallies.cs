using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Characters;

/// <summary>Where coin came from: a completed trade, a corpse you looted, or your split of a group or raid kill.</summary>
public enum CoinSource
{
    Trade,
    Corpse,
    Split,
}

/// <summary>
/// Coin one character got or gave (<see cref="Copper"/> above 0 received, below 0 given). A trade names who it was with and when; corpse
/// loot and splits are summed per day (<see cref="Time"/> is that day's midnight).
/// </summary>
public sealed record CoinEntry(DateTime Time, string Character, string Server, CoinSource Source, long Copper, string With = "");

/// <summary>
/// Feign Death failures and skill-ups of one persona while the skill was <see cref="From"/> to <see cref="From"/> + 9 (0: skill not
/// known yet; -1: the spell version, with <see cref="Casts"/>).
/// </summary>
public sealed record FeignBracket(int From, int Fails, int SkillUps, string Persona = "", int Casts = 0)
{
    public const int Spell = -1;

    public string Range => From == Spell ? "Spell" : From == 0 ? "Skill not known" : string.Create(CultureInfo.InvariantCulture, $"{From}–{From + 9}");
}

/// <summary>
/// Totals read from every line of every log: Gate casts that completed and those that collapsed ("Your gate is too unstable, and
/// collapses."), Feign Death failures ("Name has fallen to the ground.") by the skill at the time, and coin from trades, corpses and splits.
/// The first read of a log reads all of it; later reads only what is new. Thread-safe.
/// </summary>
public sealed partial class LogTallyStore : ILogPositions
{
    private const int ChunkSize = 4 << 20;

    /// <summary>A Gate cast with no result this long after it began is left out.</summary>
    private static readonly TimeSpan GateWait = TimeSpan.FromSeconds(30);

    /// <summary>A fall this soon after a Feign Death spell began is that spell failing.</summary>
    private static readonly TimeSpan FeignWait = TimeSpan.FromSeconds(15);

    private sealed class Tally
    {
        public int Gated { get; set; }
        public int Collapsed { get; set; }
        public int FeignSkill { get; set; }
        public Dictionary<int, int> FeignFails { get; set; } = new();
        public Dictionary<int, int> FeignSkillUps { get; set; } = new();
        public int SpellFeigns { get; set; }
        public int SpellFeignFails { get; set; }
    }

    private sealed class SavedCoin
    {
        public DateTime T { get; set; }
        public string C { get; set; } = string.Empty;
        public string S { get; set; } = string.Empty;
        public CoinSource K { get; set; }
        public long P { get; set; }
        public string W { get; set; } = string.Empty;
    }

    private sealed class SavedFile
    {
        /// <summary>3: totals are kept per persona (character|server|persona), Feign Death by the class that has it.</summary>
        public int Format { get; set; }

        public Dictionary<string, long> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Tally> Tallies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SavedCoin> Coin { get; set; } = new();
    }

    /// <summary>What one log is in the middle of: a Gate cast waiting for its result and coin offered in an open trade.</summary>
    private sealed class Reading
    {
        public DateTime? GateBegan;
        public DateTime? FeignCast;
        public readonly Dictionary<string, long> Offered = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> Giving = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly object _gate = new();
    private string? _path;
    private Func<string, string, DateTime, string>? _personaAt;
    private SavedFile _file = new();
    private long _version;

    public LogTallyStore(string? path = null)
    {
        _path = path;
        Load();
    }

    /// <summary>
    /// The persona (class name) that was on for a character and server at a UTC time, or empty: each total is kept under that persona.
    /// </summary>
    public void SetPersonaResolver(Func<string, string, DateTime, string> personaAt) => _personaAt = personaAt;

    /// <summary>Goes up whenever a total changes.</summary>
    public long Version => Interlocked.Read(ref _version);

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            Load();
        }
    }

    [GeneratedRegex(@"^You begin casting (?:Greater |Group )?Gate(?: (?:I|II|III|IV|V))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex GateCastRegex();

    [GeneratedRegex(@"^You begin casting (?:Feign Death|Death Peace|Comatose)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex FeignCastRegex();

    [GeneratedRegex(@"^You have become better at Feign Death! \((?<n>\d+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex FeignUpRegex();

    [GeneratedRegex(@"^(?<who>[A-Za-z`' ]+?) has offered you (?<n>\d+) (?<coin>platinum|gold|silver|copper)\.$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OfferedRegex();

    [GeneratedRegex(@"^You offered (?<n>\d+) (?<coin>platinum|gold|silver|copper) to (?<who>[A-Za-z`' ]+?)\.$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OfferRegex();

    [GeneratedRegex(@"^You complete the trade with (?<who>[A-Za-z`' ]+?)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex TradeRegex();

    [GeneratedRegex(@"^You receive (?<amount>.+?) from the corpse(?: \(with a bonus\))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex CorpseCoinRegex();

    [GeneratedRegex(@"^You receive (?<amount>.+?) as your split(?: \(with a bonus\))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex SplitCoinRegex();

    [GeneratedRegex(@"(?<n>\d+) (?<coin>platinum|gold|silver|copper)", RegexOptions.CultureInvariant)]
    private static partial Regex CoinRegex();

    /// <inheritdoc/>
    public long ReadUpTo(string path)
    {
        lock (_gate)
        {
            return _file.Logs.GetValueOrDefault(path);
        }
    }

    /// <inheritdoc/>
    public void CutFront(string path, long bytes)
    {
        lock (_gate)
        {
            if (_file.Logs.TryGetValue(path, out long offset))
            {
                _file.Logs[path] = Math.Max(0, offset - bytes);
            }

            Save();
        }
    }

    /// <summary>Reads what is new in each log (its path, character and server).</summary>
    public void Scan(IEnumerable<(string Path, string Character, string Server)> logs)
    {
        foreach ((string path, string character, string server) in logs)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(character) || !File.Exists(path))
            {
                continue;
            }

            using IDisposable reading = LogCutGate.Read(path);
            long offset;
            lock (_gate)
            {
                offset = _file.Logs.GetValueOrDefault(path);
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                if (offset > stream.Length)
                {
                    offset = 0; // the log was cut or replaced
                }

                long next = Read(stream, offset, character, server);
                lock (_gate)
                {
                    _file.Logs[path] = next;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // read again next time
            }
        }

        lock (_gate)
        {
            Save();
        }
    }

    /// <summary>Reads lines (with their timestamps) of one character's log, as <see cref="Scan"/> does; for tests.</summary>
    public void ReadLines(string character, string server, IEnumerable<string> lines)
    {
        var reading = new Reading();
        foreach (string line in lines)
        {
            Observe(reading, character, server, line.AsSpan().TrimEnd('\r'));
        }
    }

    private long Read(Stream stream, long offset, string character, string server)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        byte[] buffer = new byte[ChunkSize];
        int carried = 0;
        var reading = new Reading();
        while (true)
        {
            int read = stream.Read(buffer, carried, buffer.Length - carried);
            if (read <= 0)
            {
                break;
            }

            int length = carried + read;
            int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', length - 1);
            if (lastNewline < 0)
            {
                if (length == buffer.Length)
                {
                    offset += length; // a line longer than the buffer: skip it
                    carried = 0;
                    continue;
                }

                break;
            }

            string text = Encoding.UTF8.GetString(buffer, 0, lastNewline + 1);
            foreach (string raw in text.Split('\n'))
            {
                Observe(reading, character, server, raw.AsSpan().TrimEnd('\r'));
            }

            offset += lastNewline + 1;
            carried = length - (lastNewline + 1);
            Array.Copy(buffer, lastNewline + 1, buffer, 0, carried);
        }

        return offset;
    }

    private void Observe(Reading reading, string character, string server, ReadOnlySpan<char> line)
    {
        if (line.Length <= LogLineFormat.MessageOffset)
        {
            return;
        }

        ReadOnlySpan<char> m = line[LogLineFormat.MessageOffset..];
        char first = m[0];
        if (reading.GateBegan is not null && first is 'Y' or 'L')
        {
            if (m.StartsWith("Your gate is too unstable", StringComparison.Ordinal))
            {
                GateResult(reading, character, server, line, collapsed: true);
                return;
            }

            if (m.StartsWith("LOADING, PLEASE WAIT", StringComparison.Ordinal) || m.StartsWith("You have entered ", StringComparison.Ordinal))
            {
                GateResult(reading, character, server, line, collapsed: false);
                return;
            }

            if (m.StartsWith("Your spell fizzles", StringComparison.Ordinal) || m.StartsWith("Your spell is interrupted", StringComparison.Ordinal)
                || m.StartsWith("Your Gate", StringComparison.Ordinal))
            {
                reading.GateBegan = null;
                return;
            }
        }

        if (reading.FeignCast is { } cast && first == 'Y'
            && (m.StartsWith("Your spell fizzles", StringComparison.Ordinal) || m.StartsWith("Your spell is interrupted", StringComparison.Ordinal)))
        {
            reading.FeignCast = null;
            if (Stamp(line) is { } at && at - cast <= FeignWait)
            {
                Change(character, server, cast, FeignCaster, t => t.SpellFeigns = Math.Max(0, t.SpellFeigns - 1)); // it never landed
            }

            return;
        }

        if (first == 'Y')
        {
            if (m.StartsWith("You begin casting ", StringComparison.Ordinal))
            {
                if (m.Contains("Gate", StringComparison.Ordinal) && GateCastRegex().IsMatch(m))
                {
                    reading.GateBegan = Stamp(line);
                }
                else if (FeignCastRegex().IsMatch(m) && Stamp(line) is { } began)
                {
                    reading.FeignCast = began;
                    Change(character, server, began, FeignCaster, t => t.SpellFeigns++);
                }

                return;
            }

            if (m.StartsWith("You have become better at Feign Death", StringComparison.Ordinal))
            {
                if (FeignUpRegex().Match(m.ToString()) is { Success: true } up
                    && int.TryParse(up.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int skill))
                {
                    Change(character, server, Stamp(line), Monk, t =>
                    {
                        t.FeignSkill = skill;
                        t.FeignSkillUps[Bracket(skill)] = t.FeignSkillUps.GetValueOrDefault(Bracket(skill)) + 1;
                    });
                }

                return;
            }

            if (m.StartsWith("You receive ", StringComparison.Ordinal))
            {
                string text = m.ToString();
                if (CorpseCoinRegex().Match(text) is { Success: true } corpse)
                {
                    AddDaily(character, server, line, CoinSource.Corpse, Copper(corpse.Groups["amount"].Value));
                }
                else if (SplitCoinRegex().Match(text) is { Success: true } split)
                {
                    AddDaily(character, server, line, CoinSource.Split, Copper(split.Groups["amount"].Value));
                }

                return;
            }

            if (m.StartsWith("You offered ", StringComparison.Ordinal))
            {
                if (OfferRegex().Match(m.ToString()) is { Success: true } offer)
                {
                    string who = offer.Groups["who"].Value;
                    reading.Giving[who] = reading.Giving.GetValueOrDefault(who) + Copper(offer.Groups["n"].Value + " " + offer.Groups["coin"].Value.ToLowerInvariant());
                }

                return;
            }

            if (m.StartsWith("You complete the trade with ", StringComparison.Ordinal))
            {
                if (TradeRegex().Match(m.ToString()) is { Success: true } trade && Stamp(line) is { } time)
                {
                    string who = trade.Groups["who"].Value;
                    long got = reading.Offered.GetValueOrDefault(who), gave = reading.Giving.GetValueOrDefault(who);
                    lock (_gate)
                    {
                        if (got > 0)
                        {
                            _file.Coin.Add(new SavedCoin { T = time, C = character, S = server, K = CoinSource.Trade, P = got, W = who });
                        }

                        if (gave > 0)
                        {
                            _file.Coin.Add(new SavedCoin { T = time, C = character, S = server, K = CoinSource.Trade, P = -gave, W = who });
                        }
                    }

                    if (got > 0 || gave > 0)
                    {
                        Interlocked.Increment(ref _version);
                    }
                }

                reading.Offered.Clear();
                reading.Giving.Clear();
                return;
            }

            if (m.StartsWith("You have cancelled the trade", StringComparison.Ordinal))
            {
                reading.Offered.Clear();
                reading.Giving.Clear();
            }

            return;
        }

        if (m.EndsWith(" has fallen to the ground.", StringComparison.Ordinal))
        {
            if (m.Length == character.Length + " has fallen to the ground.".Length && m.StartsWith(character, StringComparison.OrdinalIgnoreCase))
            {
                DateTime? at = Stamp(line);
                if (reading.FeignCast is { } spell && at is { } when && when - spell <= FeignWait)
                {
                    reading.FeignCast = null;
                    Change(character, server, spell, FeignCaster, t => t.SpellFeignFails++);
                }
                else
                {
                    Change(character, server, at, Monk, t => t.FeignFails[Bracket(t.FeignSkill)] = t.FeignFails.GetValueOrDefault(Bracket(t.FeignSkill)) + 1);
                }
            }

            return;
        }

        if (m.Contains(" has offered you ", StringComparison.Ordinal))
        {
            if (OfferedRegex().Match(m.ToString()) is { Success: true } offered)
            {
                string who = offered.Groups["who"].Value;
                reading.Offered[who] = reading.Offered.GetValueOrDefault(who) + Copper(offered.Groups["n"].Value + " " + offered.Groups["coin"].Value.ToLowerInvariant());
            }

            return;
        }

        if (m.EndsWith(" has cancelled the trade.", StringComparison.Ordinal))
        {
            reading.Offered.Clear();
            reading.Giving.Clear();
        }
    }

    private void GateResult(Reading reading, string character, string server, ReadOnlySpan<char> line, bool collapsed)
    {
        DateTime? began = reading.GateBegan;
        reading.GateBegan = null;
        if (began is null || Stamp(line) is not { } now || now - began.Value > GateWait)
        {
            return;
        }

        Change(character, server, began, t =>
        {
            t.Gated++;
            if (collapsed)
            {
                t.Collapsed++;
            }
        });
    }

    private static int Bracket(int skill) => skill <= 0 ? 0 : (skill - 1) / 10 * 10 + 1;

    private static DateTime? Stamp(ReadOnlySpan<char> line) => LogLineFormat.TryParseTimestamp(line, out DateTime t) ? t : null;

    /// <summary>"5 platinum, 3 gold and 2 copper" in copper.</summary>
    public static long Copper(string amount)
    {
        long copper = 0;
        foreach (Match coin in CoinRegex().Matches(amount))
        {
            if (long.TryParse(coin.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long n))
            {
                copper += n * coin.Groups["coin"].Value switch
                {
                    "platinum" => 1000L,
                    "gold" => 100L,
                    "silver" => 10L,
                    _ => 1L,
                };
            }
        }

        return copper;
    }

    private void AddDaily(string character, string server, ReadOnlySpan<char> line, CoinSource source, long copper)
    {
        if (copper <= 0 || Stamp(line) is not { } time)
        {
            return;
        }

        DateTime day = time.Date;
        lock (_gate)
        {
            SavedCoin? same = null;
            for (int i = _file.Coin.Count - 1; i >= 0 && i >= _file.Coin.Count - 40; i--)
            {
                SavedCoin c = _file.Coin[i];
                if (c.K == source && c.T == day && c.C.Equals(character, StringComparison.OrdinalIgnoreCase) && c.S.Equals(server, StringComparison.OrdinalIgnoreCase))
                {
                    same = c;
                    break;
                }
            }

            if (same is null)
            {
                _file.Coin.Add(new SavedCoin { T = day, C = character, S = server, K = source, P = copper });
            }
            else
            {
                same.P += copper;
            }
        }

        Interlocked.Increment(ref _version);
    }

    // The Feign Death ability is the monk's: without a Feign Death spell the character was a monk, whatever persona the log says.
    private static string Monk(string persona) => "Monk";

    // The Feign Death spells are the necromancer's and the shadow knight's: any other persona is taken to be a necromancer.
    private static string FeignCaster(string persona) =>
        persona.Equals("Shadow Knight", StringComparison.OrdinalIgnoreCase) || persona.Equals("Necromancer", StringComparison.OrdinalIgnoreCase)
            ? persona
            : "Necromancer";

    private void Change(string character, string server, DateTime? localTime, Action<Tally> change) =>
        Change(character, server, localTime, p => p, change);

    private void Change(string character, string server, DateTime? localTime, Func<string, string> pick, Action<Tally> change)
    {
        string persona = pick(localTime is { } t0 && _personaAt is { } personaAt
            ? personaAt(character, server, DateTime.SpecifyKind(t0, DateTimeKind.Local).ToUniversalTime()) ?? string.Empty
            : string.Empty);
        string key = Key(character, server, persona);
        lock (_gate)
        {
            if (!_file.Tallies.TryGetValue(key, out Tally? t))
            {
                t = new Tally();
                _file.Tallies[key] = t;
            }

            change(t);
        }

        Interlocked.Increment(ref _version);
    }

    private static string Key(string character, string server, string persona) => (character + "|" + server + "|" + persona).ToLowerInvariant();

    // The tallies of one character (every persona) as (persona, tally); call under the gate.
    private IEnumerable<(string Persona, Tally Tally)> Of(string character, string server)
    {
        string prefix = (character + "|" + server + "|").ToLowerInvariant();
        return _file.Tallies.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(kv => (kv.Key[prefix.Length..], kv.Value));
    }

    /// <summary>
    /// A character's completed Gate casts (collapses included) and collapses: of one persona ("Cleric", matched without case), or of
    /// every persona when <paramref name="persona"/> is null.
    /// </summary>
    public (int Completed, int Collapsed) Gate(string character, string server, string? persona = null)
    {
        lock (_gate)
        {
            var on = Of(character, server).Where(p => persona is null || p.Persona.Equals(persona, StringComparison.OrdinalIgnoreCase)).ToList();
            return (on.Sum(p => p.Tally.Gated), on.Sum(p => p.Tally.Collapsed));
        }
    }

    /// <summary>All characters' completed Gate casts and collapses on a server.</summary>
    public (int Completed, int Collapsed) GateOnServer(string server)
    {
        string s = server.ToLowerInvariant();
        lock (_gate)
        {
            var on = _file.Tallies.Where(kv => kv.Key.Split('|') is { Length: 3 } parts && parts[1] == s).Select(kv => kv.Value).ToList();
            return (on.Sum(t => t.Gated), on.Sum(t => t.Collapsed));
        }
    }

    /// <summary>The servers any Gate cast was seen on.</summary>
    public IReadOnlyList<string> GateServers()
    {
        lock (_gate)
        {
            return _file.Tallies.Where(kv => kv.Value.Gated > 0).Select(kv => kv.Key.Split('|')).Where(p => p.Length == 3 && p[1].Length > 0)
                .Select(p => p[1]).Distinct().ToList();
        }
    }

    /// <summary>
    /// A character's Feign Death failures: the spell version, then by 10 points of skill (lowest first; "skill not known" first), of one
    /// persona or (with null) of every persona, persona by persona.
    /// </summary>
    public IReadOnlyList<FeignBracket> Feign(string character, string server, string? persona = null)
    {
        lock (_gate)
        {
            var rows = new List<FeignBracket>();
            foreach ((string p, Tally t) in Of(character, server).Where(p => persona is null || p.Persona.Equals(persona, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(p => p.Persona, StringComparer.OrdinalIgnoreCase))
            {
                string name = p.Length > 0 ? char.ToUpperInvariant(p[0]) + p[1..] : string.Empty;
                if (t.SpellFeigns > 0 || t.SpellFeignFails > 0)
                {
                    rows.Add(new FeignBracket(FeignBracket.Spell, t.SpellFeignFails, 0, name, t.SpellFeigns));
                }

                rows.AddRange(t.FeignFails.Keys.Concat(t.FeignSkillUps.Keys).Distinct().OrderBy(b => b)
                    .Select(b => new FeignBracket(b, t.FeignFails.GetValueOrDefault(b), t.FeignSkillUps.GetValueOrDefault(b), name)));
            }

            return rows;
        }
    }

    /// <summary>Every coin entry (trades one by one, corpse loot and splits per day).</summary>
    public IReadOnlyList<CoinEntry> Coin()
    {
        lock (_gate)
        {
            return _file.Coin.Select(c => new CoinEntry(c.T, c.C, c.S, c.K, c.P, c.W)).ToList();
        }
    }

    private void Load()
    {
        _file = new SavedFile { Format = 3 };
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            SavedFile? file = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(_path));
            if (file is not null && file.Format == 3)
            {
                _file = new SavedFile
                {
                    Format = 3,
                    Logs = new Dictionary<string, long>(file.Logs ?? new(), StringComparer.OrdinalIgnoreCase),
                    Tallies = new Dictionary<string, Tally>(file.Tallies ?? new(), StringComparer.OrdinalIgnoreCase),
                    Coin = file.Coin ?? new(),
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // start over: every log is read again
        }

        Interlocked.Increment(ref _version);
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_file));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // kept in memory; saved next time
        }
    }
}
