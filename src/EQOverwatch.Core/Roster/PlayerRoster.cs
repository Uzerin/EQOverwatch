using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.Core.Roster;

/// <summary>
/// The players and pets the app is sure about, kept per server. A name enters the roster when it shows up in a /who list (with its
/// class and level) or when a pet answers <c>/pet leader</c> ("My leader is Oodles.") - that proves the owner is a player and links
/// the pet to them. Everything is learned on the server of the log that saw the line, so a character with the same name on another
/// server is a different entry. The DPS tracker uses it to tell players from NPCs, to put pet damage on the owner's row, and the
/// Class column reads it.
/// <para>
/// Lookups with a server read that server's entry (or an old entry saved before servers were kept). Lookups without a server read
/// the entry seen most recently on any server.
/// </para>
/// <para>
/// Thread-safe. <see cref="Changed"/> fires on whichever thread learned something, so handlers must marshal to the UI themselves.
/// </para>
/// </summary>
public sealed class PlayerRoster : ITriggerLineSink
{
    /// <summary>Players and pets not seen for this long are forgotten, except your own characters and their pets.</summary>
    public static readonly TimeSpan Forget = TimeSpan.FromDays(60);

    /// <summary>The highest level a player can be.</summary>
    public const int MaxLevel = 130;

    /// <summary>What the Class column shows for a pet.</summary>
    public const string PetLabel = "Pet";

    private readonly object _gate = new();
    private readonly record struct PlayerInfo(string Class, int Level, long Seen, DateTime Day, ClassMark[]? History = null, ClassBlock[]? Blocks = null);

    /// <summary>"<see cref="Class"/> from <see cref="At"/> (UTC) on", until the next mark. <see cref="Manual"/> when you added it.</summary>
    private readonly record struct ClassMark(DateTime At, string Class, bool Manual = false);

    /// <summary>A log class you removed: sightings of <see cref="Class"/> from <see cref="From"/> to before <see cref="To"/> (UTC) are ignored.</summary>
    private readonly record struct ClassBlock(DateTime From, DateTime To, string Class)
    {
        public bool Covers(DateTime at, string cls) => cls == Class && at >= From && at < To;
    }

    private readonly record struct PetInfo(string Owner, long Seen, DateTime Day);

    /// <summary>The time now in UTC (tests set their own).</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Today's date for "last seen" (tests set their own clock).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    private DateTime Today => Clock().Date;

    private static DateTime Later(DateTime a, DateTime b) => a >= b ? a : b;

    /// <summary>A log time (local wall clock) or a UTC time, as UTC.</summary>
    private static DateTime ToUtc(DateTime t) => t.Kind == DateTimeKind.Utc ? t : DateTime.SpecifyKind(t, DateTimeKind.Local).ToUniversalTime();

    /// <summary>
    /// The history with "<paramref name="cls"/> at <paramref name="at"/>" in it (the same array when it already says so). Sightings arrive
    /// in any order (logs are read again), so each goes where its time puts it, and a run of the same class keeps its earliest time.
    /// A change you added (<paramref name="manual"/>) is always listed, and a log sighting never removes one.
    /// </summary>
    private static ClassMark[]? AddMark(ClassMark[]? history, DateTime at, string cls, bool manual = false)
    {
        var list = history?.ToList() ?? new List<ClassMark>();
        int before = list.FindLastIndex(m => m.At <= at);
        if (manual)
        {
            if (before >= 0 && list[before].At == at && list[before].Class == cls)
            {
                if (list[before].Manual)
                {
                    return history;
                }

                list[before] = new ClassMark(at, cls, true);
                return list.ToArray();
            }
        }
        else if (before >= 0 && list[before].Class == cls)
        {
            return history;
        }
        else if (before < 0 && list.Count > 0 && list[0].Class == cls && !list[0].Manual)
        {
            list[0] = new ClassMark(at, cls); // the same class, seen earlier
            return list.ToArray();
        }

        list.Insert(before + 1, new ClassMark(at, cls, manual));
        if (before + 2 < list.Count && list[before + 2].Class == cls && !list[before + 2].Manual)
        {
            list.RemoveAt(before + 2); // the next run was the same class: it starts here now
        }

        return list.ToArray();
    }

    /// <summary>A class seen in a log, unless you removed that class for that time.</summary>
    private static ClassMark[]? AddLogMark(PlayerInfo info, DateTime at, string cls) =>
        info.Blocks?.Any(b => b.Covers(at, cls)) == true ? info.History : AddMark(info.History, at, cls);

    /// <summary>The class at <paramref name="at"/>: the mark before it, or the earliest one for a time before any sighting.</summary>
    private static string ClassAt(PlayerInfo info, DateTime? at)
    {
        if (info.History is not { Length: > 0 } history || at is not { } when)
        {
            return info.Class;
        }

        DateTime utc = ToUtc(when);
        int index = Array.FindLastIndex(history, m => m.At <= utc);
        return history[Math.Max(0, index)].Class;
    }

    private readonly Dictionary<RosterKey, PlayerInfo> _players = new(RosterKey.Comparer); // class "" and level 0 when unknown
    private readonly Dictionary<RosterKey, PetInfo> _pets = new(RosterKey.Comparer);       // pet -> owner (same server)

    // The server each name was seen on most recently, for lookups that do not say which server.
    private readonly Dictionary<string, string> _latestPlayerServer = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _latestPetServer = new(StringComparer.Ordinal);
    private long _seen;

    /// <summary>When true (the default), the DPS tracker counts a pet's damage under its owner.</summary>
    public bool MergePetDamage { get; set; } = true;

    /// <summary>Raised after the roster changed (a new player, class or pet, or a removal).</summary>
    public event Action? Changed;

    public int PlayerCount
    {
        get
        {
            lock (_gate)
            {
                return _players.Count;
            }
        }
    }

    public int PetCount
    {
        get
        {
            lock (_gate)
            {
                return _pets.Count;
            }
        }
    }

    public bool IsVerifiedPlayer(string name) => IsVerifiedPlayer(name, null);

    public bool IsVerifiedPlayer(string name, string? server)
    {
        lock (_gate)
        {
            return FindPlayerLocked(name, server, out _, out _);
        }
    }

    public bool IsPet(string name) => IsPet(name, null);

    public bool IsPet(string name, string? server)
    {
        lock (_gate)
        {
            return FindPetLocked(name, server, out _);
        }
    }

    public bool TryGetOwner(string pet, out string owner) => TryGetOwner(pet, null, out owner);

    public bool TryGetOwner(string pet, string? server, out string owner)
    {
        lock (_gate)
        {
            if (FindPetLocked(pet, server, out PetInfo info))
            {
                owner = info.Owner;
                return true;
            }

            owner = string.Empty;
            return false;
        }
    }

    /// <summary>The player's class name ("Shadow Knight"), or empty when unknown.</summary>
    public string GetClass(string name) => GetClass(name, null);

    /// <summary>The player's class name on <paramref name="server"/> (any server when empty), or empty when unknown.</summary>
    public string GetClass(string name, string? server)
    {
        lock (_gate)
        {
            return FindPlayerLocked(name, server, out _, out PlayerInfo info) ? info.Class : string.Empty;
        }
    }

    /// <summary>The player's level, or 0 when it has not been seen.</summary>
    public int GetLevel(string name) => GetLevel(name, null);

    /// <summary>The player's level on <paramref name="server"/> (any server when empty), or 0 when it has not been seen.</summary>
    public int GetLevel(string name, string? server)
    {
        lock (_gate)
        {
            return FindPlayerLocked(name, server, out _, out PlayerInfo info) ? info.Level : 0;
        }
    }

    /// <summary>The server the player was seen on most recently, or empty when unknown.</summary>
    public string GetLatestServer(string name)
    {
        lock (_gate)
        {
            return _latestPlayerServer.GetValueOrDefault(name?.Trim() ?? string.Empty, string.Empty);
        }
    }

    /// <summary>What the Class column shows: "SHD" for a known class, "Pet" for a pet, otherwise empty.</summary>
    public string GetClassLabel(string name) => GetClassLabel(name, null);

    /// <summary>The Class column for a name on <paramref name="server"/> (any server when empty).</summary>
    public string GetClassLabel(string name, string? server) => GetClassLabel(name, server, null);

    /// <summary>The Class column for a name on a server at a time (a fight's start): the class the player had then.</summary>
    public string GetClassLabel(string name, string? server, DateTime? at)
    {
        lock (_gate)
        {
            if (FindPlayerLocked(name, server, out _, out PlayerInfo info))
            {
                return EqClass.Abbreviate(ClassAt(info, at));
            }

            return FindPetLocked(name, server, out _) ? PetLabel : string.Empty;
        }
    }

    /// <summary>Remembers a player (and their class and level when given). Returns true when something changed.</summary>
    /// <param name="ownLevel">True when the level is from the character's own log as it is now: it may be lower than the known one.</param>
    public bool LearnPlayer(string name, string? className = null, int level = 0, string? server = null, DateTime? classAt = null, bool ownLevel = false)
    {
        bool changed;
        lock (_gate)
        {
            changed = LearnPlayerLocked(name, className, level, server, lostLevel: ownLevel, classAt: classAt);
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>A player's class changes on <paramref name="server"/>, oldest first (times in UTC).</summary>
    public IReadOnlyList<ClassChange> GetClassHistory(string name, string? server)
    {
        lock (_gate)
        {
            var key = new RosterKey(Clean(server), name?.Trim() ?? string.Empty);
            return _players.TryGetValue(key, out PlayerInfo info) && info.History is { } history
                ? history.Select(m => new ClassChange(m.At, m.Class, m.Manual)).ToArray()
                : Array.Empty<ClassChange>();
        }
    }

    /// <summary>
    /// Adds a class change you made by hand: <paramref name="className"/> from <paramref name="at"/> on. Adds the player when the roster
    /// does not have them yet. Log sightings never remove it. True when the history changed.
    /// </summary>
    public bool AddClassChange(string name, string? server, DateTime at, string className)
    {
        if (!EqClass.TryNormalize(className, out string cls) || !PlayerNameHeuristic.CouldBePlayer(name?.Trim() ?? string.Empty))
        {
            return false;
        }

        bool changed;
        lock (_gate)
        {
            var key = new RosterKey(Clean(server), name!.Trim());
            if (!_players.TryGetValue(key, out PlayerInfo info))
            {
                if (_pets.ContainsKey(key))
                {
                    return false;
                }

                info = new PlayerInfo(string.Empty, 0, NextSeen(0), Today);
                MarkLatestPlayer(key.Name, key.Server);
            }

            DateTime utc = ToUtc(at);
            ClassMark[]? history = AddMark(info.History, utc, cls, manual: true);
            ClassBlock[]? blocks = info.Blocks?.Where(b => !b.Covers(utc, cls)).ToArray();
            changed = !ReferenceEquals(history, info.History) || !_players.ContainsKey(key);
            _players[key] = info with { History = history, Class = history![^1].Class, Blocks = blocks is { Length: > 0 } ? blocks : null };
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>
    /// Removes one class change. A change read from a log stays removed: the same class seen in the logs again during the time it covered
    /// (up to the next change, or up to now for the newest one) is ignored. True when it was found.
    /// </summary>
    public bool RemoveClassChange(string name, string? server, DateTime atUtc, string className)
    {
        lock (_gate)
        {
            var key = new RosterKey(Clean(server), name?.Trim() ?? string.Empty);
            if (!_players.TryGetValue(key, out PlayerInfo info) || info.History is not { } history)
            {
                return false;
            }

            DateTime at = atUtc.Kind == DateTimeKind.Utc ? atUtc : DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
            int index = Array.FindIndex(history, m => m.At == at && m.Class == className);
            if (index < 0)
            {
                return false;
            }

            ClassMark mark = history[index];
            ClassBlock[]? blocks = info.Blocks;
            if (!mark.Manual)
            {
                // Until the next change, or until now for the newest one: a sighting after today is new information.
                DateTime to = index + 1 < history.Length ? history[index + 1].At : Later(UtcNow(), mark.At.AddTicks(1));
                blocks = (blocks ?? Array.Empty<ClassBlock>()).Append(new ClassBlock(mark.At, to, mark.Class)).ToArray();
            }

            ClassMark[] left = history.Where((_, i) => i != index).ToArray();
            _players[key] = info with
            {
                History = left.Length > 0 ? left : null,
                Class = left.Length > 0 ? left[^1].Class : info.Class,
                Blocks = blocks,
            };
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Adds a dated class sighting from old history (a /who line or a persona switch read again) to a player already in the roster,
    /// without counting as seeing them now. True when the class history changed.
    /// </summary>
    public bool LearnClassAt(string name, string? className, string? server, DateTime at)
    {
        if (!EqClass.TryNormalize(className, out string cls))
        {
            return false;
        }

        bool changed = false;
        lock (_gate)
        {
            var key = new RosterKey(Clean(server), name?.Trim() ?? string.Empty);
            if (_players.TryGetValue(key, out PlayerInfo info))
            {
                ClassMark[]? history = AddLogMark(info, ToUtc(at), cls);
                if (!ReferenceEquals(history, info.History))
                {
                    _players[key] = info with { History = history, Class = history![^1].Class };
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>Raises <see cref="Changed"/> (after a batch of <see cref="LearnClassAt"/>).</summary>
    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Remembers the players of a guild or raid roster dump on <paramref name="server"/>. A dump can be older than a /who, so a level
    /// already seen higher is kept. One <see cref="Changed"/> for the batch. Returns how many entries changed.
    /// </summary>
    public int LearnFromDump(IEnumerable<(string Name, string Class, int Level)> players, string? server) =>
        LearnFromDump(players.Select(p => (p.Name, p.Class, p.Level, (DateTime?)null)), server);

    /// <summary>Like the other overload, with the day each player was last on (a guild dump's last-on date; null for today).</summary>
    public int LearnFromDump(IEnumerable<(string Name, string Class, int Level, DateTime? LastOn)> players, string? server) =>
        LearnFromDump(players, server, taken: null);

    /// <summary>Like the other overloads, with when the dump was taken: it says each class from then on.</summary>
    public int LearnFromDump(IEnumerable<(string Name, string Class, int Level, DateTime? LastOn)> players, string? server, DateTime? taken)
    {
        int changed = 0;
        lock (_gate)
        {
            foreach ((string name, string className, int level, DateTime? lastOn) in players)
            {
                int keep = level;
                if (_players.TryGetValue(new RosterKey(Clean(server), name?.Trim() ?? string.Empty), out PlayerInfo existing) && existing.Level > level)
                {
                    keep = existing.Level;
                }

                if (LearnPlayerLocked(name, className, keep, server, day: lastOn?.Date, classAt: taken))
                {
                    changed++;
                }
            }
        }

        if (changed > 0)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>A pet was linked to a (new) owner: pet, owner, server and when the line was written (null: now). Raised on the reading thread.</summary>
    public event Action<string, string, string, DateTime?>? PetLearned;

    /// <summary>Links a pet to its owner, who becomes a verified player on the same server. Returns true when something changed.</summary>
    /// <param name="pet">The pet's name.</param>
    /// <param name="owner">Its owner.</param>
    /// <param name="server">The server of the log that said so.</param>
    /// <param name="at">When the line was written (null: now).</param>
    public bool LearnPet(string pet, string owner, string? server = null, DateTime? at = null)
    {
        bool changed;
        lock (_gate)
        {
            changed = LearnPetLocked(pet, owner, server);
        }

        if (changed)
        {
            PetLearned?.Invoke(pet.Trim(), owner.Trim(), Clean(server), at);
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>Forgets a player and every pet linked to them, on <paramref name="server"/> or on every server when it is null.</summary>
    public bool ForgetPlayer(string name, string? server = null)
    {
        bool changed = false;
        lock (_gate)
        {
            foreach (RosterKey key in _players.Keys.Where(k => k.Name == name && Matches(k.Server, server)).ToList())
            {
                _players.Remove(key);
                changed = true;
            }

            foreach (KeyValuePair<RosterKey, PetInfo> pet in _pets.Where(p => p.Value.Owner == name && Matches(p.Key.Server, server)).ToList())
            {
                _pets.Remove(pet.Key);
                changed = true;
            }

            RebuildLatestLocked();
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>Forgets a pet, on <paramref name="server"/> or on every server when it is null.</summary>
    public bool ForgetPet(string pet, string? server = null)
    {
        bool changed = false;
        lock (_gate)
        {
            foreach (RosterKey key in _pets.Keys.Where(k => k.Name == pet && Matches(k.Server, server)).ToList())
            {
                _pets.Remove(key);
                changed = true;
            }

            RebuildLatestLocked();
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>Forgets every pet, leaving the players alone. Returns how many pets were forgotten.</summary>
    public int ForgetAllPets()
    {
        int count;
        lock (_gate)
        {
            count = _pets.Count;
            _pets.Clear();
            _latestPetServer.Clear();
        }

        if (count > 0)
        {
            Changed?.Invoke();
        }

        return count;
    }

    public void Clear()
    {
        bool changed;
        lock (_gate)
        {
            changed = _players.Count > 0 || _pets.Count > 0;
            _players.Clear();
            _pets.Clear();
            _latestPlayerServer.Clear();
            _latestPetServer.Clear();
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Reads a log message; true when it taught the roster something new.</summary>
    public bool Observe(ReadOnlySpan<char> message) => Observe(message, null);

    /// <summary>Reads a log message from a log on <paramref name="server"/>; true when it taught the roster something new.</summary>
    public bool Observe(ReadOnlySpan<char> message, string? server) => Observe(message, server, null);

    /// <summary>Like the other overload, with when the line was written (a /who class is dated by it).</summary>
    public bool Observe(ReadOnlySpan<char> message, string? server, DateTime? at)
    {
        if (!RosterLineParser.TryParse(message, out RosterObservation observation))
        {
            return false;
        }

        return observation.Kind == RosterObservationKind.Pet
            ? LearnPet(observation.Name, observation.Owner, server, at)
            : LearnPlayer(observation.Name, observation.Class, observation.Level, server, at);
    }

    /// <summary>Every trigger-enabled log's lines arrive here: /who and /pet leader lines, and the log owner's level-ups.</summary>
    void ITriggerLineSink.OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        ((ITriggerLineSink)this).OnLine(characterName, string.Empty, message, receivedUtc);

    void ITriggerLineSink.OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        // Your own live /who shows the level you have now, also when it is lower.
        if (message.Length > 0 && message[0] == '[' && RosterLineParser.TryParse(message, out RosterObservation own)
            && own.Kind != RosterObservationKind.Pet && own.Level > 0 && own.Name.Equals(characterName, StringComparison.OrdinalIgnoreCase))
        {
            LearnPlayer(own.Name, own.Class, own.Level, serverName, receivedUtc, ownLevel: true);
            return;
        }

        if (Observe(message, serverName, receivedUtc))
        {
            return;
        }

        if (RosterLineParser.TryParseLevelUp(message, out int level))
        {
            LearnPlayer(characterName, null, level, serverName);
        }
        else if (RosterLineParser.TryParseLevelLoss(message, out int lowered))
        {
            LearnPlayer(characterName, null, lowered, serverName, ownLevel: true);
        }
    }

    /// <summary>
    /// Files entries saved before servers were kept (server empty) under the server <paramref name="serverFor"/> gives for the name.
    /// An entry the server already has keeps the newer data. Returns true when something moved.
    /// </summary>
    public bool AssignLegacyServers(Func<string, string?> serverFor)
    {
        ArgumentNullException.ThrowIfNull(serverFor);
        bool changed = false;
        lock (_gate)
        {
            foreach (KeyValuePair<RosterKey, PlayerInfo> old in _players.Where(p => p.Key.Server.Length == 0).ToList())
            {
                string server = serverFor(old.Key.Name)?.Trim() ?? string.Empty;
                if (server.Length == 0)
                {
                    continue;
                }

                _players.Remove(old.Key);
                var key = new RosterKey(server, old.Key.Name);
                if (_players.TryGetValue(key, out PlayerInfo existing))
                {
                    ClassMark[]? history = existing.History;
                    foreach (ClassMark mark in old.Value.History ?? Array.Empty<ClassMark>())
                    {
                        history = AddMark(history, mark.At, mark.Class, mark.Manual);
                    }

                    ClassBlock[]? blocks = existing.Blocks is null ? old.Value.Blocks
                        : old.Value.Blocks is null ? existing.Blocks : existing.Blocks.Concat(old.Value.Blocks).ToArray();
                    _players[key] = new PlayerInfo(
                        history is { Length: > 0 } ? history[^1].Class : existing.Class.Length > 0 ? existing.Class : old.Value.Class,
                        existing.Level > 0 ? existing.Level : old.Value.Level,
                        Math.Max(existing.Seen, old.Value.Seen),
                        Later(existing.Day, old.Value.Day),
                        history,
                        blocks);
                }
                else
                {
                    _players[key] = old.Value;
                }

                changed = true;
            }

            foreach (KeyValuePair<RosterKey, PetInfo> old in _pets.Where(p => p.Key.Server.Length == 0).ToList())
            {
                string server = serverFor(old.Value.Owner)?.Trim() ?? string.Empty;
                if (server.Length == 0)
                {
                    continue;
                }

                _pets.Remove(old.Key);
                var key = new RosterKey(server, old.Key.Name);
                if (!_pets.ContainsKey(key) && !_players.ContainsKey(key))
                {
                    _pets[key] = old.Value;
                }

                changed = true;
            }

            if (changed)
            {
                RebuildLatestLocked();
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        return changed;
    }

    /// <summary>A player or pet (by name) fought on <paramref name="day"/>: its last-seen day moves up. Changes nothing else.</summary>
    public void Touch(string name, string? server, DateTime day)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        day = day.Date;
        var key = new RosterKey(Clean(server), name);
        lock (_gate)
        {
            if (_players.TryGetValue(key, out PlayerInfo player) && player.Day < day)
            {
                _players[key] = player with { Day = day };
            }
            else if (_pets.TryGetValue(key, out PetInfo pet) && pet.Day < day)
            {
                _pets[key] = pet with { Day = day };
            }
        }
    }

    /// <summary>
    /// Forgets players and pets not seen for <see cref="Forget"/>. <paramref name="keep"/> (name, server) protects your own characters,
    /// and a pet of a kept player is kept too. Returns how many were removed.
    /// </summary>
    public int ForgetUnseen(Func<string, string, bool> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        DateTime cutoff = Today - Forget;
        int removed = 0;
        lock (_gate)
        {
            foreach (RosterKey key in _players.Where(p => p.Value.Day < cutoff && !keep(p.Key.Name, p.Key.Server)).Select(p => p.Key).ToList())
            {
                _players.Remove(key);
                removed++;
            }

            foreach (RosterKey key in _pets.Where(p => p.Value.Day < cutoff && !keep(p.Value.Owner, p.Key.Server)).Select(p => p.Key).ToList())
            {
                _pets.Remove(key);
                removed++;
            }

            if (removed > 0)
            {
                RebuildLatestLocked();
            }
        }

        if (removed > 0)
        {
            Changed?.Invoke();
        }

        return removed;
    }

    // ─────────────────────────── persistence ───────────────────────────

    /// <summary>Replaces the roster with saved data. Raises no event. Invalid and duplicate entries are dropped.</summary>
    public void Load(RosterSettings? saved)
    {
        lock (_gate)
        {
            _players.Clear();
            _pets.Clear();
            _latestPlayerServer.Clear();
            _latestPetServer.Clear();
            _seen = 0;
            MergePetDamage = saved?.MergePetDamage ?? true;

            foreach (RosterPlayerEntry? entry in saved?.Players ?? new List<RosterPlayerEntry>())
            {
                if (entry is not null)
                {
                    LearnPlayerLocked(entry.Name, entry.Class, entry.Level, entry.Server, entry.Seen, entry.LastSeen?.Date);
                    var key = new RosterKey(Clean(entry.Server), entry.Name?.Trim() ?? string.Empty);
                    if (entry.ClassHistory is { Count: > 0 } marks && _players.TryGetValue(key, out PlayerInfo loaded))
                    {
                        ClassMark[]? history = null;
                        foreach (RosterClassMark mark in marks.Where(m => EqClass.TryNormalize(m.Class, out _)))
                        {
                            EqClass.TryNormalize(mark.Class, out string cls);
                            history = AddMark(history, DateTime.SpecifyKind(mark.At, DateTimeKind.Utc), cls, mark.Manual);
                        }

                        _players[key] = history is null ? loaded : loaded with { History = history, Class = history[^1].Class };
                    }

                    if (entry.ClassBlocks is { Count: > 0 } removed && _players.TryGetValue(key, out PlayerInfo blocked))
                    {
                        ClassBlock[] blocks = removed
                            .Where(b => EqClass.TryNormalize(b.Class, out _))
                            .Select(b =>
                            {
                                EqClass.TryNormalize(b.Class, out string cls);
                                return new ClassBlock(DateTime.SpecifyKind(b.From, DateTimeKind.Utc),
                                    b.To is { } to ? DateTime.SpecifyKind(to, DateTimeKind.Utc) : DateTime.MaxValue, cls);
                            })
                            .ToArray();
                        _players[key] = blocked with { Blocks = blocks.Length > 0 ? blocks : null };
                    }
                }
            }

            foreach (RosterPetEntry? entry in saved?.Pets ?? new List<RosterPetEntry>())
            {
                if (entry is not null)
                {
                    LearnPetLocked(entry.Pet, entry.Owner, entry.Server, entry.Seen, entry.LastSeen?.Date);
                }
            }
        }
    }

    public RosterSettings ToSettings()
    {
        lock (_gate)
        {
            return new RosterSettings
            {
                MergePetDamage = MergePetDamage,
                Players = _players
                    .OrderBy(p => p.Key.Name, StringComparer.Ordinal)
                    .ThenBy(p => p.Key.Server, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new RosterPlayerEntry { Name = p.Key.Name, Server = p.Key.Server, Class = p.Value.Class, Level = p.Value.Level, Seen = p.Value.Seen, LastSeen = p.Value.Day,
                        ClassHistory = p.Value.History?.Select(m => new RosterClassMark { At = m.At, Class = m.Class, Manual = m.Manual }).ToList(),
                        ClassBlocks = p.Value.Blocks?.Select(b => new RosterClassBlock
                            { From = b.From, To = b.To == DateTime.MaxValue ? null : b.To, Class = b.Class }).ToList() })
                    .ToList(),
                Pets = _pets
                    .OrderBy(p => p.Key.Name, StringComparer.Ordinal)
                    .ThenBy(p => p.Key.Server, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new RosterPetEntry { Pet = p.Key.Name, Owner = p.Value.Owner, Server = p.Key.Server, Seen = p.Value.Seen, LastSeen = p.Value.Day })
                    .ToList(),
            };
        }
    }

    /// <summary>Cleans loaded settings (used when the settings file is read).</summary>
    public static RosterSettings Sanitize(RosterSettings? saved)
    {
        var roster = new PlayerRoster();
        roster.Load(saved);
        return roster.ToSettings();
    }

    // ─────────────────────────── internals ───────────────────────────

    private static string Clean(string? server) => server?.Trim() ?? string.Empty;

    private static bool Matches(string entryServer, string? server) =>
        server is null || entryServer.Equals(server.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// With a server: that server's entry, or an entry saved before servers were kept. Without one: the entry seen most recently.
    /// </summary>
    private bool FindPlayerLocked(string? name, string? server, out RosterKey key, out PlayerInfo info)
    {
        name = name?.Trim() ?? string.Empty;
        server = Clean(server);
        if (server.Length > 0)
        {
            key = new RosterKey(server, name);
            if (_players.TryGetValue(key, out info))
            {
                return true;
            }

            key = new RosterKey(string.Empty, name);
            return _players.TryGetValue(key, out info);
        }

        if (_latestPlayerServer.TryGetValue(name, out string? latest))
        {
            key = new RosterKey(latest, name);
            return _players.TryGetValue(key, out info);
        }

        key = default;
        info = default;
        return false;
    }

    private bool FindPetLocked(string? name, string? server, out PetInfo info)
    {
        name = name?.Trim() ?? string.Empty;
        server = Clean(server);
        if (server.Length > 0)
        {
            return _pets.TryGetValue(new RosterKey(server, name), out info)
                || _pets.TryGetValue(new RosterKey(string.Empty, name), out info);
        }

        if (_latestPetServer.TryGetValue(name, out string? latest))
        {
            return _pets.TryGetValue(new RosterKey(latest, name), out info);
        }

        info = default;
        return false;
    }

    /// <param name="lostLevel">True only for the character's own "You LOST a level!" or /who: nothing else may lower a known level.</param>
    private bool LearnPlayerLocked(string? name, string? className, int level, string? server, long seen = 0, DateTime? day = null, bool lostLevel = false,
        DateTime? classAt = null)
    {
        name = name?.Trim() ?? string.Empty;
        server = Clean(server);
        var key = new RosterKey(server, name);
        if (!PlayerNameHeuristic.CouldBePlayer(name) || _pets.ContainsKey(key))
        {
            return false;
        }

        string normalized = EqClass.TryNormalize(className, out string known) ? known : string.Empty;
        level = level is >= 1 and <= MaxLevel ? level : 0;
        long stamp = NextSeen(seen);
        if (_players.TryGetValue(key, out PlayerInfo existing))
        {
            // A sighting without a class or level never wipes what is known, and levels only go up (old dings and /who lines are read
            // again, in any order, when logs are reloaded) unless the character's own log says it is lower now.
            int kept = level > 0 && (lostLevel || level > existing.Level) ? level : existing.Level;
            // A dated class goes into the history and the newest one is shown (logs are read again in any order, and a character can
            // change class); an undated one only stands in while nothing dated is known.
            ClassMark[]? history = existing.History;
            string cls = existing.Class;
            if (normalized.Length > 0)
            {
                if (classAt is { } at)
                {
                    history = AddLogMark(existing, ToUtc(at), normalized);
                    cls = history is { Length: > 0 } ? history[^1].Class : cls;
                }
                else if (history is not { Length: > 0 })
                {
                    cls = normalized;
                }
            }

            var merged = new PlayerInfo(cls, kept, existing.Seen, existing.Day, history, existing.Blocks);
            bool changed = merged != existing;
            _players[key] = merged with { Seen = stamp, Day = Later(existing.Day, day ?? Today) };
            MarkLatestPlayer(name, server);
            return changed;
        }

        _players[key] = new PlayerInfo(normalized, level, stamp, day ?? Today,
            normalized.Length > 0 && classAt is { } first ? new[] { new ClassMark(ToUtc(first), normalized) } : null);
        MarkLatestPlayer(name, server);
        return true;
    }

    private bool LearnPetLocked(string? pet, string? owner, string? server, long seen = 0, DateTime? day = null)
    {
        pet = pet?.Trim() ?? string.Empty;
        owner = owner?.Trim() ?? string.Empty;
        server = Clean(server);
        var key = new RosterKey(server, pet);

        // Someone already proven to be a player on this server is not a pet: this stops a chat line from turning a player into one.
        if (pet.Length == 0 || pet == owner || _players.ContainsKey(key) || !PlayerNameHeuristic.CouldBePlayer(owner))
        {
            return false;
        }

        long stamp = NextSeen(seen);
        bool changed = true;
        DateTime seenDay = day ?? Today;
        if (_pets.TryGetValue(key, out PetInfo current))
        {
            changed = current.Owner != owner;
            seenDay = Later(current.Day, seenDay);
        }

        _pets[key] = new PetInfo(owner, stamp, seenDay);
        _latestPetServer[pet] = server;
        LearnPlayerLocked(owner, null, 0, server, day: day);
        return changed;
    }

    private long NextSeen(long seen)
    {
        if (seen > 0)
        {
            _seen = Math.Max(_seen, seen);
            return seen;
        }

        return ++_seen;
    }

    /// <summary>Notes that <paramref name="name"/> was just seen on <paramref name="server"/>. An old entry without a server never hides one that has a server.</summary>
    private void MarkLatestPlayer(string name, string server)
    {
        if (!_latestPlayerServer.TryGetValue(name, out string? current))
        {
            _latestPlayerServer[name] = server;
            return;
        }

        if (server.Length == 0 && current.Length > 0)
        {
            return;
        }

        long currentSeen = _players.TryGetValue(new RosterKey(current, name), out PlayerInfo info) ? info.Seen : 0;
        if (current.Length == 0 || _players[new RosterKey(server, name)].Seen >= currentSeen)
        {
            _latestPlayerServer[name] = server;
        }
    }

    private void RebuildLatestLocked()
    {
        _latestPlayerServer.Clear();
        foreach (var group in _players.GroupBy(p => p.Key.Name, StringComparer.Ordinal))
        {
            _latestPlayerServer[group.Key] = group
                .OrderByDescending(p => p.Key.Server.Length > 0)
                .ThenByDescending(p => p.Value.Seen)
                .First().Key.Server;
        }

        _latestPetServer.Clear();
        foreach (var group in _pets.GroupBy(p => p.Key.Name, StringComparer.Ordinal))
        {
            _latestPetServer[group.Key] = group.OrderByDescending(p => p.Value.Seen).First().Key.Server;
        }
    }

    /// <summary>A name on a server: servers compare without regard to capitals, names exactly.</summary>
    private readonly record struct RosterKey(string Server, string Name)
    {
        public static readonly IEqualityComparer<RosterKey> Comparer = new KeyComparer();

        private sealed class KeyComparer : IEqualityComparer<RosterKey>
        {
            public bool Equals(RosterKey x, RosterKey y) =>
                string.Equals(x.Name, y.Name, StringComparison.Ordinal) && string.Equals(x.Server, y.Server, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode(RosterKey key) =>
                HashCode.Combine(StringComparer.Ordinal.GetHashCode(key.Name ?? string.Empty), StringComparer.OrdinalIgnoreCase.GetHashCode(key.Server ?? string.Empty));
        }
    }
}
