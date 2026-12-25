using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Spells;

namespace EQOverwatch.Core.Services;

/// <summary>
/// Starts "active" and "cooldown" bars when an AA or discipline is used. Two log lines are recognized:
/// <c>You activate Defensive Discipline.</c> (the log's own character) and <c>Regnier activates Defensive Discipline.</c> (anyone else
/// the log can see). Each tracked ability is either <see cref="AbilityScope.Everyone"/> (every user gets bars) or
/// <see cref="AbilityScope.MyCharacters"/> (only the characters the app is monitoring).
/// <para>
/// Bars belong to the user: Regnier's Defensive and Fullfrontal's Defensive are separate bars, and one using it again never touches
/// the other's. Several of your logs seeing the same use (Regnier's own log and your warrior's log) count as one use
/// (<see cref="DuplicateWindow"/>).
/// </para>
/// </summary>
public sealed class AbilityTrackerService : ITriggerLineSink
{
    public const string TimerSourceName = "AA & Disc timers";

    public const string ActiveSuffix = "(active)";
    public const string CooldownSuffix = "(cooldown)";

    /// <summary>The same user using the same ability this soon is one use seen by several logs.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(3);

    private const string SelfPrefix = "You activate ";
    private const string OtherInfix = " activates ";

    private readonly TriggerEngineService _timers;
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Rule, string User, string Server), DateTime> _lastUse = new();
    /// <summary>Extra time after the cast time in which the landing line still counts.</summary>
    public static readonly TimeSpan LandingGrace = TimeSpan.FromMilliseconds(2500);

    private const string SelfCastPrefix = "You begin casting ";
    private const string OtherCastInfix = " begins casting ";
    private const string InterruptedSuffix = " spell is interrupted.";

    /// <summary>A tracked ability being cast, seen by one log. <paramref name="Landing"/> is empty when the file has no landing text.</summary>
    private sealed record PendingCast(
        TrackedAbilitySetting Ability, string User, string Log, string Server, DateTime DueUtc, string LandsOnSelf, string LandsOnOther, bool IsSelf)
    {
        /// <summary>True when no landing line can be waited for: the cast counts once its cast time is over without an interruption.</summary>
        public bool IsTimed => IsSelf ? LandsOnSelf.Length == 0 : LandsOnOther.Length == 0;
    }

    private readonly List<PendingCast> _pending = new();
    private int _pendingCount;
    private Func<TrackedAbilitySetting, SpellDefinition?>? _spellFor;
    private Dictionary<string, TrackedAbilitySetting> _byName = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _mine = new(StringComparer.OrdinalIgnoreCase);
    private long _started;
    private string _lastStarted = string.Empty;

    public AbilityTrackerService(TriggerEngineService timers)
    {
        _timers = timers ?? throw new ArgumentNullException(nameof(timers));
    }

    /// <summary>Bars started since the app opened (an active and a cooldown bar count as two).</summary>
    public long TimersStarted => Interlocked.Read(ref _started);

    /// <summary>"Regnier: Defensive Discipline (active)".</summary>
    public string LastStarted => Volatile.Read(ref _lastStarted);

    /// <summary>The enabled abilities that can start a bar (a name, and at least one of the two durations).</summary>
    public int AbilityCount => Volatile.Read(ref _byName).Count;

    /// <summary>Replaces the tracked list. Disabled abilities and ones with nothing to show are ignored; the first of a name wins.</summary>
    public void SetAbilities(IEnumerable<TrackedAbilitySetting> abilities)
    {
        ArgumentNullException.ThrowIfNull(abilities);

        var byName = new Dictionary<string, TrackedAbilitySetting>(StringComparer.OrdinalIgnoreCase);
        foreach (TrackedAbilitySetting ability in abilities)
        {
            string name = ability.Name?.Trim() ?? string.Empty;
            if (!ability.IsEnabled || name.Length == 0 || (ability.ActiveSeconds <= 0 && ability.CooldownSeconds <= 0))
            {
                continue;
            }

            if (!byName.ContainsKey(name))
            {
                TrackedAbilitySetting copy = ability.Clone();
                copy.Name = name;
                byName[name] = copy;
            }
        }

        lock (_gate)
        {
            Volatile.Write(ref _byName, byName);
            _pending.Clear();
            Volatile.Write(ref _pendingCount, 0);

            var ids = new HashSet<Guid>(byName.Values.Select(a => a.Id));
            foreach ((Guid Rule, string User, string Server) key in _lastUse.Keys.Where(k => !ids.Contains(k.Rule)).ToList())
            {
                _lastUse.Remove(key);
            }
        }
    }

    /// <summary>Gives the tracker each ability's cast time and landing texts, for the ones that are cast ("begins casting") instead of activated.</summary>
    public void SetSpellLookup(Func<TrackedAbilitySetting, SpellDefinition?>? lookup) => Volatile.Write(ref _spellFor, lookup);

    /// <summary>
    /// True when this ability has its own active bar here for a landing seen by <paramref name="log"/>: it is being cast right now, or
    /// <paramref name="target"/>'s bar already runs. The Spells tab then leaves it out, so it isn't shown twice.
    /// </summary>
    public bool HasActiveBarFor(string log, string server, string target, string abilityName)
    {
        if (!Volatile.Read(ref _byName).TryGetValue(abilityName, out TrackedAbilitySetting? ability) || ability.ActiveSeconds <= 0)
        {
            return false;
        }

        lock (_gate)
        {
            if (_pending.Any(p => p.Ability.Id == ability.Id && Same(p.Log, log) && Same(p.Server, server)))
            {
                return true;
            }
        }

        string label = $"{target}: {ability.Name} {ActiveSuffix}";
        return _timers.Snapshot.Timers.Any(t => t.Text.Equals(label, StringComparison.OrdinalIgnoreCase) && Same(t.Server, server));
    }

    private static bool Same(string? a, string? b) => string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>The characters this app monitors: the ones <see cref="AbilityScope.MyCharacters"/> abilities apply to.</summary>
    public void SetMonitoredCharacters(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        Volatile.Write(
            ref _mine,
            new HashSet<string>(names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase));
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    /// <summary>The bars belong to the server of the log, so they show only while you play there.</summary>
    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (Volatile.Read(ref _pendingCount) > 0 && FollowCasts(characterName, serverName, message, receivedUtc))
        {
            return;
        }

        // Almost every line is something else: reject cheaply before looking at anything.
        if (message.Length >= 12 && message[^1] == '.' && message.IndexOf(" casting ", StringComparison.Ordinal) >= 0)
        {
            ReadCast(characterName, serverName, message, receivedUtc);
            return;
        }

        if (message.Length < 12 || message[^1] != '.' || message.IndexOf("activate", StringComparison.Ordinal) < 0)
        {
            return;
        }

        Dictionary<string, TrackedAbilitySetting> abilities = Volatile.Read(ref _byName);
        if (abilities.Count == 0)
        {
            return;
        }

        string user;
        string abilityName;
        bool isSelf;

        if (message.StartsWith(SelfPrefix, StringComparison.Ordinal))
        {
            user = characterName;
            abilityName = message[SelfPrefix.Length..^1].Trim().ToString();
            isSelf = true;
        }
        else
        {
            int infix = message.IndexOf(OtherInfix, StringComparison.Ordinal);
            if (infix <= 0)
            {
                return;
            }

            ReadOnlySpan<char> who = message[..infix];
            if (who.IndexOf(' ') >= 0 || who.IndexOf('\'') >= 0 || who.IndexOf('`') >= 0)
            {
                return; // a player name is one word; "a goblin activates ..." and pets are not tracked
            }

            user = who.ToString();
            abilityName = message[(infix + OtherInfix.Length)..^1].Trim().ToString();
            isSelf = false;
        }

        if (user.Length == 0 || abilityName.Length == 0 || !abilities.TryGetValue(abilityName, out TrackedAbilitySetting? ability))
        {
            return;
        }

        if (!InScope(ability, user, isSelf))
        {
            return;
        }

        Used(ability, user, serverName, receivedUtc);
    }

    private bool InScope(TrackedAbilitySetting ability, string user, bool isSelf) =>
        ability.Scope != AbilityScope.MyCharacters || isSelf || Volatile.Read(ref _mine).Contains(user);

    /// <summary>"You begin casting Lesson of the Devoted." / "Ream begins casting Lesson of the Devoted.": the bars wait for it to land.</summary>
    private void ReadCast(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        Dictionary<string, TrackedAbilitySetting> abilities = Volatile.Read(ref _byName);
        if (abilities.Count == 0)
        {
            return;
        }

        bool isSelf = message.StartsWith(SelfCastPrefix, StringComparison.Ordinal);
        int infix = isSelf ? 0 : message.IndexOf(OtherCastInfix, StringComparison.Ordinal);
        if (!isSelf && (infix <= 0 || message[..infix].IndexOfAny(" '`") >= 0))
        {
            return; // mobs and pets are not tracked
        }

        string user = isSelf ? characterName : message[..infix].ToString();
        string name = message[(isSelf ? SelfCastPrefix.Length : infix + OtherCastInfix.Length)..^1].Trim().ToString();
        if (user.Length == 0 || !abilities.TryGetValue(name, out TrackedAbilitySetting? ability) || !InScope(ability, user, isSelf))
        {
            return;
        }

        SpellDefinition? spell = Volatile.Read(ref _spellFor)?.Invoke(ability);
        var cast = new PendingCast(
            ability, user, characterName, serverName, receivedUtc.AddMilliseconds(spell?.CastTimeMs ?? 0),
            spell?.CastOnYou.Trim() ?? string.Empty, spell?.CastOnOtherSuffix ?? string.Empty, isSelf);
        if (cast.IsTimed && (spell?.CastTimeMs ?? 0) <= 0)
        {
            Used(ability, user, serverName, receivedUtc); // instant, and nothing in the log says it landed
            return;
        }

        lock (_gate)
        {
            _pending.RemoveAll(p => Same(p.User, user) && Same(p.Log, characterName) && Same(p.Server, serverName)); // one cast at a time
            _pending.Add(cast);
            Volatile.Write(ref _pendingCount, _pending.Count);
        }
    }

    /// <summary>Ends the casts this log is waiting for: landed, interrupted or too old. True when the line was one of theirs.</summary>
    private bool FollowCasts(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        List<PendingCast>? done = null;
        bool handled = false;
        lock (_gate)
        {
            var mine = _pending.Where(p => Same(p.Log, characterName) && Same(p.Server, serverName)).ToList();
            if (message.EndsWith(InterruptedSuffix, StringComparison.Ordinal))
            {
                string line = message.ToString();
                PendingCast? stopped = mine.FirstOrDefault(p => p.IsSelf
                    ? line == "Your" + InterruptedSuffix || line.Equals($"Your {p.Ability.Name}{InterruptedSuffix}", StringComparison.OrdinalIgnoreCase)
                    : line.Equals($"{p.User}'s {p.Ability.Name}{InterruptedSuffix}", StringComparison.OrdinalIgnoreCase));
                if (stopped is not null)
                {
                    _pending.Remove(stopped);
                    mine.Remove(stopped);
                    handled = true;
                }
            }
            else if (Landed(mine, message) is { } landed)
            {
                (done ??= new()).Add(landed);
                _pending.Remove(landed);
                mine.Remove(landed);
                handled = true;
            }

            foreach (PendingCast cast in mine)
            {
                if (cast.IsTimed && receivedUtc >= cast.DueUtc)
                {
                    (done ??= new()).Add(cast);
                    _pending.Remove(cast);
                }
                else if (receivedUtc > cast.DueUtc + LandingGrace)
                {
                    _pending.Remove(cast);
                }
            }

            Volatile.Write(ref _pendingCount, _pending.Count);
        }

        foreach (PendingCast cast in done ?? Enumerable.Empty<PendingCast>())
        {
            Used(cast.Ability, cast.User, cast.Server, cast.IsTimed ? cast.DueUtc : receivedUtc);
        }

        return handled;
    }

    /// <summary>The cast a landing line belongs to: the caster's own first, else the only cast with that text (it landed on someone else).</summary>
    private static PendingCast? Landed(List<PendingCast> casts, ReadOnlySpan<char> message)
    {
        List<PendingCast>? onSomeone = null;
        foreach (PendingCast cast in casts)
        {
            if (cast.IsSelf && cast.LandsOnSelf.Length > 0 && message.SequenceEqual(cast.LandsOnSelf))
            {
                return cast;
            }

            if (cast.LandsOnOther.Length == 0 || message.Length <= cast.LandsOnOther.Length || !message.EndsWith(cast.LandsOnOther, StringComparison.Ordinal))
            {
                continue;
            }

            if (!cast.IsSelf && message[..^cast.LandsOnOther.Length].Trim().Equals(cast.User, StringComparison.OrdinalIgnoreCase))
            {
                return cast;
            }

            (onSomeone ??= new()).Add(cast);
        }

        return onSomeone is { Count: 1 } ? onSomeone[0] : null;
    }

    private void Used(TrackedAbilitySetting ability, string user, string serverName, DateTime receivedUtc)
    {
        string server = serverName.ToLowerInvariant();
        lock (_gate)
        {
            if (_lastUse.TryGetValue((ability.Id, user, server), out DateTime last)
                && receivedUtc >= last && receivedUtc - last < DuplicateWindow)
            {
                return; // the same use, seen by another watched log
            }

            _lastUse[(ability.Id, user, server)] = receivedUtc;
        }

        if (ability.ActiveSeconds > 0)
        {
            Start(ability, user, ActiveSuffix, ability.ActiveSeconds, ability.ActiveOverlay, receivedUtc, serverName);
        }

        if (ability.CooldownSeconds > 0)
        {
            Start(ability, user, CooldownSuffix, ability.CooldownSeconds, ability.CooldownOverlay, receivedUtc, serverName);
        }
    }

    private void Start(TrackedAbilitySetting ability, string user, string suffix, int seconds, TimerOverlayCategory overlay, DateTime now, string server)
    {
        string label = $"{user}: {ability.Name} {suffix}";
        _timers.StartTimer(ability.Id, TimerSourceName, user, label, seconds, now, overlay, server: server);
        Volatile.Write(ref _lastStarted, label);
        Interlocked.Increment(ref _started);
    }
}
