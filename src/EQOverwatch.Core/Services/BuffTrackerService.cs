using System.Text.RegularExpressions;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Spells;

namespace EQOverwatch.Core.Services;

/// <summary>
/// Turns log lines into buff, song and DoT countdown bars using the spell database and the user's whitelist of tracked spells.
/// It only sees live lines from trigger-enabled logs (it is attached to the trigger side of the pipeline, which historical
/// imports never use). Timers appear in the same snapshot the timer overlay already renders.
/// <para>
/// <b>1. Pending casts.</b> "You begin casting/singing X.", "Name begins to cast a spell. &lt;X&gt;" and "Name begins to sing a
/// song. &lt;X&gt;" for a tracked X queue a pending cast that stays valid for the spell's cast time plus 2.5 s.
/// </para>
/// <para>
/// <b>2. Landing.</b> (Songs are the exception: a bard song, or any spell announced with "sing", never starts a bar here. Songs are
/// handled by <see cref="SongTrackerService"/>, which needs no list.) A line equal to a tracked spell's cast-on-you text, or ending with its cast-on-other text, starts a bar
/// (or restarts the existing one, so a bard song that is re-sung is refreshed). When several tracked spells share that text, a
/// pending cast of the same character's log decides; with none, the longest-lasting tracked spell wins. The bar is labelled
/// "Target: Spell" and lasts the spell's base duration.
/// </para>
/// <para>
/// <b>3. Early fade.</b> A line equal to a tracked spell's fade text (or "Your " followed by it) removes that character's
/// "Character: Spell" bar. If several tracked spells share the fade text, each matching bar is removed.
/// </para>
/// Bars are keyed by (target, spell), not by which log saw the line, so two watched characters seeing the same landing share one bar.
/// <para>
/// <b>Allowed targets.</b> In a 72-person raid almost every "cast on other" line is about a stranger. Once
/// <see cref="SetAllowedTargets"/> has been called, a landing on someone else only starts a bar when that someone is in the set
/// (your watched characters plus any extra monitored characters, case-insensitive), or when the character whose log saw the line
/// just cast that spell (your buff on a groupmate). Landings on the character whose log saw the line ("cast on you") always count. Until it has been called, every target is allowed.
/// </para>
/// </summary>
public sealed partial class BuffTrackerService : ITriggerLineSink
{
    /// <summary>Source id the bars are registered under in <see cref="TriggerEngineService"/>.</summary>
    public static readonly Guid TimerSourceId = new("8f3b1a52-6c2e-4d7a-9a41-5b0c7e2d9f10");

    public const string TimerSourceName = "Buffs & songs";

    /// <summary>Extra time after the cast time during which a landing still counts as the pending cast's.</summary>
    public static readonly TimeSpan PendingCastGrace = TimeSpan.FromMilliseconds(2500);

    private const string YouBeginCasting = "You begin casting ";
    private const string YouBeginSinging = "You begin singing ";
    private const string OtherCastMarker = " begins to cast a spell. <";
    private const string OtherSingMarker = " begins to sing a song. <";
    private const string OtherCastingMarker = " begins casting ";
    private const string OtherSingingMarker = " begins singing ";
    private const string YourPrefix = "Your ";

    /// <summary>How long the green "cured by" bar shows after a "cured of" line removes a bar.</summary>
    public const double CuredShowSeconds = 5;

    [GeneratedRegex(@"^(?<who>.+?) (?:is|are) cured of (?<spell>.+) by (?<curer>.+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex CuredLine();
    private const int MaxPendingCasts = 64;
    private const int MinSuffixLength = 3;

    /// <param name="Own">True when the log's own character cast it ("You begin casting/singing"), not someone seen nearby.</param>
    private sealed record PendingCast(SpellInfo Spell, string ObservedBy, DateTime ExpiresUtc, bool IsSinging, string? Caster = null, bool Own = false);

    private sealed record SuffixGroup(string Suffix, SpellInfo[] Spells);

    private sealed class TrackedState
    {
        public static readonly TrackedState Empty = new();

        public Dictionary<string, SpellInfo> ByName { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SpellInfo[]> ByCastOnYou { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, SpellInfo[]> ByFade { get; init; } = new(StringComparer.Ordinal);
        public SuffixGroup[] OtherSuffixes { get; init; } = Array.Empty<SuffixGroup>();
        public HashSet<int> YouLengths { get; init; } = new();
        public HashSet<int> FadeLengths { get; init; } = new();

        public bool IsEmpty => ByName.Count == 0;
    }

    private readonly SpellDatabaseService _spells;
    private readonly TriggerEngineService _timers;
    private readonly object _gate = new();
    private readonly List<PendingCast> _pending = new();
    private HashSet<int> _trackedIds = new();
    private TrackedState _state = TrackedState.Empty;
    private HashSet<string>? _allowedTargets;
    private HashSet<string>? _allowedByServer; // "server|name"; an empty server allows the name on every server
    private IReadOnlyDictionary<int, TimerOverlayCategory> _overlayOverrides = new Dictionary<int, TimerOverlayCategory>();
    private long _timersStarted;
    private string _lastStarted = string.Empty;

    public BuffTrackerService(SpellDatabaseService spells, TriggerEngineService timers)
    {
        _spells = spells ?? throw new ArgumentNullException(nameof(spells));
        _timers = timers ?? throw new ArgumentNullException(nameof(timers));

        _spells.DatabaseChanged += Rebuild;
        Rebuild();
    }

    /// <summary>The whitelist. Ids that are not in the loaded database are kept and take effect once it contains them.</summary>
    public IReadOnlyCollection<int> TrackedSpellIds
    {
        get
        {
            lock (_gate)
            {
                return _trackedIds.ToArray();
            }
        }
    }

    /// <summary>
    /// The characters a "cast on other" landing may start a bar for, or null when every target is allowed (the default).
    /// </summary>
    public IReadOnlyCollection<string>? AllowedTargets => Volatile.Read(ref _allowedTargets);

    private IReadOnlyDictionary<int, TrackTargets> _trackOn = new Dictionary<int, TrackTargets>();
    private HashSet<string> _oog = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, string, (bool Group, bool Raid)>? _partyProbe;

    /// <summary>Who each tracked spell's bars are for (spells not listed: your characters only).</summary>
    public void SetTrackTargets(IEnumerable<KeyValuePair<int, TrackTargets>> spells)
    {
        ArgumentNullException.ThrowIfNull(spells);
        var map = new Dictionary<int, TrackTargets>();
        foreach (KeyValuePair<int, TrackTargets> pair in spells)
        {
            map[pair.Key] = pair.Value;
        }

        Volatile.Write(ref _trackOn, map);
    }

    /// <summary>The extra characters marked OOG, each on its server (empty: any server): their bars follow the spells' OOG choice.</summary>
    public void SetOogTargets(IEnumerable<(string Name, string Server)> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        Volatile.Write(ref _oog, new HashSet<string>(characters.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(c => ServerKey(c.Server, c.Name)),
            StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether a player (name, server) is in one of your characters' groups and raids now.</summary>
    public void SetPartyProbe(Func<string, string, (bool Group, bool Raid)>? probe) => Volatile.Write(ref _partyProbe, probe);

    private TrackTargets TrackOn(SpellInfo[] spells)
    {
        IReadOnlyDictionary<int, TrackTargets> map = Volatile.Read(ref _trackOn);
        TrackTargets on = TrackTargets.None;
        foreach (SpellInfo spell in spells)
        {
            on |= map.TryGetValue(spell.SpellId, out TrackTargets t) ? t : TrackTargets.MyCharacters;
        }

        return on;
    }

    private bool IsOog(string target, string server)
    {
        HashSet<string> oog = Volatile.Read(ref _oog);
        return oog.Count > 0 && (oog.Contains(ServerKey(server, target)) || oog.Contains(ServerKey(string.Empty, target)));
    }

    /// <summary>
    /// Restricts "cast on other" bars to these characters (case-insensitive). Pass null to allow every target again.
    /// An empty set allows nobody but the characters whose own logs report the landing.
    /// </summary>
    public void SetAllowedTargets(IEnumerable<string>? names)
    {
        HashSet<string>? set = names is null
            ? null
            : new HashSet<string>(names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
        Volatile.Write(ref _allowedByServer, null);
        Volatile.Write(ref _allowedTargets, set);
    }

    /// <summary>
    /// Restricts "cast on other" bars to these characters, each on its own server: a landing seen in a log on another server does not
    /// count for them. A character with an empty server counts on every server.
    /// </summary>
    public void SetAllowedTargetsOnServers(IEnumerable<(string Name, string Server)> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byServer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string server) in characters)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name.Trim());
                byServer.Add(ServerKey(server, name));
            }
        }

        Volatile.Write(ref _allowedByServer, byServer);
        Volatile.Write(ref _allowedTargets, names);
    }

    private static string ServerKey(string? server, string name) => $"{server?.Trim() ?? string.Empty}|{name.Trim()}";

    private bool IsAllowedTarget(HashSet<string> allowed, string target, string server)
    {
        if (server.Length > 0 && Volatile.Read(ref _allowedByServer) is { } byServer)
        {
            return byServer.Contains(ServerKey(server, target)) || byServer.Contains(ServerKey(string.Empty, target));
        }

        return allowed.Contains(target);
    }

    /// <summary>Casts waiting to land (including ones that have expired but have not been purged yet).</summary>
    public int PendingCastCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>
    /// Replaces the whitelist of tracked spell ids. Each spell's bar goes to the overlay the spell file suggests (any overlay choices
    /// made with <see cref="SetTrackedSpellOverlays"/> are forgotten).
    /// </summary>
    public void SetTrackedSpells(IEnumerable<int> spellIds)
    {
        ArgumentNullException.ThrowIfNull(spellIds);

        lock (_gate)
        {
            _trackedIds = new HashSet<int>(spellIds);
            Volatile.Write(ref _overlayOverrides, new Dictionary<int, TimerOverlayCategory>());
        }

        Rebuild();
    }

    /// <summary>
    /// Replaces the whitelist with these spells, each with the overlay its bar must appear in. The user's choice always wins over the
    /// spell file's class-based category and over the "sung song" rule.
    /// </summary>
    public void SetTrackedSpellOverlays(IEnumerable<KeyValuePair<int, TimerOverlayCategory>> spells)
    {
        ArgumentNullException.ThrowIfNull(spells);

        var overrides = new Dictionary<int, TimerOverlayCategory>();
        foreach (KeyValuePair<int, TimerOverlayCategory> pair in spells)
        {
            overrides[pair.Key] = pair.Value;
        }

        lock (_gate)
        {
            _trackedIds = new HashSet<int>(overrides.Keys);
            Volatile.Write(ref _overlayOverrides, overrides);
        }

        Rebuild();
    }

    /// <summary>Raised when a tracked spell lands on someone: target, spell name, base duration in seconds, and when the line was received.</summary>
    private volatile bool _replaying;

    /// <summary>True while old log lines are played back to start the bars again: landings and fades are not announced then.</summary>
    public bool Replaying { get => _replaying; set => _replaying = value; }

    public event Action<string, string, int, DateTime>? Landed;

    /// <summary>Raised when a tracked spell's fade line is seen: the character, the spell name and when the line was received.</summary>
    public event Action<string, string, DateTime>? Faded;

    private Func<string, bool>? _bystanderProbe;

    /// <summary>
    /// Lets a landing on someone who is not a monitored character still count for <see cref="Landed"/> (no bar is started for it).
    /// Used so debuffs landing on the mob being fought are seen. Called only for tracked spells' landing lines.
    /// </summary>
    public void SetBystanderProbe(Func<string, bool>? probe) => Volatile.Write(ref _bystanderProbe, probe);

    /// <summary>How many bars this service has started since it was created (for the tracker tab's "is it working?" line).</summary>
    public long TimersStarted => Interlocked.Read(ref _timersStarted);

    /// <summary>"Oodles: Spirit of Wolf" for the most recent bar started, or empty.</summary>
    public string LastStarted => Volatile.Read(ref _lastStarted);

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        serverName ??= string.Empty;
        TrackedState state = Volatile.Read(ref _state);
        if (state.IsEmpty || message.IsEmpty)
        {
            return;
        }

        if (TryHandleCast(state, characterName, serverName, message, receivedUtc))
        {
            return;
        }

        if (TryHandleFade(state, characterName, serverName, message, receivedUtc))
        {
            return;
        }

        if (TryHandleCure(characterName, serverName, message, receivedUtc))
        {
            return;
        }

        TryHandleLanding(state, characterName, serverName, message, receivedUtc);
    }

    // ───────────────────────── step 1: pending casts ─────────────────────────

    private bool TryHandleCast(TrackedState state, string observedBy, string server, ReadOnlySpan<char> message, DateTime now)
    {
        ReadOnlySpan<char> spellName;
        bool isSinging = false;
        bool own = message.StartsWith(YouBeginCasting, StringComparison.Ordinal) || message.StartsWith(YouBeginSinging, StringComparison.Ordinal);
        string? caster = message.StartsWith(YouBeginCasting, StringComparison.Ordinal) ? observedBy : null;

        if (message.StartsWith(YouBeginCasting, StringComparison.Ordinal))
        {
            spellName = WithoutTrailingPeriod(message[YouBeginCasting.Length..]);
        }
        else if (message.StartsWith(YouBeginSinging, StringComparison.Ordinal))
        {
            spellName = WithoutTrailingPeriod(message[YouBeginSinging.Length..]);
            isSinging = true;
        }
        else if ((message[^1] == '>' || message[^1] == '.') && TrySplitOtherCast(message, out spellName, out isSinging, out ReadOnlySpan<char> other))
        {
            // Another of your characters casting it, seen from this log, still gets that character's focus and AA bonuses.
            caster = isSinging ? null : other.ToString();
        }
        else
        {
            return false;
        }

        if (spellName.IsEmpty)
        {
            return false;
        }

        if (state.ByName.TryGetValue(spellName.ToString(), out SpellInfo? spell))
        {
            lock (_gate)
            {
                PurgeExpiredLocked(now);
                _pending.Add(new PendingCast(spell, ServerKey(server, observedBy), now.AddMilliseconds(spell.CastTimeMs) + PendingCastGrace, isSinging, caster, own));
                if (_pending.Count > MaxPendingCasts)
                {
                    _pending.RemoveAt(0);
                }
            }
        }

        return true; // a cast announcement is never also a landing or a fade
    }

    /// <summary>Handles "(?&lt;caster&gt;\w+) begins to cast a spell. &lt;(?&lt;spell&gt;.+)&gt;" and the "sing a song" variant.</summary>
    private static bool TrySplitOtherCast(ReadOnlySpan<char> message, out ReadOnlySpan<char> spellName, out bool isSinging, out ReadOnlySpan<char> caster)
    {
        spellName = default;
        caster = default;
        isSinging = false;

        int marker = OtherCastMarker.Length;
        int index = message.IndexOf(OtherCastMarker, StringComparison.Ordinal);
        if (index < 0)
        {
            marker = OtherSingMarker.Length;
            index = message.IndexOf(OtherSingMarker, StringComparison.Ordinal);
            isSinging = true;
        }

        if (index < 0)
        {
            // Newer wording: "Trick begins casting Complete Heal." / "Oodles begins singing Warsong of the Vah Shir."
            marker = OtherCastingMarker.Length;
            index = message.IndexOf(OtherCastingMarker, StringComparison.Ordinal);
            isSinging = false;
            if (index < 0)
            {
                marker = OtherSingingMarker.Length;
                index = message.IndexOf(OtherSingingMarker, StringComparison.Ordinal);
                isSinging = true;
            }

            if (index <= 0 || message[^1] != '.' || !IsWord(message[..index]))
            {
                return false;
            }

            spellName = message[(index + marker)..^1];
            caster = message[..index];
            return !spellName.IsEmpty;
        }

        if (index <= 0 || !IsWord(message[..index]))
        {
            return false;
        }

        spellName = message[(index + marker)..^1];
        caster = message[..index];
        return !spellName.IsEmpty;
    }

    // ───────────────────────── step 3: early fade ─────────────────────────

    private bool TryHandleFade(TrackedState state, string characterName, string server, ReadOnlySpan<char> message, DateTime now)
    {
        if (!state.FadeLengths.Contains(message.Length))
        {
            return false;
        }

        string text = message.ToString();
        bool handled = false;

        if (state.ByFade.TryGetValue(text, out SpellInfo[]? exact))
        {
            CancelAll(exact, characterName, server, now);
            handled = true;
        }

        if (text.StartsWith(YourPrefix, StringComparison.Ordinal) && state.ByFade.TryGetValue(text[YourPrefix.Length..], out SpellInfo[]? afterYour))
        {
            CancelAll(afterYour, characterName, server, now);
            handled = true;
        }

        return handled;
    }

    private void CancelAll(SpellInfo[] spells, string characterName, string server, DateTime now)
    {
        foreach (SpellInfo spell in spells)
        {
            _timers.CancelTimer(TimerSourceId, characterName, Label(characterName, spell), server);
            if (!_replaying)
            {
                Faded?.Invoke(characterName, spell.Name, now);
            }
        }
    }

    /// <summary>
    /// "Ream is cured of Spreading Crud by Stackprime." / "You are cured of ... by ...": EQ writes this only when a cure removes the
    /// whole debuff, so the bar is replaced by a short green "cured by" bar. Partial cures print nothing and leave the bar alone.
    /// </summary>
    private bool TryHandleCure(string characterName, string server, ReadOnlySpan<char> message, DateTime now)
    {
        if (message.Length < 20 || message[^1] != '.' || !message.Contains(" cured of ", StringComparison.Ordinal))
        {
            return false;
        }

        Match match = CuredLine().Match(message.ToString());
        if (!match.Success)
        {
            return false;
        }

        string who = match.Groups["who"].Value;
        string target = who == "You" ? characterName : who;
        string spell = match.Groups["spell"].Value;
        string curer = match.Groups["curer"].Value;
        string label = $"{target}: {spell}";
        if (_timers.CureTimer(TimerSourceId, target, label, $"{label} cured by {curer}", CuredShowSeconds, now, server))
        {
            if (!_replaying)
            {
                Faded?.Invoke(target, spell, now);
            }
        }

        return true;
    }

    // ───────────────────────── step 2: landing ─────────────────────────

    private void TryHandleLanding(TrackedState state, string characterName, string server, ReadOnlySpan<char> message, DateTime now)
    {
        SpellInfo[]? candidates = null;
        string target = characterName;
        bool bystander = false;

        if (state.YouLengths.Contains(message.Length))
        {
            state.ByCastOnYou.TryGetValue(message.ToString(), out candidates);
            if (candidates is { Length: > 0 } && (TrackOn(candidates) & TrackTargets.MyCharacters) == 0
                && candidates.Any(s => s.Category != TimerOverlayCategory.Debuffs))
            {
                return; // not timed on your characters
            }
        }

        if (candidates is null)
        {
            // The longest matching suffix wins, so "looks a lot faster." is not mistaken for a spell ending in "faster.".
            foreach (SuffixGroup group in state.OtherSuffixes)
            {
                if (message.Length <= group.Suffix.Length || !message.EndsWith(group.Suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                ReadOnlySpan<char> who = message[..^group.Suffix.Length].TrimEnd();
                if (who.IsEmpty)
                {
                    continue;
                }

                candidates = group.Spells;
                target = who.ToString();

                if (Volatile.Read(ref _allowedTargets) is { } allowed)
                {
                    bool debuffs = group.Spells.All(s => s.Category == TimerOverlayCategory.Debuffs);
                    TrackTargets on = TrackOn(group.Spells);
                    TrackTargets who2 = TrackTargets.None;
                    if (IsAllowedTarget(allowed, target, server))
                    {
                        who2 = IsOog(target, server) ? TrackTargets.Oog : TrackTargets.MyCharacters;
                    }
                    else if (Volatile.Read(ref _partyProbe)?.Invoke(target, server) is { } party)
                    {
                        who2 = (party.Group ? TrackTargets.Group : TrackTargets.None) | (party.Raid ? TrackTargets.Raid : TrackTargets.None);
                    }

                    if (who2 != TrackTargets.None)
                    {
                        if ((on & who2) == 0 && !(debuffs && CastByThisLog(group.Spells, ServerKey(server, characterName), now)))
                        {
                            return; // the spell isn't timed on them
                        }
                    }
                    else if (Volatile.Read(ref _bystanderProbe)?.Invoke(target) == true)
                    {
                        bystander = true; // the mob being fought: seen for uptime, but it gets no bar
                    }
                    else if (!debuffs || !CastByThisLog(group.Spells, ServerKey(server, characterName), now))
                    {
                        return; // a stranger: only your own debuffs (on a mob) get a bar
                    }

                    // else: this log's character just cast it (a debuff on a mob), so its target gets a bar
                }

                break;
            }
        }

        if (candidates is null || candidates.Length == 0)
        {
            return;
        }

        (SpellInfo spell, bool wasSung, string? caster) = Resolve(candidates, ServerKey(server, characterName), now);

        // The user's overlay choice wins. Without one, a spell announced with "sing" and short enough to be a song belongs in the
        // Songs overlay even if the file's class columns say otherwise.
        TimerOverlayCategory category;
        if (Volatile.Read(ref _overlayOverrides).TryGetValue(spell.SpellId, out TimerOverlayCategory chosen))
        {
            category = chosen;
        }
        else
        {
            category = wasSung && spell.BaseDurationSeconds <= SpellDatabaseService.MaxBardSongSeconds
                ? TimerOverlayCategory.Songs
                : spell.Category;
        }

        // Songs get their bars from SongTrackerService ("You begin singing X."). Their landing text appears in the log
        // of everyone in range, which would otherwise put a bar in the Songs overlay for each of those characters. A spell counts as
        // a song when the file says so, when it was announced with "sing", or when the user put it in the Songs overlay.
        if (wasSung || spell.Category == TimerOverlayCategory.Songs || category == TimerOverlayCategory.Songs)
        {
            return;
        }

        // Focus and AA bonuses apply only to spells a monitored character cast (the provider knows none for anyone else), whichever
        // of your logs saw it land: otherwise a second box would put the bar back to the base duration.
        int seconds = caster is not null ? ExtendedSeconds(spell, caster) : spell.BaseDurationSeconds;
        string label = Label(target, spell);
        if (!bystander && Volatile.Read(ref _ownBarProbe)?.Invoke(characterName, server, target, spell.Name) != true)
        {
            string? note = category == TimerOverlayCategory.Debuffs ? spell.CountersText : null;
            _timers.StartTimer(TimerSourceId, TimerSourceName, target, label, seconds, now, category, note: note, server: server);
            Interlocked.Increment(ref _timersStarted);
            Volatile.Write(ref _lastStarted, label);
        }

        if (!_replaying)
        {
            Landed?.Invoke(target, spell.Name, seconds, now);
        }
    }

    private Func<string, string, string, string, bool>? _ownBarProbe;

    /// <summary>Asked (log, server, target, spell) before a bar starts: true when the AAs &amp; Discs tab already shows one for it.</summary>
    public void SetOwnBarProbe(Func<string, string, string, string, bool>? probe) => Volatile.Write(ref _ownBarProbe, probe);

    private Func<string, CasterDuration?>? _durationProvider;

    /// <summary>
    /// Tells the tracker each monitored character's class and duration profile (null for none), so buffs, debuffs and DoTs that
    /// character casts get their focus and AA bonuses.
    /// </summary>
    public void SetDurationProvider(Func<string, CasterDuration?>? provider) => Volatile.Write(ref _durationProvider, provider);

    private int ExtendedSeconds(SpellInfo spell, string caster)
    {
        CasterDuration? duration = Volatile.Read(ref _durationProvider)?.Invoke(caster);
        return duration is null
            ? spell.BaseDurationSeconds
            : DurationCalculator.Seconds(spell, duration.ClassIndex, duration.Profile, _spells.Database);
    }

    /// <summary>A pending cast from the same log decides; otherwise the longest-lasting tracked candidate (they are pre-sorted).</summary>
    private (SpellInfo Spell, bool WasSung, string? Caster) Resolve(SpellInfo[] candidates, string observedBy, DateTime now)
    {
        lock (_gate)
        {
            PurgeExpiredLocked(now);

            for (int i = 0; i < _pending.Count; i++)
            {
                PendingCast pending = _pending[i];
                if (!string.Equals(pending.ObservedBy, observedBy, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (SpellInfo candidate in candidates)
                {
                    if (candidate.SpellId == pending.Spell.SpellId)
                    {
                        _pending.RemoveAt(i);
                        return (candidate, pending.IsSinging, pending.Caster);
                    }
                }
            }
        }

        return (candidates[0], false, null);
    }

    /// <summary>True when the character whose log saw the landing began casting one of these spells moments before.</summary>
    private bool CastByThisLog(SpellInfo[] candidates, string observedBy, DateTime now)
    {
        lock (_gate)
        {
            PurgeExpiredLocked(now);
            // Only this log's own character: someone else casting nearby ("Bloodz begins casting Ant Legs.") gives a stranger no bar.
            return _pending.Any(p => p.Own && string.Equals(p.ObservedBy, observedBy, StringComparison.Ordinal)
                                     && candidates.Any(c => c.SpellId == p.Spell.SpellId));
        }
    }

    // ───────────────────────── state ─────────────────────────

    private void PurgeExpiredLocked(DateTime now) => _pending.RemoveAll(p => p.ExpiresUtc < now);

    private static string Label(string target, SpellInfo spell) => $"{target}: {spell.Name}";

    private static ReadOnlySpan<char> WithoutTrailingPeriod(ReadOnlySpan<char> text) =>
        text.Length > 0 && text[^1] == '.' ? text[..^1] : default; // a cast line must end with '.'

    private static bool IsWord(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!char.IsLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return !text.IsEmpty;
    }

    /// <summary>Re-indexes the tracked spells after the whitelist or the database changed.</summary>
    private void Rebuild()
    {
        SpellDatabase database = _spells.Database;

        TrackedState state;
        lock (_gate)
        {
            var tracked = new List<SpellInfo>();
            foreach (int id in _trackedIds)
            {
                if (database.FindById(id) is { } spell)
                {
                    tracked.Add(spell);
                }
            }

            _pending.Clear();
            state = tracked.Count == 0 ? TrackedState.Empty : BuildState(tracked);
        }

        Volatile.Write(ref _state, state);
    }

    private static TrackedState BuildState(List<SpellInfo> tracked)
    {
        var byName = new Dictionary<string, SpellInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (SpellInfo spell in tracked)
        {
            if (!byName.TryGetValue(spell.Name, out SpellInfo? existing) || spell.BaseDurationSeconds > existing.BaseDurationSeconds)
            {
                byName[spell.Name] = spell;
            }
        }

        Dictionary<string, SpellInfo[]> Group(Func<SpellInfo, string> key) => tracked
            .Where(s => !string.IsNullOrEmpty(key(s)))
            .GroupBy(key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Sorted(g), StringComparer.Ordinal);

        Dictionary<string, SpellInfo[]> byYou = Group(s => s.CastOnYou);
        Dictionary<string, SpellInfo[]> byFade = Group(s => s.SpellFades.Trim());

        SuffixGroup[] suffixes = Group(s => s.CastOnOtherSuffix)
            .Where(p => p.Key.Length >= MinSuffixLength)
            .Select(p => new SuffixGroup(p.Key, p.Value))
            .OrderByDescending(g => g.Suffix.Length)
            .ToArray();

        var youLengths = new HashSet<int>(byYou.Keys.Select(k => k.Length));

        var fadeLengths = new HashSet<int>();
        foreach (string fade in byFade.Keys)
        {
            fadeLengths.Add(fade.Length);
            fadeLengths.Add(fade.Length + YourPrefix.Length); // the "Your " + text form
        }

        return new TrackedState
        {
            ByName = byName,
            ByCastOnYou = byYou,
            ByFade = byFade,
            OtherSuffixes = suffixes,
            YouLengths = youLengths,
            FadeLengths = fadeLengths,
        };
    }

    private static SpellInfo[] Sorted(IEnumerable<SpellInfo> spells) =>
        spells.OrderByDescending(s => s.BaseDurationSeconds).ThenBy(s => s.SpellId).ToArray();
}

/// <summary>A caster's class (index into the sixteen classes, -1 unknown) and duration choices.</summary>
public sealed record CasterDuration(int ClassIndex, DurationProfile Profile);
