using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.PlatRates;

/// <summary>A zone's plat per hour: hunting hours, coin and the value of loot later sold to merchants (copper), and the rate.</summary>
public sealed record PlatZoneRate(string Zone, double Hours, long CoinCopper, long LootCopper)
{
    public long TotalCopper => CoinCopper + LootCopper;

    /// <summary>Plat per hour (0 with no hunting time).</summary>
    public double PlatPerHour => Hours > 0 ? TotalCopper / 1000.0 / Hours : 0;
}

/// <summary>
/// Plat per hour by zone, read from the logs, outside raids only. Hunting time is the time between kills, coin and loot on one zone visit
/// (plus <see cref="FirstKill"/> for each stretch), with gaps over <see cref="IdleGap"/> left out. Coin from a group split counts for the whole kill: the split times the known group
/// size. Loot counts at the price a merchant pays for one of that item on the same server: the merchant's quote ("I'll give you … for
/// the …" or "… per …") when there is one, else the median of its sales, each divided by how many the character had looted since its last
/// sale of it (a stack is sold whole). Loot never sold to a merchant adds nothing. Thread-safe.
/// </summary>
public sealed partial class PlatRateStore : ILogPositions
{
    private const int ChunkSize = 4 << 20;

    /// <summary>A gap this long between kills, coin or loot is idle time, not hunting.</summary>
    public static readonly TimeSpan IdleGap = TimeSpan.FromMinutes(10);

    /// <summary>A split counts as loot only this close to a kill line; others are money shared with /split.</summary>
    public static readonly TimeSpan SplitKillWindow = TimeSpan.FromSeconds(1);

    /// <summary>Each stretch of hunting gets this much on top of first-to-last, for the first kill's own time.</summary>
    public static readonly TimeSpan FirstKill = TimeSpan.FromMinutes(1);

    /// <summary>Raid experience this recent means the character is raiding.</summary>
    public static readonly TimeSpan RaidXpWindow = TimeSpan.FromMinutes(15);

    /// <summary>Zones with less hunting than this are left out of the list.</summary>
    public static readonly TimeSpan MinListed = TimeSpan.FromMinutes(30);

    /// <summary>Only a day's hunting in a zone at least this long is shared as a potential rate.</summary>
    public static readonly TimeSpan MinShared = TimeSpan.FromMinutes(30);

    private sealed class Bucket
    {
        public string C { get; set; } = string.Empty;
        public string S { get; set; } = string.Empty;
        public string Z { get; set; } = string.Empty;
        public string D { get; set; } = string.Empty;
        public double Sec { get; set; }
        public long Coin { get; set; }
        public Dictionary<string, int> Loot { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where one log's reading is, carried into the next read of it.</summary>
    private sealed class LogState
    {
        public long Offset { get; set; }
        public string? Zone { get; set; }
        public DateTime? Start { get; set; }
        public DateTime? Last { get; set; }
        public DateTime? RaidXp { get; set; }
        public List<PartyState> Party { get; set; } = new();

        /// <summary>How many of each item were looted since the character last sold it.</summary>
        public Dictionary<string, int> Held { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class SavedFile
    {
        /// <summary>3: prices are kept per server ("server|item"), as each sale's price of one, plus quotes.</summary>
        public int Format { get; set; } = CurrentFormat;
        public Dictionary<string, LogState> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Bucket> Buckets { get; set; } = new();
        public Dictionary<string, List<long>> Sales { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> Quotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private const int CurrentFormat = 4;

    private readonly object _gate = new();
    private string? _path;
    private SavedFile _file = new();
    private readonly Dictionary<string, Bucket> _index = new(StringComparer.OrdinalIgnoreCase);
    private long _version;

    public PlatRateStore(string? path = null)
    {
        _path = path;
        Load();
    }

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

    [GeneratedRegex(@"^You receive (?<amount>.+?) from the corpse(?: \(with a bonus\))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex CorpseCoinRegex();

    [GeneratedRegex(@"^You receive (?<amount>.+?) as your split(?: \(with a bonus\))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex SplitCoinRegex();

    [GeneratedRegex(@"^You receive (?<amount>.+?) from .+? for the (?<item>.+?)\(s\)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex SaleRegex();

    [GeneratedRegex(@"^.+? told you, 'I'll give you (?<amount>.+?) (?:for the|per) (?<item>.+?)\.?'$", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteRegex();

    [GeneratedRegex(@"^--You have looted (?:\(via [^)]*\) )?(?:(?<n>\d+)|an?|the) (?<item>.+?) from .+?'s corpse\.--$", RegexOptions.CultureInvariant)]
    private static partial Regex LootRegex();

    [GeneratedRegex(@"(?<n>\d+) (?<coin>platinum|gold|silver|copper)", RegexOptions.CultureInvariant)]
    private static partial Regex CoinRegex();

    /// <summary>Copper in "1 platinum, 2 gold, 3 silver and 4 copper" (0 when there is none).</summary>
    public static long Copper(string text)
    {
        long total = 0;
        foreach (Match m in CoinRegex().Matches(text))
        {
            if (!long.TryParse(m.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long n))
            {
                continue;
            }

            total += m.Groups["coin"].Value switch
            {
                "platinum" => n * 1000,
                "gold" => n * 100,
                "silver" => n * 10,
                _ => n,
            };
        }

        return total;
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
            LogState state;
            lock (_gate)
            {
                state = _file.Logs.GetValueOrDefault(path) ?? new LogState();
            }

            Maps.ZoneVisits.Shared.Read(path);
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                if (state.Offset > stream.Length)
                {
                    state = new LogState(); // the log was cut or replaced
                }

                var reader = new Reader(this, character, server, state);
                state.Offset = reader.Read(stream, state.Offset);
                reader.Keep();
                lock (_gate)
                {
                    _file.Logs[path] = state;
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

    /// <inheritdoc/>
    public long ReadUpTo(string path)
    {
        lock (_gate)
        {
            return _file.Logs.GetValueOrDefault(path)?.Offset ?? 0;
        }
    }

    /// <inheritdoc/>
    public void CutFront(string path, long bytes)
    {
        lock (_gate)
        {
            if (_file.Logs.TryGetValue(path, out LogState? state))
            {
                state.Offset = Math.Max(0, state.Offset - bytes);
            }

            Save();
        }
    }

    /// <summary>Reads lines (with their timestamps) of one character's log and ends its open stretch; for tests.</summary>
    public void ReadLines(string character, string server, IEnumerable<string> lines)
    {
        var reader = new Reader(this, character, server, new LogState());
        foreach (string line in lines)
        {
            reader.Line(line.AsSpan().TrimEnd('\r'));
        }

        reader.Close();
    }

    /// <summary>Plat per hour by zone, best first: one character (or all with null), on one server (or all with null), from a day on.</summary>
    public IReadOnlyList<PlatZoneRate> Rates(string? character, string? server, DateOnly? from, bool listedOnly = true)
    {
        string since = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        lock (_gate)
        {
            return _file.Buckets
                .Where(b => (character is null || b.C.Equals(character, StringComparison.OrdinalIgnoreCase))
                            && (server is null || b.S.Equals(server, StringComparison.OrdinalIgnoreCase))
                            && string.CompareOrdinal(b.D, since) >= 0)
                .GroupBy(b => b.Z, StringComparer.OrdinalIgnoreCase)
                .Select(g => new PlatZoneRate(g.Key, g.Sum(b => b.Sec) / 3600.0, g.Sum(b => b.Coin), g.Sum(LootValue)))
                .Where(r => !listedOnly || r.Hours >= MinListed.TotalHours)
                .OrderByDescending(r => r.PlatPerHour)
                .ThenBy(r => r.Zone, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// The best rate each zone reached on a server in one character's day of hunting there (at least <see cref="MinShared"/>): what is
    /// shared. No names.
    /// </summary>
    public IReadOnlyList<PlatZoneRate> BestDays(string server)
    {
        lock (_gate)
        {
            return _file.Buckets
                .Where(b => b.S.Equals(server, StringComparison.OrdinalIgnoreCase) && b.Sec >= MinShared.TotalSeconds)
                .Select(b => new PlatZoneRate(b.Z, b.Sec / 3600.0, b.Coin, LootValue(b)))
                .GroupBy(r => r.Zone, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(r => r.PlatPerHour)!)
                .OrderBy(r => r.Zone, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Servers with hunting in them.</summary>
    public IReadOnlyList<string> Servers()
    {
        lock (_gate)
        {
            return _file.Buckets.Select(b => b.S).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>The price a merchant on a server pays for one of an item (copper), or null when none was ever sold there.</summary>
    public long? Price(string server, string item)
    {
        lock (_gate)
        {
            return PriceLocked(server, item);
        }
    }

    /// <summary>
    /// What merchants pay for one of an item (copper): on <paramref name="server"/> when it was sold there, otherwise the median over every
    /// server it was sold on; null when it was never sold.
    /// </summary>
    public long? SellPrice(string? server, string item)
    {
        lock (_gate)
        {
            if (server is not null && PriceLocked(server, item) is long here)
            {
                return here;
            }

            var prices = _file.Sales.Keys.Concat(_file.Quotes.Keys)
                .Select(k => k.Split('|', 2))
                .Where(k => k.Length == 2 && k[1].Equals(item, StringComparison.OrdinalIgnoreCase))
                .Select(k => k[0]).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(sv => PriceLocked(sv, item)).OfType<long>().Order().ToList();
            if (prices.Count == 0)
            {
                return null;
            }

            int mid = prices.Count / 2;
            return prices.Count % 2 == 1 ? prices[mid] : (prices[mid - 1] + prices[mid]) / 2;
        }
    }

    /// <summary>
    /// Every item's <see cref="SellPrice"/> at once (item name, any case → copper), for pricing a whole table: one pass over the prices
    /// instead of one per item.
    /// </summary>
    public IReadOnlyDictionary<string, long> SellPrices(string? server)
    {
        lock (_gate)
        {
            var servers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in _file.Sales.Keys.Concat(_file.Quotes.Keys))
            {
                string[] k = key.Split('|', 2);
                if (k.Length != 2)
                {
                    continue;
                }

                if (!servers.TryGetValue(k[1], out HashSet<string>? on))
                {
                    servers[k[1]] = on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                on.Add(k[0]);
            }

            var result = new Dictionary<string, long>(servers.Count, StringComparer.OrdinalIgnoreCase);
            foreach ((string item, HashSet<string> on) in servers)
            {
                if (server is not null && PriceLocked(server, item) is long here)
                {
                    result[item] = here;
                    continue;
                }

                List<long> prices = on.Select(sv => PriceLocked(sv, item)).OfType<long>().Order().ToList();
                if (prices.Count > 0)
                {
                    int mid = prices.Count / 2;
                    result[item] = prices.Count % 2 == 1 ? prices[mid] : (prices[mid - 1] + prices[mid]) / 2;
                }
            }

            return result;
        }
    }

    private static string PriceKey(string server, string item) => server.ToLowerInvariant() + "|" + item;

    private long? PriceLocked(string server, string item)
    {
        string key = PriceKey(server, item);
        if (_file.Quotes.TryGetValue(key, out long quote))
        {
            return quote;
        }

        if (!_file.Sales.TryGetValue(key, out List<long>? sales) || sales.Count == 0)
        {
            return null;
        }

        var sorted = sales.Order().ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private long LootValue(Bucket b) => b.Loot.Sum(kv => (PriceLocked(b.S, kv.Key) ?? 0) * kv.Value);

    private Bucket BucketFor(string character, string server, string zone, DateTime time)
    {
        string day = time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        zone = Maps.ZoneVisits.NameAt(zone, time, character, server);
        string key = string.Join('|', character, server, zone, day);
        if (!_index.TryGetValue(key, out Bucket? b))
        {
            b = new Bucket { C = character, S = server, Z = zone, D = day };
            _index[key] = b;
            _file.Buckets.Add(b);
        }

        return b;
    }

    /// <summary>Once every log's visits are known: days in the newer version of a zone get its name.</summary>
    public int SplitZones()
    {
        int moved = 0;
        lock (_gate)
        {
            foreach (Bucket b in _file.Buckets)
            {
                if (Maps.ZoneVersions.Find(b.Z) is not null && DateTime.TryParseExact(b.D, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)
                    && Maps.ZoneVisits.Shared.NameOnDay(b.Z, day, b.C, b.S) is { } zone && zone != b.Z)
                {
                    _index.Remove(string.Join('|', b.C, b.S, b.Z, b.D));
                    b.Z = zone;
                    _index[string.Join('|', b.C, b.S, b.Z, b.D)] = b;
                    moved++;
                }
            }

            if (moved > 0)
            {
                Changed();
                Save();
            }
        }

        return moved;
    }

    private void Changed() => Interlocked.Increment(ref _version);

    /// <summary>Reads one log, line by line.</summary>
    private sealed class Reader
    {
        private readonly PlatRateStore _store;
        private readonly string _character;
        private readonly string _server;
        private readonly LogState _state;
        private readonly PartyTracker _party = new();
        private DateTime? _killAt;      // the last kill line (any killer)
        private DateTime? _sharedAt;    // the last "… shares money with the group." line
        private (DateTime Time, long Copper)? _pendingSplit; // a split read before its kill line

        public Reader(PlatRateStore store, string character, string server, LogState state)
        {
            _store = store;
            _character = character;
            _server = server;
            _state = state;
            _party.Load(state.Party);
        }

        /// <summary>Keeps the reading's place (zone, open stretch, group) for the next read.</summary>
        public void Keep() => _state.Party = _party.Save().Where(p => p.Owner.Equals(_character, StringComparison.OrdinalIgnoreCase)).ToList();

        public long Read(Stream stream, long offset)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            byte[] buffer = new byte[ChunkSize];
            int carried = 0;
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
                    Line(raw.AsSpan().TrimEnd('\r'));
                }

                offset += lastNewline + 1;
                carried = length - (lastNewline + 1);
                Array.Copy(buffer, lastNewline + 1, buffer, 0, carried);
            }

            return offset;
        }

        public void Line(ReadOnlySpan<char> line)
        {
            if (line.Length <= LogLineFormat.MessageOffset || !LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                return;
            }

            ReadOnlySpan<char> m = line[LogLineFormat.MessageOffset..];
            if (Parsing.DeathLines.IsEmote(m))
            {
                return;
            }

            _party.Observe(_character, m, time);
            if (_pendingSplit is { } pending && time - pending.Time > SplitKillWindow)
            {
                _pendingSplit = null; // no kill came: a manual /split, not loot
            }

            if (m.EndsWith(" shares money with the group.", StringComparison.Ordinal))
            {
                _sharedAt = time;
                return;
            }

            if (m.Contains(" was slain by ", StringComparison.Ordinal))
            {
                Killed(time);
            }

            char first = m[0];
            if (first == 'Y')
            {
                if (m.StartsWith("You have entered ", StringComparison.Ordinal))
                {
                    if (ZoneTracker.ParseZone(m) is { } zone && !zone.Equals(_state.Zone, StringComparison.OrdinalIgnoreCase))
                    {
                        Close();
                        _state.Zone = zone;
                    }

                    return;
                }

                if (m.StartsWith("You gained raid experience", StringComparison.Ordinal))
                {
                    _state.RaidXp = time;
                    Close();
                    return;
                }

                if (m.StartsWith("You gain experience", StringComparison.Ordinal) || m.StartsWith("You gain party experience", StringComparison.Ordinal)
                    || m.StartsWith("You have slain ", StringComparison.Ordinal))
                {
                    Hunt(time);
                    Killed(time);
                    return;
                }

                if (m.StartsWith("You receive ", StringComparison.Ordinal))
                {
                    Receive(m.ToString(), time);
                }

                return;
            }

            if (first == '-' && m.StartsWith("--You have looted ", StringComparison.Ordinal) && LootRegex().Match(m.ToString()) is { Success: true } loot)
            {
                int n = loot.Groups["n"].Success && int.TryParse(loot.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : 1;
                string item = loot.Groups["item"].Value;
                _state.Held[item] = _state.Held.GetValueOrDefault(item) + n;
                if (Hunt(time) is { } b)
                {
                    lock (_store._gate)
                    {
                        b.Loot[item] = b.Loot.GetValueOrDefault(item) + n;
                    }

                    _store.Changed();
                }

                return;
            }

            if (m.Contains(" told you, 'I'll give you ", StringComparison.Ordinal) && QuoteRegex().Match(m.ToString()) is { Success: true } quote)
            {
                long each = Copper(quote.Groups["amount"].Value);
                if (each > 0)
                {
                    lock (_store._gate)
                    {
                        _store._file.Quotes[PriceKey(_server, quote.Groups["item"].Value.Trim())] = each;
                    }

                    _store.Changed();
                }
            }
        }

        private void Receive(string text, DateTime time)
        {
            if (CorpseCoinRegex().Match(text) is { Success: true } corpse)
            {
                AddCoin(time, Copper(corpse.Groups["amount"].Value));
                return;
            }

            if (SplitCoinRegex().Match(text) is { Success: true } split)
            {
                // Only a kill's auto-split is loot; money someone (or you) shared with /split has no kill next to it.
                if (_sharedAt is { } shared && time - shared <= SplitKillWindow)
                {
                    return;
                }

                long copper = Copper(split.Groups["amount"].Value) * GroupSize();
                if (_killAt is { } kill && time - kill <= SplitKillWindow && time >= kill)
                {
                    AddCoin(time, copper);
                }
                else
                {
                    _pendingSplit = (time, copper); // the game can write the split before the kill line
                }

                return;
            }

            if (SaleRegex().Match(text) is { Success: true } sale)
            {
                long paid = Copper(sale.Groups["amount"].Value);
                string item = sale.Groups["item"].Value.Trim();
                if (paid <= 0 || item.Length == 0)
                {
                    return;
                }

                int count = Math.Max(1, _state.Held.GetValueOrDefault(item));
                _state.Held.Remove(item);
                lock (_store._gate)
                {
                    string key = PriceKey(_server, item);
                    if (!_store._file.Sales.TryGetValue(key, out List<long>? sales))
                    {
                        sales = new List<long>();
                        _store._file.Sales[key] = sales;
                    }

                    sales.Add((long)Math.Round((double)paid / count));
                }

                _store.Changed();
            }
        }

        private void Killed(DateTime time)
        {
            _killAt = time;
            if (_pendingSplit is { } pending && time - pending.Time <= SplitKillWindow && time >= pending.Time)
            {
                _pendingSplit = null;
                AddCoin(pending.Time, pending.Copper);
            }
        }

        private void AddCoin(DateTime time, long copper)
        {
            if (copper <= 0 || Hunt(time) is not { } b)
            {
                return;
            }

            lock (_store._gate)
            {
                b.Coin += copper;
            }

            _store.Changed();
        }

        /// <summary>You and the group members known at the time (EQ splits coin evenly among them).</summary>
        private int GroupSize()
        {
            PartyState? me = _party.Save().FirstOrDefault(p => p.Owner.Equals(_character, StringComparison.OrdinalIgnoreCase));
            return me is { InGroup: true } ? 1 + me.Group.Count(n => !n.Equals(_character, StringComparison.OrdinalIgnoreCase)) : 1;
        }

        private bool Raiding(DateTime time)
        {
            if (_state.RaidXp is { } xp && time - xp <= RaidXpWindow)
            {
                return true;
            }

            PartyState? me = _party.Save().FirstOrDefault(p => p.Owner.Equals(_character, StringComparison.OrdinalIgnoreCase));
            return me is { InRaid: true } && time - me.RaidSeen <= PartyTracker.RaidIdle;
        }

        /// <summary>A kill, coin or loot: hunting time, unless raiding or the zone isn't known. The bucket it counts in, or null.</summary>
        private Bucket? Hunt(DateTime time)
        {
            if (string.IsNullOrEmpty(_state.Zone) || Raiding(time))
            {
                Close();
                return null;
            }

            bool fresh = _state.Start is null || _state.Last is not { } last || time - last > IdleGap || time < last || time.Date != _state.Start.Value.Date;
            double add = fresh ? FirstKill.TotalSeconds : (time - _state.Last!.Value).TotalSeconds;
            if (fresh)
            {
                _state.Start = time;
            }

            _state.Last = time;
            lock (_store._gate)
            {
                Bucket b = _store.BucketFor(_character, _server, _state.Zone, time);
                b.Sec += add;
                _store.Changed();
                return b;
            }
        }

        /// <summary>Ends the open stretch of hunting (its time is already counted).</summary>
        public void Close()
        {
            _state.Start = null;
            _state.Last = null;
        }
    }

    private void Load()
    {
        _file = new SavedFile();
        _index.Clear();
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            _file = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(_path)) ?? new SavedFile();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _file = new SavedFile();
        }

        if (_file.Format < CurrentFormat)
        {
            _file = new SavedFile(); // older reads counted shared money (/split) as loot coin: read every log again
        }

        _file.Logs = new Dictionary<string, LogState>(_file.Logs ?? new(), StringComparer.OrdinalIgnoreCase);
        _file.Sales = new Dictionary<string, List<long>>(_file.Sales ?? new(), StringComparer.OrdinalIgnoreCase);
        _file.Quotes = new Dictionary<string, long>(_file.Quotes ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (LogState log in _file.Logs.Values)
        {
            log.Held = new Dictionary<string, int>(log.Held ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        _file.Buckets ??= new();
        _file.Buckets.RemoveAll(b => Parsing.LogFileName.IsCopyOfServer(b.S)); // from a copied log, before 1.32.1
        foreach (Bucket b in _file.Buckets)
        {
            b.Loot = new Dictionary<string, int>(b.Loot ?? new(), StringComparer.OrdinalIgnoreCase);
            b.Z = Maps.ZoneNames.Clean(b.Z ?? string.Empty);
        }

        // A zone's two names on one day are one zone since 1.34.1.
        foreach (IGrouping<string, Bucket> same in _file.Buckets.GroupBy(b => string.Join('|', b.C, b.S, b.Z, b.D)).ToList())
        {
            Bucket kept = same.First();
            _index[same.Key] = kept;
            foreach (Bucket b in same.Skip(1))
            {
                kept.Sec += b.Sec;
                kept.Coin += b.Coin;
                foreach ((string item, int count) in b.Loot)
                {
                    kept.Loot[item] = kept.Loot.GetValueOrDefault(item) + count;
                }

                _file.Buckets.Remove(b);
            }
        }

        Changed();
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
            // saved next time
        }
    }
}
