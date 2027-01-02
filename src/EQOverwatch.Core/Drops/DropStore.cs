using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Drops;

/// <summary>One item under a mob in the drop table: how many kills dropped it (0 when only other servers have seen it).</summary>
public sealed record DropItemRow(string Item, int Drops);

/// <summary>A mob in the drop table: its zone, how many times it was killed, and what it dropped.</summary>
public sealed record DropMobRow(string Zone, string Mob, int Kills, IReadOnlyList<DropItemRow> Items, Core.Drops.CoinStats? Coin = null);

/// <summary>
/// The coin a mob gave when it was not split ("You receive … from the corpse."): how many kills, their total, lowest and highest (copper).
/// </summary>
public sealed record CoinStats(int Kills, long Total, long Lowest, long Highest)
{
    /// <summary>The average coin per kill (copper).</summary>
    public long Average => Kills == 0 ? 0 : (long)Math.Round((double)Total / Kills);

    /// <summary>Both together.</summary>
    public CoinStats Plus(CoinStats other) => Kills == 0 ? other : other.Kills == 0 ? this
        : new CoinStats(Kills + other.Kills, Total + other.Total, Math.Min(Lowest, other.Lowest), Math.Max(Highest, other.Highest));
}

/// <summary>Drops imported from someone else's file.</summary>
public sealed record DropSource(string Tag, string Server, int Kills, int Drops, DateTime ImportedUtc);

/// <summary>Which kills and drops the table counts.</summary>
public enum DropScope
{
    /// <summary>Only this PC's logs.</summary>
    Mine,

    /// <summary>This PC's logs and drops files imported by hand.</summary>
    ImportedFiles,

    /// <summary>All of that and the files other players shared online.</summary>
    Everyone,
}

/// <summary>The result of reading a drops file.</summary>
public sealed record DropImportResult(string Tag, string Server, int Kills, int Drops, bool Replaced);

/// <summary>
/// The drop table: which mobs drop which items and how often, per server (random-loot servers never mix with others).
/// <para>Kills come from "You have slain X!" and "X was slain by Y!", drops from "--Y has looted an item from X's corpse.--"
/// "--Y left an item on X.--" and "--an item was left on X's corpse.--". Only lines that name the mob count: a roll won with no loot line after it could be from an
/// older corpse, so it is never put down to the last mob killed (versions before 1.33.6 did; those are removed as the logs are read again).</para>
/// <para>The same kill or drop seen by several logs counts once: for each mob (and item), lines a few seconds apart are one bunch, and a
/// bunch counts as many as the most any single log saw in it. Two orc pawns killed together still count two. Imported files from other
/// people are counted by the same rule, so a fight two people logged counts once.</para>
/// </summary>
public sealed partial class DropStore : ITriggerLineSink
{
    /// <summary>Lines of the same mob (and item) closer than this are one bunch.</summary>
    public const int BunchSeconds = 5;

    /// <summary>How long a log's latest kills are kept (to put coin down to its kill).</summary>
    private const int KillsKeptSeconds = 30;

    private const string FileFormat = "EQOverwatchDrops";
    private const int MaxImportEvents = 3_000_000;
    private const long MaxSharedBytes = 64L * 1024 * 1024; // a shared file once unpacked

    /// <summary>
    /// A shared drop counts only when the same file has a kill of that mob this many seconds before it (or just after). Raid loot is
    /// handed out until the corpse rots, 30 minutes after the kill.
    /// </summary>
    public const int SharedKillBackingSeconds = 1800;
    private const int OwnSource = 0;
    private const int OwnObserver = 0; // this PC's events once its logs' copies are merged
    private const int NoZoneObserver = -1; // the same, saved without a zone (while merging only)

    [GeneratedRegex(@"^(?:You have slain (?<mob>.+)|(?<mob>.+?) (?:was|has been) slain by (?<killer>.+))!$", RegexOptions.CultureInvariant)]
    private static partial Regex KillRegex();

    /// <summary>
    /// True for a death that isn't a kill: a one-word name of letters starting with a capital (a player or a pet) slain by a mob (a name
    /// with a space, not a player's pet like "Soandso`s warder"), as in "Topdamage has been slain by General Reparm!".
    /// </summary>
    public static bool IsDeathByMob(string victim, string killer) =>
        victim.Length > 1 && char.IsAsciiLetterUpper(victim[0]) && victim.All(char.IsAsciiLetter)
        && killer.Contains(' ', StringComparison.Ordinal) && !killer.Contains("`s ", StringComparison.Ordinal);

    [GeneratedRegex(@"^--(?<looter>.+?) (?:has|have) looted (?<item>.+?) from (?<mob>.+?)(?:'s corpse)?\.--$", RegexOptions.CultureInvariant)]
    private static partial Regex LootRegex();

    // An item nobody took: "--a Shissar Fangs was left on Eom Centien's corpse.--" or "--Soandso left a Long Crook on Eom Centien.--".
    [GeneratedRegex(@"^--(?:(?<item>.+?) (?:was|were) left on (?<mob>.+?)'s corpse|(?<looter>\S+) left (?<item>(?:an?|\d+) .+) on (?<mob>.+?)(?:'s corpse)?)\.--$",
        RegexOptions.CultureInvariant)]
    private static partial Regex LeftRegex();

    /// <summary>Goes up when the way logs are read changes, so every log is read again once.</summary>
    private const int ReadRules = 8; // 8: a player's death or an emote is not a kill; 7: no guessed drops, and items named after a coin count ("Gold Ring"), and items a player left on a corpse; 6: coin from corpses not split; 3: a player or pet slain by a mob is not a kill; 4: shared again with the 30-minute loot window (a corpse lasts 30 minutes); 5: no junk or "(via Personal Loot)" item names

    /// <summary>"You receive 5 platinum, 1 gold and 7 silver from the corpse (with a bonus)." (coin nobody shared).</summary>
    [GeneratedRegex(@"^You receive (?<amount>.+?) from the corpse(?: \(with a bonus\))?\.$", RegexOptions.CultureInvariant)]
    private static partial Regex CorpseCoinRegex();

    /// <summary>Unsplit coin comes in the same second as its kill line (just before or after); this far apart still counts.</summary>
    public const int CoinKillSeconds = 2;

    [GeneratedRegex(@"^\S+ won the (?:need|greed) roll on \d+ item\(s\): (?<item>.+) with a roll of \d+\.$", RegexOptions.CultureInvariant)]
    private static partial Regex RollWonRegex();

    [GeneratedRegex(@"^You cannot choose to need or greed on (?<item>.+) because you already have one and it is lore\.$", RegexOptions.CultureInvariant)]
    private static partial Regex LoreRegex();

    // Coin only, not items named after it ("Gold Ring", "Silver Amulet", "Platinum Tiara").
    [GeneratedRegex(@"^(?:\d+ )?(?:platinum|gold|silver|copper)(?: (?:pieces?|coins?))?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CoinRegex();

    private readonly object _gate = new();
    private readonly Names _names = new();
    private readonly List<Event> _events = new();
    private readonly List<Source> _sources = new() { new Source(string.Empty, string.Empty, DateTime.MinValue) };
    private readonly List<string> _observers = new() { string.Empty };
    private readonly Dictionary<string, int> _observerIndex = new(StringComparer.OrdinalIgnoreCase) { [string.Empty] = OwnObserver };
    private readonly Dictionary<string, LogState> _live = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _scanned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Event>> _liveDuringScan = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, string, string?> _zoneProvider = (_, _) => null;
    private Func<string, bool> _isPlayer = _ => false;
    private string? _filePath;
    private bool _dirty;
    private long _version;
    private string _tag = NewTag();

    /// <summary>Goes up whenever the table changes.</summary>
    public long Version => Interlocked.Read(ref _version);

    private long _lootVersion;

    /// <summary>Like <see cref="Version"/>, but live kills and coin alone don't count: it goes up when an item is looted or left on a corpse
    /// (and when logs or shared drops are read in). The Drop Table is rebuilt by it.</summary>
    public long LootVersion => Interlocked.Read(ref _lootVersion);

    /// <summary>Every item name in the drops, own and shared.</summary>
    public IReadOnlyList<string> ItemNames()
    {
        lock (_gate)
        {
            return _names.Items.ToList();
        }
    }

    /// <summary>The name this install's drops go out under in files it exports: random, and changeable; never a character name.</summary>
    public string Tag
    {
        get
        {
            lock (_gate)
            {
                return _tag;
            }
        }
    }

    /// <summary>The zone a character is in (live lines), from the zone tracker.</summary>
    public void SetZoneProvider(Func<string, string, string?> zoneProvider) => _zoneProvider = zoneProvider;

    /// <summary>True for players and pets, whose deaths are not mob kills.</summary>
    public void SetPlayerProbe(Func<string, bool> isPlayer) => _isPlayer = isPlayer;

    /// <summary>Sets the tag (letters, digits, spaces, - and _, at most 24 characters). False when it is not allowed.</summary>
    public bool SetTag(string tag)
    {
        string text = tag.Trim();
        if (text.Length is 0 or > 24 || !text.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' '))
        {
            return false;
        }

        lock (_gate)
        {
            _tag = text;
            _dirty = true;
        }

        return true;
    }

    public static string NewTag()
    {
        string[] words = { "Aqua", "Brim", "Cinder", "Dusk", "Ember", "Frost", "Gale", "Hollow", "Iron", "Jade", "Kel", "Lumen", "Moss", "Nox", "Onyx", "Pyre", "Quill", "Rune", "Sable", "Thorn", "Umber", "Vex", "Wisp", "Zeph" };
        return $"{words[RandomNumberGenerator.GetInt32(words.Length)]}-{RandomNumberGenerator.GetInt32(0x1000):X3}";
    }

    // ───────────────────────── live lines ─────────────────────────

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (!Interesting(message))
        {
            return;
        }

        string key = LogKey(characterName, serverName);
        lock (_gate)
        {
            if (!_live.TryGetValue(key, out LogState? state))
            {
                _live[key] = state = new LogState(characterName, serverName);
            }

            string zone = _zoneProvider(characterName, serverName) ?? string.Empty;
            List<Event> into = _liveDuringScan.TryGetValue(key, out List<Event>? held) ? held : _events;
            int before = into.Count;
            Read(state, message, ToUnix(receivedUtc), zone, ObserverFor(key), into);
            bool loot = message.StartsWith("--", StringComparison.Ordinal); // looted or left; one that was left and then looted keeps the count
            if (ReferenceEquals(into, _events) && (loot || into.Count != before))
            {
                Changed(loot);
            }
        }
    }

    /// <summary>Counts coin whose kill line came before it. Call from a timer.</summary>
    public void ResolveExpired(DateTime nowUtc)
    {
        long now = ToUnix(nowUtc);
        lock (_gate)
        {
            int before = _events.Count;
            foreach ((string key, LogState state) in _live)
            {
                if (!_liveDuringScan.ContainsKey(key))
                {
                    Expire(state, now, ObserverFor(key), _events);
                }
            }

            if (_events.Count != before)
            {
                Changed(loot: false);
            }
        }
    }

    private static bool Interesting(ReadOnlySpan<char> message) =>
        message.Length > 10
        && ((message[^1] == '!' && message.Contains(" slain ", StringComparison.Ordinal))
            || message.StartsWith("--", StringComparison.Ordinal)
            || message.Contains(" roll on ", StringComparison.Ordinal)
            || message.StartsWith("You cannot choose to need or greed on ", StringComparison.Ordinal)
            || (message.StartsWith("You receive ", StringComparison.Ordinal) && message.Contains(" from the corpse", StringComparison.Ordinal)));

    /// <summary>Reads one line of a log into events.</summary>
    private void Read(LogState state, ReadOnlySpan<char> message, long time, string zone, int observer, List<Event> into)
    {
        Expire(state, time, observer, into);
        string text = message.ToString();
        if (text[^1] == '!' && KillRegex().Match(text) is { Success: true } kill)
        {
            string mob = kill.Groups["mob"].Value.Trim();
            if (Parsing.DeathLines.IsEmote(text))
            {
                return;
            }

            if (Parsing.DeathLines.IsPlayerDeath(text, time))
            {
                state.Deaths?.Add((_names.Server(state.Server), _names.Mob(mob), time));
                return;
            }

            if (mob.Length == 0 || mob.Equals("You", StringComparison.OrdinalIgnoreCase) || mob.Contains("'s corpse", StringComparison.Ordinal)
                || _isPlayer(mob) || IsDeathByMob(mob, kill.Groups["killer"].Value.Trim()))
            {
                return;
            }

            int mobId = _names.Mob(mob);
            int zoneId = _names.Zone(zone);
            into.Add(new Event(EventKind.Kill, time, _names.Server(state.Server), zoneId, mobId, -1, observer, OwnSource));
            state.Kills.Add((time, mobId, zoneId));
            state.Kills.RemoveAll(k => k.Time < time - KillsKeptSeconds);
            state.Left.RemoveAll(l => l.Drop.Mob == mobId || l.Drop.Time < time - CorpseSeconds); // what drops now is this kill's

            // Unsplit coin read just before this kill line is this mob's (the game writes the coin first).
            if (state.Coin.Count > 0)
            {
                (long coinTime, long copper) = state.Coin[^1];
                into.Add(new Event(EventKind.Coin, coinTime, _names.Server(state.Server), zoneId, mobId, (int)Math.Min(copper, int.MaxValue), observer, OwnSource));
                state.Coin.Clear();
            }

            return;
        }

        if (text.StartsWith("You receive ", StringComparison.Ordinal) && CorpseCoinRegex().Match(text) is { Success: true } coin)
        {
            long copper = PlatRates.PlatRateStore.Copper(coin.Groups["amount"].Value);
            if (copper <= 0)
            {
                return;
            }

            state.Coin.Clear(); // a second coin line with no kill between: the first one's mob can't be told
            state.Coin.Add((time, copper)); // its kill line comes next
            return;
        }

        if (text.StartsWith("--", StringComparison.Ordinal) && LootRegex().Match(text) is { Success: true } loot)
        {
            string item = CleanItem(loot.Groups["item"].Value, out int stack);
            string lootMob = loot.Groups["mob"].Value.Trim();
            if (lootMob.EndsWith("'s corpse", StringComparison.Ordinal))
            {
                lootMob = lootMob[..^"'s corpse".Length].Trim(); // "from 's corpse": no name before it
            }

            if (item.Length == 0 || lootMob.Length == 0 || CoinRegex().IsMatch(item))
            {
                return;
            }

            int lootMobId = _names.Mob(lootMob), lootItemId = _names.Item(item);
            TakeLeft(state, loot.Groups["looter"].Value, lootMobId, lootItemId, time, stack, into);
            for (int i = 0; i < stack; i++)
            {
                into.Add(new Event(EventKind.Drop, time, _names.Server(state.Server), _names.Zone(zone), lootMobId, lootItemId, observer, OwnSource));
            }

            return;
        }

        if (text.StartsWith("--", StringComparison.Ordinal) && LeftRegex().Match(text) is { Success: true } left)
        {
            string item = CleanItem(left.Groups["item"].Value, out int stack);
            string leftMob = left.Groups["mob"].Value.Trim();
            if (item.Length == 0 || leftMob.Length == 0 || CoinRegex().IsMatch(item))
            {
                return; // a blank name is no drop
            }

            int mobId = _names.Mob(leftMob);
            int itemId = _names.Item(item);
            string looter = left.Groups["looter"].Value; // empty: nobody took it, so nobody will loot it later
            TakeLeft(state, looter, mobId, itemId, time, stack, into);
            for (int i = 0; i < stack; i++)
            {
                var drop = new Event(EventKind.Drop, time, _names.Server(state.Server), _names.Zone(zone), mobId, itemId, observer, OwnSource);
                into.Add(drop);
                if (looter.Length > 0)
                {
                    state.Left.Add((drop, looter));
                }
            }

            return;
        }

        if (state.Guesses is null)
        {
            return;
        }

        Match seen = RollWonRegex().Match(text);
        if (!seen.Success)
        {
            seen = LoreRegex().Match(text);
        }

        if (seen.Success)
        {
            string item = CleanItem(seen.Groups["item"].Value);
            if (item.Length > 0)
            {
                state.Guesses.Add((_names.Server(state.Server), _names.Item(item), time));
            }
        }
    }

    /// <summary>
    /// An item one player left and another then looted (or left too) is one drop: the later line stands in for the earlier one, unless that
    /// mob was killed again in between. The same player's next one is from the next corpse, and several in one second are separate copies.
    /// </summary>
    private static void TakeLeft(LogState state, string looter, int mob, int item, long time, int copies, List<Event> into)
    {
        for (int i = 0; i < state.Left.Count && copies > 0;)
        {
            (Event left, string leftBy) = state.Left[i];
            if (left.Mob != mob || left.Item != item || leftBy == looter || left.Time >= time || left.Time < time - CorpseSeconds)
            {
                i++;
                continue;
            }

            state.Left.RemoveAt(i);
            copies--;
            int at = into.LastIndexOf(left);
            if (at >= 0)
            {
                into.RemoveAt(at);
            }
        }
    }

    /// <summary>Coin with no kill line after it.</summary>
    private void Expire(LogState state, long now, int observer, List<Event> into)
    {
        // Coin with no kill line after it: the kill line just before it, when only one kind of mob died then.
        foreach ((long coinTime, long copper) in state.Coin.Where(c => now - c.Time > CoinKillSeconds).ToList())
        {
            state.Coin.Remove((coinTime, copper));
            var before = state.Kills.Where(k => k.Time >= coinTime - CoinKillSeconds && k.Time <= coinTime).ToList();
            if (before.Count > 0 && before.All(k => k.Mob == before[0].Mob))
            {
                (_, int mob, int zone) = before[^1];
                into.Add(new Event(EventKind.Coin, coinTime, _names.Server(state.Server), zone, mob, (int)Math.Min(copper, int.MaxValue), observer, OwnSource));
            }
        }
    }

    /// <summary>
    /// Removes the drops an old version guessed from a log that was just read again: saved at the moment the item was rolled on or refused,
    /// and with no log naming the mob since (<see cref="Event.Unchecked"/>).
    /// </summary>
    private void RemoveGuesses(List<(int Server, int Item, long Time)> guesses)
    {
        if (guesses.Count == 0)
        {
            return;
        }

        ILookup<(int, int), long> times = guesses.ToLookup(g => (g.Server, g.Item), g => g.Time);
        _events.RemoveAll(e => e.Unchecked && times[(e.Server, e.Item)].Any(t => Math.Abs(t - e.Time) <= BunchSeconds));
    }

    /// <summary>
    /// Removes the kills an old version counted for the players' deaths in a log that was just read again. What was shared from such a
    /// server is replaced by its next upload.
    /// </summary>
    private void RemoveDeaths(List<(int Server, int Mob, long Time)> deaths)
    {
        if (deaths.Count == 0)
        {
            return;
        }

        ILookup<(int, int), long> times = deaths.ToLookup(d => (d.Server, d.Mob), d => d.Time);
        bool Wrong(Event e) => e.Kind != EventKind.Drop && e.Source == OwnSource && times[(e.Server, e.Mob)].Any(t => Math.Abs(t - e.Time) <= CoinKillSeconds);
        _replaceUploads.UnionWith(_events.Where(Wrong).Select(e => e.Server).ToList());
        _events.RemoveAll(Wrong);
    }

    private static string CleanItem(string text) => CleanItem(text, out _);

    /// <summary>
    /// The item's name without "a", "an" or a count; <paramref name="stack"/> is the count ("3 Bone Chips" is 3). A "(via Personal Loot)"
    /// tag is dropped, and a line that lost its item name ("--a  was left on ...", leaving just "a" or "7") gives an empty name.
    /// </summary>
    private static string CleanItem(string text, out int stack)
    {
        stack = 1;
        string item = StripVia(text.Trim());
        if (item.StartsWith("a ", StringComparison.Ordinal))
        {
            item = item[2..];
        }
        else if (item.StartsWith("an ", StringComparison.Ordinal))
        {
            item = item[3..];
        }
        else
        {
            int space = item.IndexOf(' ');
            if (space is > 0 and <= 3 && item[..space].All(char.IsAsciiDigit))
            {
                stack = Math.Clamp(int.Parse(item[..space], System.Globalization.CultureInfo.InvariantCulture), 1, 100);
                item = item[(space + 1)..]; // "3 Bone Chips"
            }
        }

        item = item.Trim();
        return IsJunkItem(item) ? string.Empty : item;
    }

    /// <summary>"(via Personal Loot) a Bat Wing" → "a Bat Wing".</summary>
    private static string StripVia(string text) =>
        text.StartsWith("(via ", StringComparison.OrdinalIgnoreCase) && text.IndexOf(')') is int close and > 0 ? text[(close + 1)..].TrimStart() : text;

    /// <summary>A name that is no item: empty, a bare count or a bare article.</summary>
    internal static bool IsJunkItem(string item) =>
        item.Length == 0 || item.All(char.IsAsciiDigit)
        || item.Equals("a", StringComparison.OrdinalIgnoreCase) || item.Equals("an", StringComparison.OrdinalIgnoreCase)
        || item.Equals("the", StringComparison.OrdinalIgnoreCase) || item.Equals("some", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An item name from shared or imported data, made the same as a name read from a log: a "(via Personal Loot) a ..." name loses the
    /// tag and the article; empty for a junk name.
    /// </summary>
    internal static string SharedItem(string name)
    {
        string trimmed = name.Trim();
        string item = StripVia(trimmed);
        if (item.Length != trimmed.Length)
        {
            item = CleanItem(item, out _);
        }

        return IsJunkItem(item) ? string.Empty : item;
    }

    // ───────────────────────── log history ─────────────────────────

    public bool IsScanned(string character, string server) => IsScannedKey(LogKey(character, server));

    /// <summary>Whether the log read under <paramref name="key"/> (an archived log's own key) was read already.</summary>
    public bool IsScannedKey(string key)
    {
        lock (_gate)
        {
            return _scanned.Contains(key);
        }
    }

    /// <summary>The key an archived log is read under: its own, so reading it does not replace what the character's live log gave.</summary>
    public static string ArchiveKey(string path)
    {
        // a file right in the Archive folder keeps its old key; one in a month folder (Archive/2026-10/...) includes the month
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        string prefix = folder.Equals(ArchiveLogs.FolderName, StringComparison.OrdinalIgnoreCase) || folder.Length == 0 ? string.Empty : folder + "/";
        return "archive|" + (prefix + Path.GetFileName(path)).ToLowerInvariant();
    }

    /// <summary>
    /// Servers whose next upload sends all of this PC's drops there again, because a log read lately had drops from before the last
    /// upload (a newly added or archived log). The service ignores what it already has.
    /// </summary>
    private readonly HashSet<int> _uploadAll = new();

    /// <summary>Servers whose next upload replaces everything this PC shared there before (the logs were read again under new rules).</summary>
    private readonly HashSet<int> _replaceUploads = new();

    /// <summary>True when the next upload for <paramref name="server"/> replaces what this PC shared there before.</summary>
    public bool ReplacesUploads(string server)
    {
        lock (_gate)
        {
            int serverId = _names.FindServer(server);
            return serverId >= 0 && _replaceUploads.Contains(serverId);
        }
    }

    /// <summary>True when the next upload for <paramref name="server"/> sends its whole history (see <see cref="ExportShared"/>).</summary>
    public bool UploadsAll(string server)
    {
        lock (_gate)
        {
            int serverId = _names.FindServer(server);
            return serverId >= 0 && _uploadAll.Contains(serverId);
        }
    }

    /// <summary>
    /// Reads a whole log for its kills and drops and replaces what it gave before. Lines that arrive live while it reads are kept when
    /// they are newer than the end of what was read.
    /// </summary>
    public bool ScanLog(string path, string character, string server, CancellationToken cancellation = default) =>
        ScanLog(path, character, server, LogKey(character, server), cancellation);

    /// <summary>The same, read under <paramref name="key"/> (archived logs use <see cref="ArchiveKey"/>).</summary>
    public bool ScanLog(string path, string character, string server, string key, CancellationToken cancellation = default) =>
        ScanLog(path, character, server, key, since: null, cancellation);

    /// <summary>
    /// The same, reading only lines from <paramref name="since"/> (local log time) on: only what it gave from then on is replaced, so
    /// older drops stay.
    /// </summary>
    public bool ScanLog(string path, string character, string server, string key, DateTime? since, CancellationToken cancellation = default)
    {
        long from = since is { } s ? ToUnix(DateTime.SpecifyKind(s, DateTimeKind.Local).ToUniversalTime()) : long.MinValue;
        int observer;
        lock (_gate)
        {
            _liveDuringScan[key] = new List<Event>();
            observer = ObserverFor(key);
        }

        var found = new List<Event>();
        var guesses = new List<(int Server, int Item, long Time)>();
        var deaths = new List<(int Server, int Mob, long Time)>();
        long last = 0;
        bool ok = false;
        try
        {
            ZoneVisits.Shared.Read(path); // which version of a zone each visit was to
            var state = new LogState(character, server) { Guesses = guesses, Deaths = deaths };
            string zone = string.Empty;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (since is { } start)
            {
                long offset = Pipeline.LogSeek.FindOffset(stream, start.AddHours(-2)); // skip what is older
                if (Pipeline.LogSeek.LastZoneLineBefore(stream, offset) is { } zoneLine && zoneLine.Length > LogLineFormat.MessageOffset)
                {
                    zone = ZoneTracker.ParseZone(zoneLine.AsSpan(LogLineFormat.MessageOffset)) ?? zone;
                }

                stream.Position = offset;
            }

            using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
            long count = 0;
            while (reader.ReadLine() is { } line)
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
                bool entered = message.StartsWith("You have entered ", StringComparison.Ordinal);
                if (!entered && !Interesting(message))
                {
                    continue;
                }

                if (!LogLineFormat.TryParseTimestamp(line, out DateTime stamp))
                {
                    continue;
                }

                long time = ToUnix(DateTime.SpecifyKind(stamp, DateTimeKind.Local).ToUniversalTime());
                last = time;
                if (time < from && !entered)
                {
                    continue; // before the reload's start (zone lines still count)
                }

                if (entered)
                {
                    zone = ZoneTracker.ParseZone(message) ?? zone;
                    continue;
                }

                lock (_gate)
                {
                    Read(state, message, time, ZoneVisits.NameAt(zone, stamp, character, server), observer, found);
                }
            }

            lock (_gate)
            {
                Expire(state, long.MaxValue, observer, found);
            }

            ok = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
        }
        finally
        {
            lock (_gate)
            {
                _liveDuringScan.Remove(key, out List<Event>? live);
                if (ok)
                {
                    // drops this PC did not have yet that are older than the last upload would never be sent: send the server's whole
                    // history next time (reading a log again finds nothing new, so it changes nothing)
                    var known = new HashSet<(EventKind, int, int, int, int, long)>(
                        _events.Where(e => e.Source == OwnSource).Select(e => (e.Kind, e.Server, e.Zone, e.Mob, e.Item, e.Time / BunchSeconds)));
                    int unzoned = _names.FindZone(string.Empty); // a log's kill without a zone is saved with the one it was given (PlaceZones)
                    var placed = new HashSet<(EventKind, int, int, int, long)>(_events.Where(e => unzoned >= 0 && e.Source == OwnSource)
                        .Select(e => (e.Kind, e.Server, e.Mob, e.Item, e.Time / BunchSeconds)));
                    foreach (int serverId in found.Select(e => e.Server).Distinct())
                    {
                        if (LastUploadLocked(serverId)?.Through is { } through
                            && found.Any(e => e.Server == serverId && e.Kind == EventKind.Drop && e.Time < through - UploadOverlapSeconds
                                              && !known.Contains((e.Kind, e.Server, e.Zone, e.Mob, e.Item, e.Time / BunchSeconds))
                                              && !known.Contains((e.Kind, e.Server, e.Zone, e.Mob, e.Item, e.Time / BunchSeconds - 1))
                                              && !known.Contains((e.Kind, e.Server, e.Zone, e.Mob, e.Item, e.Time / BunchSeconds + 1))
                                              && !(e.Zone == unzoned && placed.Contains((e.Kind, e.Server, e.Mob, e.Item, e.Time / BunchSeconds)))))
                        {
                            _uploadAll.Add(serverId);
                        }
                    }

                    _events.RemoveAll(e => e.Observer == observer && e.Source == OwnSource && e.Time >= from);
                    RemoveGuesses(guesses);
                    RemoveDeaths(deaths);
                    _events.AddRange(found);

                    _events.AddRange((live ?? new List<Event>()).Where(e => e.Time > last + 1));
                    _scanned.Add(key);
                    Compact();
                    Changed();
                }
            }
        }

        if (ok)
        {
            Flush();
        }

        return ok;
    }

    /// <summary>A character's visit turned out to be to the newer version of a zone: what dropped there since moves to that version.</summary>
    public void MoveVisit(string character, string server, ZoneVisit visit)
    {
        ArgumentNullException.ThrowIfNull(visit);
        if (ZoneVersions.Find(visit.Zone) is not { } twin)
        {
            return;
        }

        long from = ToUnix(DateTime.SpecifyKind(new DateTime(visit.In * TimeSpan.TicksPerSecond), DateTimeKind.Local).ToUniversalTime()) - 3;
        lock (_gate)
        {
            int serverId = _names.FindServer(server);
            int old = _names.FindZone(visit.Zone);
            if (serverId >= 0 && old >= 0)
            {
                int observer = ObserverFor(LogKey(character, server));
                int newer = _names.Zone(twin.Newer);
                RezoneLocked(e => e.Server == serverId && e.Zone == old && e.Time >= from && e.Observer == observer ? newer : e.Zone);
            }
        }
    }

    /// <summary>
    /// Once every log's visits are known: moves what your logs saw in a newer version of a zone, saved under the original's name before
    /// the two were told apart, to the newer version. Returns how many kills and drops moved.
    /// </summary>
    public int SplitZones()
    {
        lock (_gate)
        {
            var twins = _names.Zones.Select((z, i) => (Zone: z, Id: i)).Where(z => ZoneVersions.Find(z.Zone) is not null).ToDictionary(z => z.Id, z => z.Zone);
            return twins.Count == 0 ? 0 : RezoneLocked(e =>
            {
                if (!twins.TryGetValue(e.Zone, out string? zone))
                {
                    return e.Zone;
                }

                string[] who = _observers[e.Observer].Split('|');
                string? character = who.Length == 2 && who[0] != "archive" && who[0].Length > 0 ? who[0] : null;
                string name = ZoneVisits.NameAtUnix(zone, e.Time, character, _names.ServerName(e.Server));
                name = ZoneVersions.NameFor(name, _names.MobName(e.Mob)) ?? name;
                return name == zone ? e.Zone : _names.Zone(name);
            });
        }
    }

    // Moves your own kills and drops to another zone; what was shared already is shared again.
    private int RezoneLocked(Func<Event, int> zoneOf)
    {
        int moved = 0;
        for (int i = 0; i < _events.Count; i++)
        {
            Event e = _events[i];
            if (e.Source != OwnSource || zoneOf(e) is var zone && zone == e.Zone)
            {
                continue;
            }

            _events[i] = e with { Zone = zone };
            moved++;
            if (LastUploadLocked(e.Server)?.Through is { } through && e.Time <= through)
            {
                _replaceUploads.Add(e.Server);
            }
        }

        if (moved > 0)
        {
            Changed();
        }

        return moved;
    }

    // ───────────────────────── the table ─────────────────────────

    /// <summary>The servers there are drops for.</summary>
    /// <summary>
    /// What your logs saw drop from <paramref name="mob"/> after a kill that ended at <paramref name="killLocal"/> (local time): loot lines
    /// from just before it to <paramref name="afterSeconds"/> after, each item once per time it dropped. "Item" or "Item ×2".
    /// </summary>
    public IReadOnlyList<string> DropsAfterKill(string mob, DateTime killLocal, int afterSeconds = 300)
    {
        long kill = ToUnix(DateTime.SpecifyKind(killLocal, DateTimeKind.Local).ToUniversalTime());
        lock (_gate)
        {
            return _events
                .Where(e => e.Kind == EventKind.Drop && e.Source == OwnSource && e.Time >= kill - 30 && e.Time <= kill + afterSeconds
                            && _names.MobName(e.Mob).Equals(mob, StringComparison.OrdinalIgnoreCase))
                .Select(e => (Item: _names.ItemName(e.Item), Time: e.Time / 5)) // the same drop seen by several of your logs
                .Distinct()
                .GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)
                .ToList();
        }
    }

    /// <summary>
    /// The first time (UTC) each item <paramref name="wanted"/> picks dropped on each server, in this PC's logs and in imported and
    /// shared files (for the expansion a spell scroll was out in).
    /// </summary>
    public IReadOnlyList<(string Server, string Item, DateTime FirstUtc)> FirstDrops(Func<string, bool> wanted)
    {
        lock (_gate)
        {
            var first = new Dictionary<(int Server, int Item), long>();
            var keep = new Dictionary<int, bool>();
            foreach (Event e in _events)
            {
                if (e.Kind != EventKind.Drop || e.Item < 0)
                {
                    continue;
                }

                if (!keep.TryGetValue(e.Item, out bool yes))
                {
                    keep[e.Item] = yes = wanted(_names.ItemName(e.Item));
                }

                if (yes && (!first.TryGetValue((e.Server, e.Item), out long t) || e.Time < t))
                {
                    first[(e.Server, e.Item)] = e.Time;
                }
            }

            return first.Select(p => (_names.ServerName(p.Key.Server), _names.ItemName(p.Key.Item), DateTimeOffset.FromUnixTimeSeconds(p.Value).UtcDateTime))
                .Where(p => p.Item1.Length > 0)
                .ToList();
        }
    }

    public IReadOnlyList<string> Servers()
    {
        lock (_gate)
        {
            return _events.Where(e => e.Kind == EventKind.Drop).Select(e => e.Server).Concat(_merged.Keys).Distinct()
                .Select(_names.ServerName).Where(s => s.Length > 0)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// The drop table for one server: each mob that dropped something, with its kills and each item's drops, most-killed first. Kills
    /// come from the kill lines; a mob with drops but no kill line seen counts each round of looting (a gap of <see cref="LootRoundSeconds"/>)
    /// as one kill. An item's drops are the kills that dropped it: a second copy from the same corpse doesn't count.
    /// </summary>
    public IReadOnlyList<DropMobRow> Table(string server, bool includeImported) =>
        Table(server, includeImported ? DropScope.Everyone : DropScope.Mine);

    /// <summary>
    /// The drop table for one server, counting the kills and drops in <paramref name="scope"/>. With <see cref="DropScope.Everyone"/>, the
    /// merged tables of <paramref name="pooled"/> (other servers whose loot works the same) are added too.
    /// </summary>
    public IReadOnlyList<DropMobRow> Table(string server, DropScope scope, IEnumerable<string>? pooled = null) =>
        Table(new[] { server }, scope, pooled);

    /// <summary>
    /// One drop table for several servers together (the Drop Table's Normal Loot Servers and Random Loot Servers), counting the kills
    /// and drops in <paramref name="scope"/>; with <see cref="DropScope.Everyone"/> each server's merged table, and those of
    /// <paramref name="pooled"/>, are added too.
    /// </summary>
    public IReadOnlyList<DropMobRow> Table(IEnumerable<string> servers, DropScope scope, IEnumerable<string>? pooled = null)
    {
        lock (_gate)
        {
            return Rows(CountLocked(servers, scope, pooled));
        }
    }

    /// <summary>The kills, drops and coin counted for some servers together, by the ids of the zone, mob and item.</summary>
    private sealed class Counted
    {
        public Dictionary<(int Zone, int Mob), int> Kills { get; } = new();

        public Dictionary<(int Zone, int Mob), Dictionary<int, int>> Drops { get; } = new();

        public Dictionary<(int Zone, int Mob), List<long>> LootTimes { get; } = new();

        public Dictionary<(int Zone, int Mob), CoinStats> Coin { get; } = new();

        /// <summary>A mob's kills; one with drops but no kill line counts each round of looting as one kill.</summary>
        public int KillsOf((int Zone, int Mob) mob) =>
            Kills.GetValueOrDefault(mob) is > 0 and int seen ? seen
                : Drops.TryGetValue(mob, out Dictionary<int, int>? items) && items.Count > 0 ? Math.Max(1, Math.Max(LootRounds(LootTimes.GetValueOrDefault(mob)), items.Values.Max())) : 0;

        /// <summary>The kills that dropped the item, never more than the mob's kills.</summary>
        public int DropsOf((int Zone, int Mob) mob, int item) =>
            Drops.TryGetValue(mob, out Dictionary<int, int>? items) ? Math.Min(items.GetValueOrDefault(item), KillsOf(mob)) : 0;
    }

    private Counted CountLocked(IEnumerable<string> servers, DropScope scope, IEnumerable<string>? pooled = null)
    {
        var result = new Counted();
        var serverIds = new HashSet<int>(servers.Select(s => _names.FindServer(s)).Where(id => id >= 0));
        if (serverIds.Count == 0)
        {
            return result;
        }

        IEnumerable<Event> events = _events.Where(e => serverIds.Contains(e.Server)
            && (e.Source == OwnSource || scope == DropScope.Everyone || (scope == DropScope.ImportedFiles && !_sources[e.Source].Shared)));

        // With a server's merged table: everyone's counts from the last merge, plus this PC's own events since the upload it holds.
        var mergedTables = new List<Merged>();
        if (scope == DropScope.Everyone)
        {
            foreach (int serverId in serverIds)
            {
                if (_merged.TryGetValue(serverId, out Merged? merged))
                {
                    mergedTables.Add(merged);
                    long since = OwnSinceLocked(serverId, merged);
                    int id = serverId;
                    events = events.Where(e => e.Server != id
                        || (e.Source == OwnSource && e.Time > since) || (e.Source != OwnSource && !_sources[e.Source].Shared));
                }
            }
        }

        Dictionary<(int Zone, int Mob), int> kills = result.Kills;
        Dictionary<(int Zone, int Mob), Dictionary<int, int>> drops = result.Drops;
        Dictionary<(int Zone, int Mob), List<long>> lootTimes = result.LootTimes;
        Dictionary<(int Zone, int Mob), CoinStats> coin = result.Coin;
        List<Event> listed = events.ToList();
        foreach (IGrouping<(int Zone, int Mob), Event> group in listed.Where(e => e.Kind == EventKind.Coin).GroupBy(e => (e.Zone, e.Mob)))
        {
            coin[group.Key] = new CoinStats(group.Count(), group.Sum(e => (long)e.Item), group.Min(e => e.Item), group.Max(e => e.Item));
        }

        var killTimes = new Dictionary<(int Server, int Zone, int Mob), List<long>>();
        foreach (IGrouping<(int Server, int Zone, int Mob), Event> group in listed.Where(e => e.Kind == EventKind.Kill).GroupBy(e => (e.Server, e.Zone, e.Mob)))
        {
            List<long> times = Bunches(group).SelectMany(b => Enumerable.Repeat(b.Time, b.Count)).ToList();
            killTimes[group.Key] = times;
            kills[(group.Key.Zone, group.Key.Mob)] = kills.GetValueOrDefault((group.Key.Zone, group.Key.Mob)) + times.Count;
        }

        foreach (IGrouping<(int Server, int Zone, int Mob, int Item), Event> group in listed.Where(e => e.Kind == EventKind.Drop).GroupBy(e => (e.Server, e.Zone, e.Mob, e.Item)))
        {
            (int Zone, int Mob) mob = (group.Key.Zone, group.Key.Mob);
            if (!drops.TryGetValue(mob, out Dictionary<int, int>? items))
            {
                drops[mob] = items = new Dictionary<int, int>();
            }

            items[group.Key.Item] = items.GetValueOrDefault(group.Key.Item)
                + KillsThatDropped(Bunches(group), killTimes.GetValueOrDefault((group.Key.Server, group.Key.Zone, group.Key.Mob)));
            if (!lootTimes.TryGetValue(mob, out List<long>? looted))
            {
                lootTimes[mob] = looted = new List<long>();
            }

            looted.AddRange(group.Select(e => e.Time));
        }

        if (scope == DropScope.Everyone && pooled is not null)
        {
            foreach (string other in pooled.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                int otherId = _names.FindServer(other);
                if (otherId >= 0 && !serverIds.Contains(otherId) && _merged.TryGetValue(otherId, out Merged? o))
                {
                    mergedTables.Add(o);
                }
            }
        }

        foreach (Merged table in mergedTables)
        {
            foreach (((int zone, int mob), int count) in table.Kills)
            {
                kills[(zone, mob)] = kills.GetValueOrDefault((zone, mob)) + count;
            }

            foreach (((int zone, int mob, int item), int count) in table.Drops)
            {
                if (!drops.TryGetValue((zone, mob), out Dictionary<int, int>? items))
                {
                    drops[(zone, mob)] = items = new Dictionary<int, int>();
                }

                items[item] = items.GetValueOrDefault(item) + count;
            }

            foreach (((int zone, int mob), CoinStats stats) in table.Coin)
            {
                coin[(zone, mob)] = coin.TryGetValue((zone, mob), out CoinStats? had) ? had.Plus(stats) : stats;
            }
        }

        foreach ((int, int) key in coin.Keys.Where(k => !drops.ContainsKey(k)))
        {
            drops[key] = new Dictionary<int, int>(); // a mob that gave coin and no items
        }

        return result;
    }

    private IReadOnlyList<DropMobRow> Rows(Counted counted)
    {
        var rows = new List<DropMobRow>();
        foreach (((int zone, int mob), Dictionary<int, int> items) in counted.Drops)
        {
            rows.Add(new DropMobRow(
                _names.ZoneName(zone),
                _names.MobName(mob),
                Math.Max(1, counted.KillsOf((zone, mob))),
                items.OrderByDescending(i => i.Value).ThenBy(i => _names.ItemName(i.Key), StringComparer.OrdinalIgnoreCase)
                    .Select(i => new DropItemRow(_names.ItemName(i.Key), counted.DropsOf((zone, mob), i.Key))).ToList(),
                counted.Coin.GetValueOrDefault((zone, mob))));
        }

        return rows.OrderByDescending(r => r.Kills).ThenBy(r => r.Mob, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Looting of the same mob with a gap longer than this is another corpse.</summary>
    public const int LootRoundSeconds = 300;

    private static int LootRounds(List<long>? times)
    {
        if (times is null || times.Count == 0)
        {
            return 0;
        }

        times.Sort();
        int rounds = 1;
        for (int i = 1; i < times.Count; i++)
        {
            if (times[i] - times[i - 1] > LootRoundSeconds)
            {
                rounds++;
            }
        }

        return rounds;
    }

    /// <summary>A corpse can be looted this long after the kill.</summary>
    public const int CorpseSeconds = 1800;

    /// <summary>
    /// Groups the lines of one kind of kill (or drop): lines closer than <see cref="BunchSeconds"/> are one bunch, and a bunch counts as
    /// many as the most any single log (observer) saw in it.
    /// </summary>
    private static List<(long Time, int Count)> Bunches(IEnumerable<Event> group)
    {
        var bunches = new List<(long, int)>();
        var perObserver = new Dictionary<(int Source, int Observer), int>();
        long firstTime = 0, lastTime = long.MinValue;
        foreach (Event e in group.OrderBy(e => e.Time))
        {
            if (perObserver.Count > 0 && e.Time - lastTime > BunchSeconds)
            {
                bunches.Add((firstTime, perObserver.Values.Max()));
                perObserver.Clear();
            }

            if (perObserver.Count == 0)
            {
                firstTime = e.Time;
            }

            perObserver[(e.Source, e.Observer)] = perObserver.GetValueOrDefault((e.Source, e.Observer)) + 1;
            lastTime = e.Time;
        }

        if (perObserver.Count > 0)
        {
            bunches.Add((firstTime, perObserver.Values.Max()));
        }

        return bunches;
    }

    /// <summary>
    /// How many kills of a mob dropped an item. Copies looted at the same moment are from one corpse (measured: they are as common after a
    /// lone kill as in a busy camp), unless that many died together. Each moment belongs to the newest kill before it that has none of the
    /// item yet; with no such kill left it is the same corpse again. Copies with no kill line at all count once per round of looting. The
    /// drops service counts the same way.
    /// </summary>
    /// <param name="drops">The item's drops, oldest first.</param>
    /// <param name="kills">The mob's kills, oldest first, one entry per kill.</param>
    public static int KillsThatDropped(IReadOnlyList<(long Time, int Count)> drops, List<long>? kills)
    {
        int dropped = 0;
        var used = new HashSet<int>();
        long lastLoose = long.MinValue / 2;
        foreach ((long time, int copies) in drops)
        {
            int newest = LastUpTo(kills, time + BunchSeconds);
            if (newest < 0 || kills![newest] < time - CorpseSeconds)
            {
                if (time - lastLoose > LootRoundSeconds)
                {
                    dropped++;
                }

                lastLoose = time;
                continue;
            }

            int left = copies;
            long corpse = -1;
            for (int i = newest; left > 0 && i >= 0 && kills[i] >= time - CorpseSeconds && (corpse < 0 || kills[i] >= corpse - BunchSeconds); i--)
            {
                if (used.Add(i))
                {
                    dropped++;
                    left--;
                    corpse = corpse < 0 ? kills[i] : corpse;
                }
            }
        }

        return dropped;
    }

    /// <summary>The index of the last time at or before <paramref name="limit"/>, or -1.</summary>
    private static int LastUpTo(List<long>? times, long limit)
    {
        int low = 0, high = times?.Count ?? 0;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (times![middle] <= limit)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }

    /// <summary>
    /// Merges this PC's logs' copies of the same kills and drops into one (kept as this PC's events), so a kill seen by five boxed
    /// characters is stored once. Counting gives the same numbers before and after.
    /// </summary>
    private void Compact()
    {
        var own = _events.Where(e => e.Source == OwnSource).ToList();
        FindZones(own);
        PlaceZones(own);
        var merged = new List<Event>(own.Count / 2);
        foreach (IGrouping<(EventKind, int, int, int, int), Event> group in own.GroupBy(e => (e.Kind, e.Server, e.Zone, e.Mob, e.Item)))
        {
            var bunch = new List<Event>();
            long lastTime = long.MinValue;
            foreach (Event e in group.OrderBy(e => e.Time))
            {
                if (e.Time - lastTime > BunchSeconds && bunch.Count > 0)
                {
                    KeepMost(bunch, merged);
                    bunch.Clear();
                }

                bunch.Add(e);
                lastTime = e.Time;
            }

            KeepMost(bunch, merged);
        }

        _events.RemoveAll(e => e.Source == OwnSource);
        _events.AddRange(merged);

        // The events of the observer that saw most of the bunch stand for it (one read under the current rules before a saved one).
        static void KeepMost(List<Event> bunch, List<Event> into)
        {
            if (bunch.Count == 0)
            {
                return;
            }

            IGrouping<int, Event> most = bunch.GroupBy(e => e.Observer).OrderByDescending(g => g.Count()).ThenBy(g => g.Any(e => e.Unchecked)).First();
            bool named = bunch.Any(e => !e.Unchecked);
            into.AddRange(most.Select(e => e with { Observer = OwnObserver, Unchecked = e.Unchecked && !named }));
        }
    }

    /// <summary>
    /// A log that starts in the middle of a visit (a month split off by the archive) doesn't say which zone it is in until the next one.
    /// Its kills and drops take the zone another log, or the whole log before it was split, gave them: otherwise they would count twice.
    /// </summary>
    private void FindZones(List<Event> own)
    {
        int none = _names.FindZone(string.Empty);
        if (none < 0)
        {
            return;
        }

        var keys = own.Where(e => e.Zone == none).Select(e => (e.Kind, e.Server, e.Mob, e.Item)).ToHashSet();
        if (keys.Count == 0)
        {
            return;
        }

        var known = own.Where(e => e.Zone != none && keys.Contains((e.Kind, e.Server, e.Mob, e.Item)))
            .GroupBy(e => (e.Kind, e.Server, e.Mob, e.Item, Bunch: e.Time / BunchSeconds))
            .ToDictionary(g => g.Key, g => g.ToList());
        for (int i = 0; i < own.Count; i++)
        {
            Event e = own[i];
            if (e.Zone != none)
            {
                continue;
            }

            Event? best = null;
            for (long bunch = e.Time / BunchSeconds - 1; bunch <= e.Time / BunchSeconds + 1; bunch++)
            {
                foreach (Event other in known.GetValueOrDefault((e.Kind, e.Server, e.Mob, e.Item, bunch)) ?? new List<Event>())
                {
                    long apart = Math.Abs(other.Time - e.Time);
                    if (apart <= BunchSeconds && (best is not { } b || apart < Math.Abs(b.Time - e.Time)))
                    {
                        best = other;
                    }
                }
            }

            if (best is { } found)
            {
                // a saved one was a second copy of what is saved with its zone: another observer, so the two are not added up
                own[i] = e with { Zone = found.Zone, Observer = e.Observer == OwnObserver ? NoZoneObserver : e.Observer };
            }
        }
    }

    /// <summary>
    /// Gives kills and drops still without a zone (the log missed the zone line) the zone the mob is killed in most on that server, or its
    /// zone when the game has it in one only. The drops service does the same.
    /// </summary>
    private void PlaceZones(List<Event> own)
    {
        int none = _names.FindZone(string.Empty);
        var mobs = none < 0 ? new HashSet<(int Server, int Mob)>() : own.Where(e => e.Zone == none).Select(e => (e.Server, e.Mob)).ToHashSet();
        if (mobs.Count == 0)
        {
            return;
        }

        Dictionary<(int Server, int Mob), int> usual = own.Where(e => e.Kind == EventKind.Kill && e.Zone != none && mobs.Contains((e.Server, e.Mob)))
            .GroupBy(e => (e.Server, e.Mob))
            .ToDictionary(g => g.Key, g => g.GroupBy(e => e.Zone).OrderByDescending(z => z.Count()).ThenBy(z => _names.ZoneName(z.Key), StringComparer.Ordinal).First().Key);
        foreach ((int Server, int Mob) mob in mobs.Where(m => !usual.ContainsKey(m)))
        {
            if (ZoneNames.OnlyZoneOf(_names.MobName(mob.Mob)) is { } only)
            {
                usual[mob] = _names.Zone(only);
            }
        }

        for (int i = 0; i < own.Count; i++)
        {
            if (own[i].Zone == none && usual.TryGetValue((own[i].Server, own[i].Mob), out int zone))
            {
                own[i] = own[i] with { Zone = zone };
            }
        }
    }

    // ───────────────────────── files ─────────────────────────

    /// <summary>Writes this PC's own kills and drops on one server to a file others can import. Returns the number of drops written.</summary>
    public int Export(string server, string path)
    {
        string json;
        int dropCount;
        lock (_gate)
        {
            DropFile file = OwnFile(server, _tag);
            dropCount = file.Drops.Count;
            json = JsonSerializer.Serialize(file);
        }

        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(path, json, new UTF8Encoding(false));
        return dropCount;
    }

    /// <summary>
    /// This PC's own kills and drops on one server as a gzip drops file for the online shared table, without the tag: everything since
    /// the last upload (with a few minutes' overlap, which the service ignores), or everything when nothing was uploaded yet. Null when
    /// nothing new happened since the last upload, or there are no drops on that server at all.
    /// </summary>
    public SharedDropsUpload? ExportShared(string server)
    {
        DropFile file;
        long through;
        bool replace;
        lock (_gate)
        {
            int serverId = _names.FindServer(server);
            replace = serverId >= 0 && _replaceUploads.Contains(serverId);
            long last = serverId >= 0 && !_uploadAll.Contains(serverId) && !replace ? LastUploadLocked(serverId)?.Through ?? long.MinValue : long.MinValue;
            if (last != long.MinValue && !_events.Any(e => e.Source == OwnSource && e.Server == serverId && e.Time > last))
            {
                return null;
            }

            file = OwnFile(server, string.Empty, last == long.MinValue ? long.MinValue : last - UploadOverlapSeconds);
            through = Math.Max(last, file.Kills.Concat(file.Drops).Select(e => e[0]).DefaultIfEmpty(long.MinValue).Max());
            if (last == long.MinValue && !_events.Any(e => e.Source == OwnSource && e.Server == serverId && e.Kind == EventKind.Drop))
            {
                return null;
            }
        }

        if (file.Kills.Count + file.Drops.Count + file.Coin.Count == 0)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, file);
        }

        return new SharedDropsUpload(file.Server, file.Kills.Count, file.Drops.Count, buffer.ToArray(), through, replace);
    }

    /// <summary>This PC's own events on a server as a drops file. Call inside the lock.</summary>
    private DropFile OwnFile(string server, string tag, long since = long.MinValue)
    {
        Compact();
        int serverId = _names.FindServer(server);
        var file = new DropFile { Format = FileFormat, Version = 1, Tag = tag, Server = server.ToLowerInvariant(), ExportedUtc = DateTime.UtcNow };
        var zones = new Dictionary<int, int>();
        var mobs = new Dictionary<int, int>();
        var items = new Dictionary<int, int>();
        int Index(Dictionary<int, int> map, List<string> list, int id, string name)
        {
            if (!map.TryGetValue(id, out int index))
            {
                map[id] = index = list.Count;
                list.Add(name);
            }

            return index;
        }

        foreach (Event e in _events.Where(e => e.Source == OwnSource && e.Server == serverId && e.Time >= since).OrderBy(e => e.Time))
        {
            int zone = Index(zones, file.Zones, e.Zone, _names.ZoneName(e.Zone));
            int mob = Index(mobs, file.Mobs, e.Mob, _names.MobName(e.Mob));
            if (e.Kind == EventKind.Kill)
            {
                file.Kills.Add(new[] { e.Time, zone, mob });
            }
            else if (e.Kind == EventKind.Coin)
            {
                file.Coin.Add(new[] { e.Time, zone, mob, (long)e.Item });
            }
            else
            {
                file.Drops.Add(new[] { e.Time, zone, mob, Index(items, file.Items, e.Item, _names.ItemName(e.Item)) });
            }
        }

        return file;
    }

    /// <summary>
    /// Adds the kills and drops in someone's drops file. A newer file from the same tag and server replaces the older one. Throws
    /// <see cref="InvalidDataException"/> for a file that is not a drops file, or that is this install's own.
    /// </summary>
    public DropImportResult Import(string path)
    {
        DropFile? file;
        try
        {
            file = JsonSerializer.Deserialize<DropFile>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            throw new InvalidDataException("That isn't an EQ Overwatch drops file.");
        }

        if (file is null || file.Format != FileFormat || string.IsNullOrWhiteSpace(file.Server) || string.IsNullOrWhiteSpace(file.Tag)
            || file.Tag.StartsWith(SharedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("That isn't an EQ Overwatch drops file.");
        }

        if (file.Kills.Count + file.Drops.Count > MaxImportEvents)
        {
            throw new InvalidDataException("That drops file is too large.");
        }

        lock (_gate)
        {
            if (string.Equals(file.Tag, _tag, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("That file is your own export.");
            }

            int existing = _sources.FindIndex(s => !s.Shared && string.Equals(s.Tag, file.Tag, StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.Server, file.Server, StringComparison.OrdinalIgnoreCase));
            int source;
            if (existing > 0)
            {
                source = existing;
                _events.RemoveAll(e => e.Source == source);
                _sources[source] = new Source(file.Tag, file.Server, DateTime.UtcNow);
            }
            else
            {
                source = _sources.Count;
                _sources.Add(new Source(file.Tag, file.Server, DateTime.UtcNow));
            }

            int server = _names.Server(file.Server.Trim());
            int observer = ObserverFor("import:" + file.Tag);
            int kills = 0, drops = 0;
            foreach (long[] kill in file.Kills)
            {
                if (kill.Length >= 3 && Name(file.Zones, kill[1]) is { } zone && Name(file.Mobs, kill[2]) is { Length: > 0 } mob)
                {
                    _events.Add(new Event(EventKind.Kill, kill[0], server, _names.Zone(zone), _names.Mob(mob), -1, observer, source));
                    kills++;
                }
            }

            foreach (long[] drop in file.Drops)
            {
                if (drop.Length >= 4 && Name(file.Zones, drop[1]) is { } zone && Name(file.Mobs, drop[2]) is { Length: > 0 } mob
                    && Name(file.Items, drop[3]) is { } rawItem && SharedItem(rawItem) is { Length: > 0 } item)
                {
                    _events.Add(new Event(EventKind.Drop, drop[0], server, _names.Zone(zone), _names.Mob(mob), _names.Item(item), observer, source));
                    drops++;
                }
            }

            foreach (long[] c in file.Coin ?? new List<long[]>())
            {
                if (c.Length >= 4 && c[3] > 0 && c[3] <= int.MaxValue && Name(file.Zones, c[1]) is { } zone && Name(file.Mobs, c[2]) is { Length: > 0 } mob)
                {
                    _events.Add(new Event(EventKind.Coin, c[0], server, _names.Zone(zone), _names.Mob(mob), (int)c[3], observer, source));
                }
            }

            Changed();
            return new DropImportResult(file.Tag, file.Server, kills, drops, existing > 0);
        }

        static string? Name(List<string> names, long index) => index >= 0 && index < names.Count ? names[(int)index] : null;
    }

    /// <summary>The files imported so far.</summary>
    public IReadOnlyList<DropSource> Sources()
    {
        lock (_gate)
        {
            var list = new List<DropSource>();
            for (int i = 1; i < _sources.Count; i++)
            {
                Source s = _sources[i];
                if (s.Tag.Length == 0 || s.Shared)
                {
                    continue; // removed, or shared online
                }

                int source = i;
                list.Add(new DropSource(s.Tag, s.Server, _events.Count(e => e.Source == source && e.Kind == EventKind.Kill),
                    _events.Count(e => e.Source == source && e.Kind == EventKind.Drop), s.ImportedUtc));
            }

            return list;
        }
    }

    /// <summary>Takes an imported file's kills and drops out of the table.</summary>
    public void RemoveSource(string tag, string server)
    {
        lock (_gate)
        {
            int source = _sources.FindIndex(s => !s.Shared && string.Equals(s.Tag, tag, StringComparison.OrdinalIgnoreCase)
                && string.Equals(s.Server, server, StringComparison.OrdinalIgnoreCase));
            if (source > 0)
            {
                _events.RemoveAll(e => e.Source == source);
                _sources[source] = new Source(string.Empty, string.Empty, DateTime.MinValue);
                Changed();
            }
        }
    }

    // ───────────────────────── shared online ─────────────────────────

    private const string SharedPrefix = "shared:";

    /// <summary>The online files already read for a server: id and the upload time it had.</summary>
    public IReadOnlyDictionary<string, long> SharedFiles(string server)
    {
        lock (_gate)
        {
            return _sources.Where(s => s.Shared && string.Equals(s.Server, server, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(s => s.Tag, s => s.Updated, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Adds (or replaces) another player's online file. Drops count only when the same file has a kill of that mob just before them, so
    /// a file of made-up drops adds nothing. Returns the drops kept. Throws <see cref="InvalidDataException"/> for a damaged file.
    /// </summary>
    public int ImportShared(string id, string server, long updated, byte[] gzipped)
    {
        DropFile? file;
        try
        {
            using var input = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress);
            using var limited = new MemoryStream();
            byte[] chunk = new byte[81920];
            int read;
            while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (limited.Length + read > MaxSharedBytes)
                {
                    throw new InvalidDataException("That shared file is too large.");
                }

                limited.Write(chunk, 0, read);
            }

            limited.Position = 0;
            file = JsonSerializer.Deserialize<DropFile>(limited);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidDataException("That isn't an EQ Overwatch drops file.");
        }

        if (file is null || file.Format != FileFormat || file.Kills.Count + file.Drops.Count > MaxImportEvents)
        {
            throw new InvalidDataException("That isn't an EQ Overwatch drops file.");
        }

        // Kill times per (zone, mob), for the backing check.
        var killTimes = new Dictionary<(long Zone, long Mob), List<long>>();
        foreach (long[] kill in file.Kills)
        {
            if (kill.Length >= 3)
            {
                if (!killTimes.TryGetValue((kill[1], kill[2]), out List<long>? times))
                {
                    killTimes[(kill[1], kill[2])] = times = new List<long>();
                }

                times.Add(kill[0]);
            }
        }

        foreach (List<long> times in killTimes.Values)
        {
            times.Sort();
        }

        bool Backed(long time, long zone, long mob)
        {
            if (!killTimes.TryGetValue((zone, mob), out List<long>? times))
            {
                return false;
            }

            int at = times.BinarySearch(time + 2);
            int before = at >= 0 ? at : ~at - 1;
            return before >= 0 && times[before] >= time - SharedKillBackingSeconds;
        }

        lock (_gate)
        {
            int existing = _sources.FindIndex(s => s.Shared && s.Tag == id && string.Equals(s.Server, server, StringComparison.OrdinalIgnoreCase));
            int source;
            if (existing > 0)
            {
                source = existing;
                _events.RemoveAll(e => e.Source == source);
            }
            else
            {
                source = _sources.Count;
                _sources.Add(null!);
            }

            _sources[source] = new Source(id, server.ToLowerInvariant(), DateTime.UtcNow, Shared: true, Updated: updated);
            int serverId = _names.Server(server);
            int observer = ObserverFor(SharedPrefix + id);
            foreach (long[] kill in file.Kills)
            {
                if (kill.Length >= 3 && Name(file.Zones, kill[1]) is { } zone && Name(file.Mobs, kill[2]) is { Length: > 0 } mob)
                {
                    _events.Add(new Event(EventKind.Kill, kill[0], serverId, _names.Zone(zone), _names.Mob(mob), -1, observer, source));
                }
            }

            int drops = 0;
            foreach (long[] drop in file.Drops)
            {
                if (drop.Length >= 4 && Backed(drop[0], drop[1], drop[2]) && Name(file.Zones, drop[1]) is { } zone
                    && Name(file.Mobs, drop[2]) is { Length: > 0 } mob && Name(file.Items, drop[3]) is { } rawItem && SharedItem(rawItem) is { Length: > 0 } item)
                {
                    _events.Add(new Event(EventKind.Drop, drop[0], serverId, _names.Zone(zone), _names.Mob(mob), _names.Item(item), observer, source));
                    drops++;
                }
            }

            foreach (long[] c in file.Coin ?? new List<long[]>())
            {
                if (c.Length >= 4 && c[3] > 0 && c[3] <= int.MaxValue && Backed(c[0], c[1], c[2]) && Name(file.Zones, c[1]) is { } zone
                    && Name(file.Mobs, c[2]) is { Length: > 0 } mob)
                {
                    _events.Add(new Event(EventKind.Coin, c[0], serverId, _names.Zone(zone), _names.Mob(mob), (int)c[3], observer, source));
                }
            }

            Changed();
            return drops;
        }

        static string? Name(List<string> names, long index) => index >= 0 && index < names.Count ? names[(int)index] : null;
    }

    /// <summary>Takes one online file (or, with no id, every online file) out of the table.</summary>
    public void RemoveShared(string? server = null, string? id = null)
    {
        lock (_gate)
        {
            bool any = false;
            for (int i = 1; i < _sources.Count; i++)
            {
                Source s = _sources[i];
                if (s.Shared && (server is null || string.Equals(s.Server, server, StringComparison.OrdinalIgnoreCase)) && (id is null || s.Tag == id))
                {
                    int source = i;
                    _events.RemoveAll(e => e.Source == source);
                    _sources[i] = new Source(string.Empty, string.Empty, DateTime.MinValue);
                    any = true;
                }
            }

            if (any)
            {
                Changed();
            }
        }
    }

    // ───────────────────────── saving ─────────────────────────

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _filePath = path;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(path)) is { } saved)
                {
                    Load(saved);
                }
                else
                {
                    _dirty = true; // keep the new tag
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // a damaged file starts empty
            }
        }

        Interlocked.Increment(ref _version);
        Interlocked.Increment(ref _lootVersion);
    }

    private void Load(StoreFile saved)
    {
        if (!string.IsNullOrWhiteSpace(saved.Tag))
        {
            _tag = saved.Tag;
        }

        if (saved.ReadRules >= ReadRules)
        {
            foreach (string key in saved.Scanned)
            {
                _scanned.Add(key);
            }
        }
        else
        {
            _dirty = true; // every log is read again under the new rules
        }

        bool reread = saved.ReadRules < 7; // 8 replaces only the servers where it removes something (RemoveDeaths)

        // Saved indexes are into the file's own name lists.
        int[] servers = saved.Servers.Select(_names.Server).ToArray();
        int[] zones = saved.Zones.Select(_names.Zone).ToArray();
        int[] mobs = saved.Mobs.Select(_names.Mob).ToArray();
        int[] items = saved.Items.Select(_names.Item).ToArray();
        int[] sources = new int[saved.Sources.Count + 1];
        for (int i = 0; i < saved.Sources.Count; i++)
        {
            SavedSource s = saved.Sources[i];
            sources[i + 1] = _sources.Count;
            _sources.Add(new Source(s.Tag, s.Server, s.ImportedUtc, s.Shared, s.Updated));
        }

        foreach (long[] e in saved.Events)
        {
            if (e.Length < 7 || e[2] < 0 || e[2] >= servers.Length || e[3] < 0 || e[3] >= zones.Length || e[4] < 0 || e[4] >= mobs.Length
                || e[6] < 0 || e[6] >= sources.Length)
            {
                continue;
            }

            if (Parsing.LogFileName.IsCopyOfServer(saved.Servers[(int)e[2]]))
            {
                _dirty = true; // read from a copied log before 1.32.1: the real log has them too
                continue;
            }

            if (e[6] == 0 && Parsing.DeathLines.IsEmote(saved.Mobs[(int)e[4]]))
            {
                _dirty = true; // "slain by" typed in an emote, before 1.34.1
                _replaceUploads.Add(servers[e[2]]);
                continue;
            }

            var kind = (EventKind)e[0];
            if (kind is not (EventKind.Kill or EventKind.Drop or EventKind.Coin) || (kind == EventKind.Coin && (e[5] <= 0 || e[5] > int.MaxValue)))
            {
                continue;
            }

            int item = kind == EventKind.Coin ? (int)e[5] : kind == EventKind.Drop && e[5] >= 0 && e[5] < items.Length ? items[e[5]] : -1;
            if (kind == EventKind.Drop && (item < 0 || IsJunkItem(_names.ItemName(item))))
            {
                _dirty |= item >= 0; // "a" or "2", saved before names were checked
                continue;
            }

            int source = sources[e[6]];
            int observer = source == OwnSource ? OwnObserver
                : ObserverFor((_sources[source].Shared ? SharedPrefix : "import:") + _sources[source].Tag);
            bool isUnchecked = kind == EventKind.Drop && source == OwnSource && (saved.ReadRules < 7 || (e.Length > 7 && e[7] == 1));
            _events.Add(new Event(kind, e[1], servers[e[2]], zones[e[3]], mobs[e[4]], item, observer, source, isUnchecked));
        }

        // Saved before 1.34.1: zones by their usual names, and kills without one where the mob is killed.
        _dirty |= saved.Zones.Any(z => ZoneNames.ForKill(z) != z.Trim());
        if (_names.FindZone(string.Empty) is >= 0 and var none && _events.Any(e => e.Source == OwnSource && e.Zone == none))
        {
            Compact();
            _dirty = true;
        }

        foreach (SavedUpload u in saved.Uploads)
        {
            _uploads.Add((_names.Server(u.Server), u.At, u.Through));
        }

        foreach (string server in saved.UploadAll)
        {
            _uploadAll.Add(_names.Server(server));
        }

        // Logs read again under new rules: what was shared before is replaced by the next upload (once the logs are read again).
        foreach (string server in saved.ReplaceUploads.Concat(reread ? saved.Uploads.Select(u => u.Server) : Enumerable.Empty<string>()))
        {
            _replaceUploads.Add(_names.Server(server));
        }

        foreach (SavedMerged m in saved.Merged)
        {
            try
            {
                if (ParseMerged(m.Gzip) is { } parsed)
                {
                    LoadMergedLocked(m.Server, m.Updated, m.Players, m.Gzip, parsed);
                }
            }
            catch (InvalidDataException)
            {
                // a damaged copy is fetched again
            }
        }
    }

    /// <summary>Writes the file when anything changed since the last write.</summary>
    public void Flush()
    {
        string json;
        string path;
        lock (_gate)
        {
            if (!_dirty || _filePath is null)
            {
                return;
            }

            _dirty = false;
            path = _filePath;
            Compact();
            var file = new StoreFile { Tag = _tag, ReadRules = ReadRules, Scanned = _scanned.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList() };
            file.Servers.AddRange(_names.Servers);
            file.Zones.AddRange(_names.Zones);
            file.Mobs.AddRange(_names.Mobs);
            file.Items.AddRange(_names.Items);
            var sourceIndex = new Dictionary<int, int> { [OwnSource] = 0 };
            for (int i = 1; i < _sources.Count; i++)
            {
                if (_sources[i].Tag.Length > 0)
                {
                    sourceIndex[i] = file.Sources.Count + 1;
                    file.Sources.Add(new SavedSource
                    {
                        Tag = _sources[i].Tag, Server = _sources[i].Server, ImportedUtc = _sources[i].ImportedUtc,
                        Shared = _sources[i].Shared, Updated = _sources[i].Updated,
                    });
                }
            }

            foreach (Event e in _events)
            {
                if (sourceIndex.TryGetValue(e.Source, out int source))
                {
                    file.Events.Add(e.Unchecked
                        ? new[] { (long)e.Kind, e.Time, e.Server, e.Zone, e.Mob, e.Item, source, 1 }
                        : new[] { (long)e.Kind, e.Time, e.Server, e.Zone, e.Mob, e.Item, source });
                }
            }

            foreach ((int server, long at, long through) in _uploads)
            {
                file.Uploads.Add(new SavedUpload { Server = _names.ServerName(server), At = at, Through = through });
            }

            file.UploadAll.AddRange(_uploadAll.Select(_names.ServerName));
            file.ReplaceUploads.AddRange(_replaceUploads.Select(_names.ServerName));

            foreach ((int server, Merged m) in _merged)
            {
                file.Merged.Add(new SavedMerged { Server = _names.ServerName(server), Updated = m.Updated, Players = m.Players, Gzip = m.Gzip });
            }

            json = JsonSerializer.Serialize(file);
        }

        try
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _dirty = true; // try again next time
            }
        }
    }

    private void Changed(bool loot = true)
    {
        _dirty = true;
        Interlocked.Increment(ref _version);
        if (loot)
        {
            Interlocked.Increment(ref _lootVersion);
        }
    }

    private int ObserverFor(string key)
    {
        if (!_observerIndex.TryGetValue(key, out int index))
        {
            _observerIndex[key] = index = _observers.Count;
            _observers.Add(key);
        }

        return index;
    }

    private static string LogKey(string character, string server) => character + "|" + server;

    /// <summary>The key a character's live log is read under (see <see cref="ScanLog(string, string, string, string, DateTime?, CancellationToken)"/>).</summary>
    public static string LogKeyFor(string character, string server) => LogKey(character, server);

    private static long ToUnix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    // ───────────────────────── types ─────────────────────────

    private enum EventKind : byte
    {
        Kill = 0,
        Drop = 1,

        /// <summary>Coin from a corpse nobody shared; the event's Item holds the copper.</summary>
        Coin = 2,
    }

    /// <summary>
    /// A kill or a drop, seen by one log (observer) of this PC or of an imported file (source). Item is -1 for kills. Unchecked: a drop
    /// saved by a version that still guessed some, and that no log has named since.
    /// </summary>
    private readonly record struct Event(EventKind Kind, long Time, int Server, int Zone, int Mob, int Item, int Observer, int Source,
        bool Unchecked = false);

    /// <summary>Where events came from: this PC (0), an imported file, or a file shared online (Tag is then its id).</summary>
    private sealed record Source(string Tag, string Server, DateTime ImportedUtc, bool Shared = false, long Updated = 0);

    /// <summary>What one log is in the middle of: kills just made and coin waiting for its kill line.</summary>
    private sealed class LogState(string character, string server)
    {
        public string Character { get; } = character;

        public string Server { get; } = server;

        public List<(long Time, int Mob, int Zone)> Kills { get; } = new();

        /// <summary>Drops a player left on a corpse, while someone else may still loot them.</summary>
        public List<(Event Drop, string Looter)> Left { get; } = new();

        /// <summary>Unsplit coin waiting for its kill line (time, copper).</summary>
        public List<(long Time, long Copper)> Coin { get; } = new();

        /// <summary>Items rolled on or refused in the log being read: where an old version may have guessed the mob. Null for live lines.</summary>
        public List<(int Server, int Item, long Time)>? Guesses { get; init; }

        /// <summary>Players' deaths in the log being read, which older versions counted as kills; null for live lines.</summary>
        public List<(int Server, int Mob, long Time)>? Deaths { get; init; }
    }

    /// <summary>Server, zone, mob and item names, each kept once (compared without regard to capitals).</summary>
    private sealed class Names
    {
        private readonly NameList _servers = new(), _zones = new(), _mobs = new(), _items = new();

        public IReadOnlyList<string> Servers => _servers.All;

        public IReadOnlyList<string> Zones => _zones.All;

        public IReadOnlyList<string> Mobs => _mobs.All;

        public IReadOnlyList<string> Items => _items.All;

        public int Server(string name) => _servers.Index(name.ToLowerInvariant());

        public int FindServer(string name) => _servers.Find(name);

        // By its usual name; a zone nothing is fought in is no zone.
        public int Zone(string name) => _zones.Index(ZoneNames.ForKill(name));

        public int FindZone(string name) => _zones.Find(ZoneNames.ForKill(name));

        public int Mob(string name) => _mobs.Index(name, preferLower: true);

        public int Item(string name) => _items.Index(name);

        public string ServerName(int id) => _servers.All[id];

        public string ZoneName(int id) => _zones.All[id];

        public string MobName(int id) => _mobs.All[id];

        public string ItemName(int id) => _items.All[id];
    }

    private sealed class NameList
    {
        private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);

        public List<string> All { get; } = new();

        public int Find(string name) => _index.TryGetValue(name.Trim(), out int index) ? index : -1;

        /// <summary>
        /// The name's index. For mobs, "orc pawn" (as a corpse line writes it) is kept over "Orc pawn" (the start of a kill line), and
        /// "A decaying skeleton" is shown as "a decaying skeleton".
        /// </summary>
        public int Index(string name, bool preferLower = false)
        {
            string text = name.Trim();
            if (preferLower && (text.StartsWith("A ", StringComparison.Ordinal) || text.StartsWith("An ", StringComparison.Ordinal)))
            {
                text = char.ToLowerInvariant(text[0]) + text[1..];
            }

            if (_index.TryGetValue(text, out int index))
            {
                if (preferLower && All[index].Length > 0 && text.Length > 0 && char.IsUpper(All[index][0]) && char.IsLower(text[0]))
                {
                    All[index] = text;
                }

                return index;
            }

            _index[text] = index = All.Count;
            All.Add(text);
            return index;
        }
    }

    /// <summary>The drops file passed between players.</summary>
    public sealed class DropFile
    {
        public string Format { get; set; } = string.Empty;

        public int Version { get; set; }

        public string Tag { get; set; } = string.Empty;

        public string Server { get; set; } = string.Empty;

        public DateTime ExportedUtc { get; set; }

        public List<string> Zones { get; set; } = new();

        public List<string> Mobs { get; set; } = new();

        public List<string> Items { get; set; } = new();

        /// <summary>[unix time, zone, mob]</summary>
        public List<long[]> Kills { get; set; } = new();

        /// <summary>[unix time, zone, mob, item]</summary>
        public List<long[]> Drops { get; set; } = new();

        /// <summary>[unix time, zone, mob, copper]: coin from a corpse nobody shared.</summary>
        public List<long[]> Coin { get; set; } = new();
    }

    public sealed class SavedSource
    {
        public string Tag { get; set; } = string.Empty;

        public string Server { get; set; } = string.Empty;

        public DateTime ImportedUtc { get; set; }

        /// <summary>True for a file shared online; Tag is then its id.</summary>
        public bool Shared { get; set; }

        /// <summary>For a file shared online, the upload time it had (unix seconds).</summary>
        public long Updated { get; set; }
    }

    /// <summary>drops.json: the tag, which logs were read, the names, imported files, and every event.</summary>
    public sealed class StoreFile
    {
        public string Tag { get; set; } = string.Empty;

        public List<string> Scanned { get; set; } = new();

        /// <summary>The <see cref="ReadRules"/> the logs were read under.</summary>
        public int ReadRules { get; set; }

        public List<string> Servers { get; set; } = new();

        public List<string> Zones { get; set; } = new();

        public List<string> Mobs { get; set; } = new();

        public List<string> Items { get; set; } = new();

        public List<SavedSource> Sources { get; set; } = new();

        /// <summary>[kind, unix time, server, zone, mob, item, source]</summary>
        public List<long[]> Events { get; set; } = new();

        /// <summary>This PC's uploads to the shared table: when, and up to which event time.</summary>
        public List<SavedUpload> Uploads { get; set; } = new();

        /// <summary>Servers whose next upload sends their whole history (a log with older drops was read).</summary>
        public List<string> UploadAll { get; set; } = new();

        /// <summary>Servers whose next upload replaces what this PC shared there before.</summary>
        public List<string> ReplaceUploads { get; set; } = new();

        /// <summary>The merged shared table of each server, as downloaded.</summary>
        public List<SavedMerged> Merged { get; set; } = new();
    }

    public sealed class SavedUpload
    {
        public string Server { get; set; } = string.Empty;

        /// <summary>When it was uploaded (unix seconds).</summary>
        public long At { get; set; }

        /// <summary>The time of the newest event in it (unix seconds).</summary>
        public long Through { get; set; }
    }

    public sealed class SavedMerged
    {
        public string Server { get; set; } = string.Empty;

        public long Updated { get; set; }

        public int Players { get; set; }

        public byte[] Gzip { get; set; } = Array.Empty<byte>();
    }
}
