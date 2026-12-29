using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.PlatRates;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Vendors;

/// <summary>A purchase from a merchant, from a log: the price is for one of the item (copper).</summary>
public sealed record VendorPurchase(string Server, string Item, string Vendor, string? Zone, long Copper, DateTime Time);

/// <summary>A merchant that sells an item: its zone, its median price of one (copper) and how many purchases that comes from.</summary>
public sealed record VendorPrice(string Vendor, string? Zone, long Copper, int Purchases);

/// <summary>
/// Merchant purchases read from the logs ("You purchased 1 Spell: Gate from Wellin Brookleap for 5 silver 3 copper."), with the zone the
/// character was in. Each log is read from where the last read stopped, so the first read of every log is the one-time scan and later
/// reads only take the new lines. Prices differ by faction and charisma, so they are kept per merchant. Thread-safe.
/// </summary>
public sealed partial class VendorPriceStore : ILogPositions
{
    private const int ChunkSize = 4 << 20;
    private const int MaxKept = 50_000;

    /// <summary>The scroll, song, tome and skill names merchants sell, around the name of what they teach.</summary>
    private static readonly string[] TeachPrefixes = { "Spell: ", "Song: ", "Skill: ", "Tome of " };

    [GeneratedRegex(@"^You purchased (?:(?<n>\d+) )?(?<item>.+?) from (?<vendor>.+?) for (?<price>(?: *\d+ (?:platinum|gold|silver|copper))+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex PurchaseRegex();

    // "Assa Leafwind told you, 'That'll be 5 silver 3 copper per Spell: Light Healing.'": the price shown when an item is clicked in the
    // merchant's window.
    [GeneratedRegex(@"^(?<vendor>.+?) told you, 'That'll be (?<price>(?: *\d+ (?:platinum|gold|silver|copper))+) per (?<item>.+?)\.'$", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteRegex();

    /// <summary>Clicking or buying the same item from the same merchant again within this long counts once.</summary>
    private static readonly TimeSpan SameLook = TimeSpan.FromMinutes(1);

    /// <summary>Goes up when the way logs are read changes, so every log is read again once (2: merchant window prices).</summary>
    private const int ReadFormat = 2;

    private sealed class LogState
    {
        public long Offset { get; set; }

        public string? Zone { get; set; }

        /// <summary>When each merchant|item was last counted in this log.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public Dictionary<string, DateTime> LastSeen { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class SavedBuy
    {
        public string S { get; set; } = string.Empty;
        public string I { get; set; } = string.Empty;
        public string V { get; set; } = string.Empty;
        public string? Z { get; set; }
        public long C { get; set; }
        public DateTime T { get; set; }
    }

    private sealed class SavedFile
    {
        public int Format { get; set; } = 1;

        /// <summary>True once every log has been read to the end at least once.</summary>
        public bool Scanned { get; set; }

        public Dictionary<string, LogState> Logs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SavedBuy> Buys { get; set; } = new();
    }

    private readonly object _gate = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private string? _path;
    private SavedFile _file = new();
    private long _version;

    public VendorPriceStore(string? path = null)
    {
        _path = path;
        Load();
    }

    /// <summary>Goes up whenever a purchase is added.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>True once the one-time read of the old logs has finished.</summary>
    public bool Scanned
    {
        get
        {
            lock (_gate)
            {
                return _file.Scanned;
            }
        }
    }

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            Load();
        }
    }

    /// <summary>The name of what an item teaches: "Spell: Gate", "Tome of Bellow" and "Skill: Razorarc" give "Gate", "Bellow" and "Razorarc".</summary>
    public static string TaughtName(string item)
    {
        string name = item.Trim();
        foreach (string prefix in TeachPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length)
            {
                return name[prefix.Length..].Trim();
            }
        }

        return name;
    }

    /// <summary>Reads a purchase line's message: the item, the merchant and the price of one (copper).</summary>
    public static bool TryParse(ReadOnlySpan<char> message, out string item, out string vendor, out long copperEach)
    {
        item = vendor = string.Empty;
        copperEach = 0;
        if (!message.StartsWith("You purchased ", StringComparison.Ordinal))
        {
            return false;
        }

        Match m = PurchaseRegex().Match(message.ToString());
        if (!m.Success)
        {
            return false;
        }

        int count = m.Groups["n"].Success && int.TryParse(m.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 1;
        long total = PlatRateStore.Copper(m.Groups["price"].Value);
        if (count <= 0 || total <= 0)
        {
            return false;
        }

        item = m.Groups["item"].Value.Trim();
        vendor = m.Groups["vendor"].Value.Trim();
        copperEach = (long)Math.Round((double)total / count);
        return item.Length > 0 && vendor.Length > 0 && copperEach > 0;
    }

    /// <summary>Reads a merchant window's price line: the item, the merchant and the price of one (copper).</summary>
    public static bool TryParseQuote(ReadOnlySpan<char> message, out string item, out string vendor, out long copperEach)
    {
        item = vendor = string.Empty;
        copperEach = 0;
        if (message.IndexOf(" told you, 'That'll be ", StringComparison.Ordinal) < 0)
        {
            return false;
        }

        Match m = QuoteRegex().Match(message.ToString());
        if (!m.Success)
        {
            return false;
        }

        item = m.Groups["item"].Value.Trim();
        vendor = m.Groups["vendor"].Value.Trim();
        copperEach = PlatRateStore.Copper(m.Groups["price"].Value);
        return item.Length > 0 && vendor.Length > 0 && copperEach > 0;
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

    /// <summary>Reads what is new in one log; <paramref name="pause"/> is called now and then (to wait out a fight). Returns the purchases added.</summary>
    public int ScanLog(string path, string server, Action? pause = null)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return 0;
        }

        using IDisposable reading = LogCutGate.Read(path);
        LogState state;
        lock (_gate)
        {
            state = _file.Logs.GetValueOrDefault(path) ?? new LogState();
        }

        var found = new List<VendorPurchase>();
        ZoneVisits.Shared.Read(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (state.Offset > stream.Length)
            {
                state = new LogState(); // the log was cut or replaced
            }

            stream.Seek(state.Offset, SeekOrigin.Begin);
            byte[] buffer = new byte[ChunkSize];
            int carried = 0;
            long offset = state.Offset;
            while (true)
            {
                pause?.Invoke();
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

                string text = Encoding.Latin1.GetString(buffer, 0, lastNewline + 1);
                int start = 0;
                while (start < text.Length)
                {
                    int end = text.IndexOf('\n', start);
                    if (end < 0)
                    {
                        end = text.Length;
                    }

                    Line(text.AsSpan(start, end - start).TrimEnd('\r'), server, state, found);
                    start = end + 1;
                }

                offset += lastNewline + 1;
                carried = length - (lastNewline + 1);
                Array.Copy(buffer, lastNewline + 1, buffer, 0, carried);
            }

            state.Offset = offset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0; // read again next time
        }

        lock (_gate)
        {
            _file.Logs[path] = state;
            int added = found.Count(Add);
            if (added > 0)
            {
                Interlocked.Increment(ref _version);
            }

            return added;
        }
    }

    private static void Line(ReadOnlySpan<char> line, string server, LogState state, List<VendorPurchase> found)
    {
        if (line.Length <= LogLineFormat.MessageOffset)
        {
            return;
        }

        ReadOnlySpan<char> m = line[LogLineFormat.MessageOffset..];
        if (m[0] != 'Y')
        {
            if (TryParseQuote(m, out string quoted, out string seller, out long price) && LogLineFormat.TryParseTimestamp(line, out DateTime at))
            {
                Found(new VendorPurchase(server.ToLowerInvariant(), quoted, seller, state.Zone, price, at), state, found);
            }

            return;
        }

        if (m.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            if (ZoneTracker.ParseZone(m) is { } zone)
            {
                state.Zone = zone;
            }

            return;
        }

        if (m.StartsWith("You purchased ", StringComparison.Ordinal) && TryParse(m, out string item, out string vendor, out long copper)
            && LogLineFormat.TryParseTimestamp(line, out DateTime time))
        {
            Found(new VendorPurchase(server.ToLowerInvariant(), item, vendor, state.Zone, copper, time), state, found);
        }
    }

    /// <summary>Keeps a price unless the same item was clicked or bought from the same merchant within <see cref="SameLook"/>.</summary>
    private static void Found(VendorPurchase p, LogState state, List<VendorPurchase> found)
    {
        p = p with { Zone = p.Zone is { } zone ? ZoneVisits.NameAt(zone, p.Time, null, p.Server) : null };
        string key = p.Vendor + "|" + p.Item;
        DateTime? last = state.LastSeen.TryGetValue(key, out DateTime t) ? t : null;
        state.LastSeen[key] = p.Time;
        if (last is { } previous && p.Time >= previous && p.Time - previous < SameLook)
        {
            return;
        }

        found.Add(p);
        if (state.LastSeen.Count > 2000)
        {
            state.LastSeen.Clear();
        }
    }

    /// <summary>Adds purchases (for tests and live lines); the same purchase twice counts once.</summary>
    public void Add(IEnumerable<VendorPurchase> purchases)
    {
        lock (_gate)
        {
            if (purchases.Count(Add) > 0)
            {
                Interlocked.Increment(ref _version);
            }
        }
    }

    private bool Add(VendorPurchase p)
    {
        if (!_seen.Add(Key(p.Server, p.Item, p.Vendor, p.Time)))
        {
            return false;
        }

        _file.Buys.Add(new SavedBuy { S = p.Server, I = p.Item, V = p.Vendor, Z = p.Zone, C = p.Copper, T = p.Time });
        return true;
    }

    /// <summary>Once every log's visits are known: prices from the newer version of a zone get its name.</summary>
    public int SplitZones()
    {
        int moved = 0;
        lock (_gate)
        {
            foreach (SavedBuy b in _file.Buys.Where(b => ZoneVersions.Find(b.Z) is not null))
            {
                string zone = ZoneVisits.NameAt(b.Z!, b.T, null, b.S);
                if (zone != b.Z)
                {
                    b.Z = zone;
                    moved++;
                }
            }

            if (moved > 0)
            {
                Interlocked.Increment(ref _version);
                Save();
            }
        }

        return moved;
    }

    private static string Key(string server, string item, string vendor, DateTime time) =>
        string.Join('|', server, item, vendor, time.ToString("s", CultureInfo.InvariantCulture));

    /// <summary>Marks the one-time read of the old logs done and saves.</summary>
    public void FinishScan()
    {
        lock (_gate)
        {
            _file.Scanned = true;
            Save();
        }
    }

    /// <summary>Saves what was read since the last save.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            Save();
        }
    }

    /// <summary>Every purchase read, oldest first (optionally on one server).</summary>
    public IReadOnlyList<VendorPurchase> Purchases(string? server = null)
    {
        lock (_gate)
        {
            return _file.Buys.Where(b => server is null || b.S.Equals(server, StringComparison.OrdinalIgnoreCase))
                .OrderBy(b => b.T)
                .Select(b => new VendorPurchase(b.S, b.I, b.V, b.Z, b.C, b.T))
                .ToList();
        }
    }

    /// <summary>
    /// The merchants known to sell what teaches <paramref name="name"/>, most purchases first: everyone's shared prices, plus merchants only
    /// this PC's logs know.
    /// </summary>
    public static IReadOnlyList<VendorPrice> PricesFor(string name, IEnumerable<VendorPurchase> mine, IEnumerable<SharedVendor> shared)
    {
        string wanted = name.Trim();
        var result = new Dictionary<string, VendorPrice>(StringComparer.OrdinalIgnoreCase);
        foreach (SharedVendor v in shared.Where(v => TaughtName(v.Item).Equals(wanted, StringComparison.OrdinalIgnoreCase)))
        {
            result[v.Vendor] = result.TryGetValue(v.Vendor, out VendorPrice? had) && had.Purchases >= v.Purchases ? had : new VendorPrice(v.Vendor, v.Zone, v.Copper, v.Purchases);
        }

        foreach (IGrouping<string, VendorPurchase> g in mine.Where(p => TaughtName(p.Item).Equals(wanted, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(p => p.Vendor, StringComparer.OrdinalIgnoreCase))
        {
            if (!result.ContainsKey(g.Key))
            {
                string? zone = g.Where(p => p.Zone is not null).GroupBy(p => p.Zone!, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(z => z.Count()).Select(z => z.Key).FirstOrDefault();
                result[g.Key] = new VendorPrice(g.Key, zone, Median(g.Select(p => p.Copper)), g.Count());
            }
        }

        return result.Values.OrderByDescending(v => v.Purchases).ThenBy(v => v.Vendor, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The merchants known to sell exactly <paramref name="item"/>, cheapest first: everyone's shared prices, plus merchants only this PC's
    /// logs know (their median price).
    /// </summary>
    public static IReadOnlyList<VendorPrice> PricesForItem(string item, IEnumerable<VendorPurchase> mine, IEnumerable<SharedVendor> shared)
    {
        string wanted = item.Trim();
        var result = new Dictionary<string, VendorPrice>(StringComparer.OrdinalIgnoreCase);
        foreach (SharedVendor v in shared.Where(v => v.Item.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)))
        {
            result[v.Vendor] = result.TryGetValue(v.Vendor, out VendorPrice? had) && had.Purchases >= v.Purchases ? had : new VendorPrice(v.Vendor, v.Zone, v.Copper, v.Purchases);
        }

        foreach (IGrouping<string, VendorPurchase> g in mine.Where(p => p.Item.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(p => p.Vendor, StringComparer.OrdinalIgnoreCase))
        {
            if (!result.ContainsKey(g.Key))
            {
                string? zone = g.Where(p => p.Zone is not null).GroupBy(p => p.Zone!, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(z => z.Count()).Select(z => z.Key).FirstOrDefault();
                result[g.Key] = new VendorPrice(g.Key, zone, Median(g.Select(p => p.Copper)), g.Count());
            }
        }

        return result.Values.OrderBy(v => v.Copper).ThenBy(v => v.Vendor, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Every item's merchants (as <see cref="PricesForItem"/>), keyed by item name, for many look-ups at once.</summary>
    public static Dictionary<string, IReadOnlyList<VendorPrice>> PriceBook(IEnumerable<VendorPurchase> mine, IEnumerable<SharedVendor> shared)
    {
        var buys = mine.GroupBy(p => p.Item.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var sells = shared.GroupBy(v => v.Item.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var book = new Dictionary<string, IReadOnlyList<VendorPrice>>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in buys.Keys.Union(sells.Keys, StringComparer.OrdinalIgnoreCase))
        {
            book[item] = PricesForItem(item, buys.GetValueOrDefault(item) ?? new List<VendorPurchase>(), sells.GetValueOrDefault(item) ?? new List<SharedVendor>());
        }

        return book;
    }

    /// <summary>"5s 3c", "89p 6g 9s 5c": a price in copper, short.</summary>
    public static string PriceText(long copper)
    {
        if (copper <= 0)
        {
            return "0c";
        }

        var parts = new List<string>();
        (long p, long g, long s, long c) = (copper / 1000, copper / 100 % 10, copper / 10 % 10, copper % 10);
        if (p > 0)
        {
            parts.Add(p.ToString("N0", CultureInfo.CurrentCulture) + "p");
        }

        if (g > 0)
        {
            parts.Add(g + "g");
        }

        if (s > 0)
        {
            parts.Add(s + "s");
        }

        if (c > 0)
        {
            parts.Add(c + "c");
        }

        return string.Join(' ', parts);
    }

    private static long Median(IEnumerable<long> values)
    {
        List<long> sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0)
        {
            return 0;
        }

        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (long)Math.Round((sorted[mid - 1] + sorted[mid]) / 2.0);
    }

    private void Load()
    {
        _file = new SavedFile();
        _seen.Clear();
        if (_path is not null && File.Exists(_path))
        {
            try
            {
                _file = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(_path)) ?? new SavedFile();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _file = new SavedFile();
            }
        }

        _file.Logs = new Dictionary<string, LogState>(_file.Logs ?? new(), StringComparer.OrdinalIgnoreCase);
        _file.Buys ??= new();
        if (_file.Format < ReadFormat)
        {
            // Read every log again under the new rules.
            _file = new SavedFile { Format = ReadFormat };
        }

        foreach (SavedBuy b in _file.Buys)
        {
            b.Z = b.Z is { } zone ? ZoneNames.Clean(zone) : null;
            _seen.Add(Key(b.S, b.I, b.V, b.T));
        }

        Interlocked.Increment(ref _version);
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        if (_file.Buys.Count > MaxKept)
        {
            _file.Buys = _file.Buys.OrderByDescending(b => b.T).Take(MaxKept).OrderBy(b => b.T).ToList();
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
