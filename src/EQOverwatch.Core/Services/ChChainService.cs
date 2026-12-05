using System.Globalization;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.Core.Services;

/// <summary>
/// Follows a raid's Complete Heal chain from raid-say chat.
/// <para>
/// <b>Chain bars.</b> A cleric announces a cast by putting the position tag anywhere in a raid-say line, e.g.
/// <c>Ream tells the raid, '4-4-4 - Tank'</c> (or <c>You tell your raid, ...</c>). Nothing else in the line is read: it starts a
/// 10 second bar labelled <c>Ream: Complete Heal 4</c>. The bar goes to the
/// <see cref="TimerOverlayCategory.ChChain"/> overlay when <see cref="UseChChainOverlay"/> is true and to the Buffs overlay otherwise.
/// The tag is built from <see cref="ChChainSettings.PositionTagFormat"/>, so a raid that says "3/3/3" or "[3]" works too.
/// </para>
/// <para>
/// <b>Cue and late alarm.</b> When someone says the tag for the position of one of your characters together with the cue keyword
/// (<c>Ream tells the raid, '3-3-3 CAST NOW!'</c>; any letter case, anywhere in the line), that character is expected to start casting. If its own log does not show
/// <c>You begin casting Complete Heal.</c> within <see cref="ChChainSettings.LateThresholdSeconds"/> of the cue, a flashing
/// "CAST CH NOW!" banner and a spoken alarm repeat every second until the cast begins or 10 seconds have passed. A fizzle or an
/// interrupt right after the cast began re-arms the alarm at once.
/// </para>
/// The alarm is evaluated by <see cref="Tick"/>, which an internal timer calls a few times a second (tests call it themselves).
/// All times are the wall-clock <c>receivedUtc</c> the log line was read at.
/// </summary>
public sealed partial class ChChainService : ITriggerLineSink, IDisposable
{
    public static readonly Guid TimerSourceId = new("3c5d8e21-7a4b-4f60-b1c9-2d8e0f6a9b37");

    public const string TimerSourceName = "CH chain";
    public const string AlarmText = "CAST CH NOW!";
    public const string AlarmSpeech = "Cast C H now";

    /// <summary>How long a chain bar runs: a Complete Heal takes about ten seconds to land.</summary>
    public const double BarSeconds = 10.0;

    /// <summary>The alarm gives up this long after the cue (or after the fizzle that re-armed it).</summary>
    public const double AlarmWindowSeconds = 10.0;

    /// <summary>The alarm repeats this often while it is active.</summary>
    public const double AlarmRepeatSeconds = 1.0;

    /// <summary>A fizzle or interrupt only counts for a cast that began within this many seconds.</summary>
    public const double CastRecoveryWindowSeconds = 15.0;

    private const string BeginCastingLine = "You begin casting Complete Heal.";
    private const string FizzleLine = "Your spell fizzles!";
    private const string InterruptLine = "Your spell is interrupted.";
    private const string ChatMarker = ", '";

    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);

    private sealed class WatchState
    {
        public bool AwaitingCast;
        public DateTime AlarmDueUtc;
        public DateTime DeadlineUtc;
        public DateTime NextAlarmUtc;
        public bool AlarmShown;
        public DateTime? CastStartedUtc;
    }

    private readonly TriggerEngineService _engine;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WatchState> _watch = new(StringComparer.OrdinalIgnoreCase);

    // The position each cleric last called for their own Complete Heal ("Grumpie: 222"), so a cue by name still paces the chain.
    private readonly Dictionary<string, int> _calledSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer? _tickTimer;
    private volatile bool _useChChainOverlay;
    private ChainPatterns _patterns;
    private ChChainSettings _settings;

    /// <param name="autoTick">False in tests, which call <see cref="Tick"/> themselves.</param>
    public ChChainService(TriggerEngineService engine, ChChainSettings? settings = null, bool autoTick = true)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _settings = (settings ?? new ChChainSettings()).Sanitized();
        _patterns = ChainPatterns.Build(_settings);

        if (autoTick)
        {
            _tickTimer = new Timer(_ => Tick(DateTime.UtcNow), null, TickInterval, TickInterval);
        }
    }

    /// <summary>
    /// Raised with the character's name and the instant the cue was read, each time a cue names the chain position one of your
    /// characters holds. The same cue read from several characters' logs raises it once per log.
    /// </summary>
    public event Action<string, DateTime>? CueReceived;

    /// <summary>
    /// Raised with the position and the instant for every cue told to the raid, whoever it is for ("2-2-2 CAST NOW!"), so the chain's pace
    /// can be learned. The same cue read from several logs raises it once per log.
    /// </summary>
    public event Action<int, DateTime>? CallHeard;

    /// <summary>Raised with the character and the instant whenever one of your characters starts casting Complete Heal.</summary>
    public event Action<string, DateTime>? CastStarted;

    /// <summary>A cue finds no one late when that cleric started a Complete Heal this recently (and it did not fizzle or get interrupted).</summary>
    public static readonly TimeSpan RecentCastWindow = TimeSpan.FromSeconds(10);

    /// <summary>Raised after the chain positions were replaced (a position changed on the Characters tab).</summary>
    public event Action? PositionsChanged;

    /// <summary>Your characters' chain positions, by character.</summary>
    public IReadOnlyDictionary<string, int> Positions()
    {
        lock (_gate)
        {
            return new Dictionary<string, int>(_positions, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The position tag a position is called with, "6-6-6" for 6 with the default format.</summary>
    public string TagFor(int position)
    {
        lock (_gate)
        {
            return ChChainSettings.TagFor(_settings.PositionTagFormat, position);
        }
    }

    /// <summary>True: bars, cues and the alarm go to the CH Chain overlay. False: they go to the Buffs overlay.</summary>
    public bool UseChChainOverlay
    {
        get => _useChChainOverlay;
        set => _useChChainOverlay = value;
    }

    /// <summary>The overlay that currently receives the chain's bars and alarm.</summary>
    public TimerOverlayCategory Category => _useChChainOverlay ? TimerOverlayCategory.ChChain : TimerOverlayCategory.Buffs;

    public ChChainSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings.Clone();
            }
        }
    }

    /// <summary>Applies new tag/cue/threshold settings (invalid values fall back to the defaults).</summary>
    public void Configure(ChChainSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        ChChainSettings clean = settings.Sanitized();
        lock (_gate)
        {
            _settings = clean;
            _patterns = ChainPatterns.Build(clean);
        }
    }

    /// <summary>
    /// Gives <paramref name="characterName"/> chain slot <paramref name="position"/> (1-12), or removes the character from the
    /// chain with 0. A slot belongs to one character, so assigning it to a second character frees it on the first.
    /// </summary>
    public void SetPosition(string characterName, int position)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterName);

        lock (_gate)
        {
            if (position <= 0)
            {
                _positions.Remove(characterName);
                CancelAlarmLocked(characterName);
                _watch.Remove(characterName);
                return;
            }

            int clamped = Math.Min(position, WatchedLogConfig.MaxChChainPosition);
            foreach (string other in _positions.Where(p => p.Value == clamped && !p.Key.Equals(characterName, StringComparison.OrdinalIgnoreCase))
                         .Select(p => p.Key).ToList())
            {
                _positions.Remove(other);
                CancelAlarmLocked(other);
                _watch.Remove(other);
            }

            _positions[characterName] = clamped;
        }
    }

    /// <summary>Replaces every assignment at once (character name to position; zero or less is ignored).</summary>
    public void SetPositions(IEnumerable<KeyValuePair<string, int>> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);

        lock (_gate)
        {
            foreach (string name in _positions.Keys.ToList())
            {
                CancelAlarmLocked(name);
            }

            _positions.Clear();
            _watch.Clear();
        }

        foreach (KeyValuePair<string, int> pair in assignments)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value > 0)
            {
                SetPosition(pair.Key, pair.Value);
            }
        }

        PositionsChanged?.Invoke();
    }

    /// <summary>The chain slot held by <paramref name="characterName"/>, or 0.</summary>
    public int GetPosition(string characterName)
    {
        lock (_gate)
        {
            return _positions.TryGetValue(characterName, out int position) ? position : 0;
        }
    }

    /// <summary>True while the late-cast alarm is waiting to sound or sounding for this character.</summary>
    public bool IsAwaitingCast(string characterName)
    {
        lock (_gate)
        {
            return _watch.TryGetValue(characterName, out WatchState? state) && state.AwaitingCast;
        }
    }

    /// <summary>The instant the cue arrived for a character that is still expected to cast, or null.</summary>
    public DateTime? GetAlarmDueUtc(string characterName)
    {
        lock (_gate)
        {
            return _watch.TryGetValue(characterName, out WatchState? state) && state.AwaitingCast ? state.AlarmDueUtc : null;
        }
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (message.IsEmpty)
        {
            return;
        }

        // Cheap pre-filters on the span: almost every log line is none of the four things this service cares about.
        if (message.IndexOf(ChatMarker, StringComparison.Ordinal) > 0)
        {
            HandleRaidSay(characterName, message.ToString(), receivedUtc);
            return;
        }

        if (message.SequenceEqual(BeginCastingLine))
        {
            HandleBeginCasting(characterName, receivedUtc);
        }
        else if (message.SequenceEqual(FizzleLine) || message.SequenceEqual(InterruptLine))
        {
            HandleCastFailed(characterName, receivedUtc);
        }
    }

    /// <summary>Sounds, repeats and ends alarms. Called by the internal timer; public so tests can drive it.</summary>
    public void Tick(DateTime nowUtc)
    {
        List<string>? sounding = null;
        TimerOverlayCategory category = Category;
        double alarmSeconds = AlarmRepeatSeconds + 0.5;

        lock (_gate)
        {
            if (_watch.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<string, WatchState> pair in _watch)
            {
                WatchState state = pair.Value;
                if (!state.AwaitingCast)
                {
                    continue;
                }

                if (nowUtc >= state.DeadlineUtc)
                {
                    state.AwaitingCast = false;
                    state.AlarmShown = false;
                    _engine.CancelAlert(TimerSourceId, pair.Key, AlarmText);
                    continue;
                }

                if (nowUtc >= state.AlarmDueUtc && nowUtc >= state.NextAlarmUtc)
                {
                    state.AlarmShown = true;
                    state.NextAlarmUtc = nowUtc.AddSeconds(AlarmRepeatSeconds);
                    (sounding ??= new List<string>()).Add(pair.Key);
                }
            }
        }

        if (sounding is null)
        {
            return;
        }

        foreach (string character in sounding)
        {
            // A fresh banner every second keeps it flashing; the text is identical, so it replaces the previous one.
            _engine.StartAlert(TimerSourceId, TimerSourceName, character, AlarmText, alarmSeconds, nowUtc, category);
            _engine.PublishAudio(TimerSourceId, TimerSourceName, character, AlarmSpeech, nowUtc);
        }
    }

    public void Dispose() => _tickTimer?.Dispose();

    // ───────────────────────── raid say: announcements and cues ─────────────────────────

    private void HandleRaidSay(string observedBy, string message, DateTime now)
    {
        ChainPatterns patterns;
        lock (_gate)
        {
            patterns = _patterns;
        }

        try
        {
            Match say = patterns.Say.Match(message);
            if (!say.Success)
            {
                return;
            }

            string body = say.Groups["body"].Value;
            bool hasCaster = say.Groups["caster"].Success;
            string caster = hasCaster ? say.Groups["caster"].Value : observedBy;
            int slot = SlotIn(patterns, body);
            if (body.Contains(patterns.CueKeyword, StringComparison.OrdinalIgnoreCase))
            {
                if (slot > 0)
                {
                    // "3-3-3 CAST NOW!" tells that position to cast; "You tell your raid" is never a cue for you
                    if (hasCaster)
                    {
                        Heard(slot, now);
                        HandleCue(slot, now);
                    }
                }
                else
                {
                    // "Grumpie GO NOW!" names the cleric: one of yours with a chain position is cued (never by their own line)
                    string? named = NamedCleric(body, caster, out int namedSlot);
                    if (hasCaster && namedSlot > 0)
                    {
                        Heard(namedSlot, now);
                    }

                    if (named is not null)
                    {
                        HandleCueFor(new[] { named }, now);
                    }
                }

                return;
            }

            // In public chat a bare number is not a chain call unless the line speaks of the heal ("333 Complete Heal inc").
            if (slot == 0 || (say.Groups["pub"].Success && !HealWords().IsMatch(body)))
            {
                return;
            }

            // Any other line with a position tag is that cleric starting their Complete Heal.
            lock (_gate)
            {
                if (_calledSlots.Count > 200)
                {
                    _calledSlots.Clear();
                }

                _calledSlots[caster] = slot;
            }

            _engine.StartTimer(
                TimerSourceId, TimerSourceName, caster, $"{caster}: Complete Heal {slot}", BarSeconds, now, Category);
        }
        catch (RegexMatchTimeoutException)
        {
            // a pathological chat line is simply not a chain line
        }
    }

    private void Heard(int slot, DateTime now)
    {
        try
        {
            CallHeard?.Invoke(slot, now);
        }
        catch (Exception)
        {
            // a listener's failure must not stop the chain alarm
        }
    }

    [GeneratedRegex(@"\b(?:CH|Complete Heal)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HealWords();

    /// <summary>The position a chat text calls ("3-3-3" or "CCC" in the text), or 0.</summary>
    private static int SlotIn(ChainPatterns patterns, string body)
    {
        Match tag = patterns.Tag.Match(body);
        if (!tag.Success)
        {
            return 0;
        }

        string pos = tag.Groups["pos"].Value;
        int slot = pos.Length == 1 && char.IsLetter(pos[0]) ? char.ToUpperInvariant(pos[0]) - 'A' + 1 : 0;
        return slot > 0 || (int.TryParse(pos, NumberStyles.None, CultureInfo.InvariantCulture, out slot) && slot > 0) ? slot : 0;
    }

    /// <summary>
    /// The cleric a cue names: one of your characters with a chain position (exact name, as a whole word), never the speaker. Also gives
    /// the position the named cleric (yours or not) last called, for the chain's pace.
    /// </summary>
    private string? NamedCleric(string body, string speaker, out int slot)
    {
        slot = 0;
        string? named = null;
        lock (_gate)
        {
            foreach (KeyValuePair<string, int> assignment in _positions)
            {
                if (!assignment.Key.Equals(speaker, StringComparison.OrdinalIgnoreCase) && NamesWord(body, assignment.Key))
                {
                    named = assignment.Key;
                    slot = assignment.Value;
                    return named;
                }
            }

            foreach (KeyValuePair<string, int> called in _calledSlots)
            {
                if (!called.Key.Equals(speaker, StringComparison.OrdinalIgnoreCase) && NamesWord(body, called.Key))
                {
                    slot = called.Value;
                    break;
                }
            }
        }

        return named;
    }

    private static bool NamesWord(string text, string name)
    {
        int at = 0;
        while ((at = text.IndexOf(name, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = at + name.Length;
            if ((at == 0 || !char.IsLetter(text[at - 1])) && (end >= text.Length || !char.IsLetter(text[end])))
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    /// <summary>Every character holding the cued slot is now expected to start casting.</summary>
    private void HandleCue(int slot, DateTime now)
    {
        List<string> holders;
        lock (_gate)
        {
            holders = _positions.Where(p => p.Value == slot).Select(p => p.Key).ToList();
        }

        HandleCueFor(holders, now);
    }

    /// <summary>These characters are now expected to start casting.</summary>
    private void HandleCueFor(IReadOnlyList<string> characters, DateTime now)
    {
        List<string>? cued = null;
        lock (_gate)
        {
            double threshold = _settings.LateThresholdSeconds;
            foreach (string character in characters)
            {
                if (!_positions.ContainsKey(character))
                {
                    continue;
                }

                WatchState state = GetStateLocked(character);
                (cued ??= new List<string>()).Add(character);
                if (state.CastStartedUtc is { } started && now >= started && now - started <= RecentCastWindow)
                {
                    // A Complete Heal that started in the last few seconds (and has not fizzled) already covers this turn: no alarm.
                    state.AwaitingCast = false;
                    continue;
                }

                state.AwaitingCast = true;
                state.AlarmShown = false;
                state.CastStartedUtc = null;
                state.AlarmDueUtc = now.AddSeconds(threshold);
                state.NextAlarmUtc = state.AlarmDueUtc;
                state.DeadlineUtc = now.AddSeconds(AlarmWindowSeconds);
            }
        }

        if (cued is null)
        {
            return;
        }

        foreach (string character in cued)
        {
            try
            {
                CueReceived?.Invoke(character, now);
            }
            catch (Exception)
            {
                // a listener's failure must not stop the chain alarm
            }
        }
    }

    // ───────────────────────── the assigned cleric's own log ─────────────────────────

    private void HandleBeginCasting(string observedBy, DateTime now)
    {
        try
        {
            CastStarted?.Invoke(observedBy, now);
        }
        catch (Exception)
        {
            // a listener's failure must not stop the chain alarm
        }

        lock (_gate)
        {
            if (!_watch.TryGetValue(observedBy, out WatchState? state))
            {
                if (!_positions.ContainsKey(observedBy))
                {
                    return;
                }

                state = GetStateLocked(observedBy);
            }

            state.CastStartedUtc = now;
            if (state.AwaitingCast)
            {
                state.AwaitingCast = false;
                state.AlarmShown = false;
                _engine.CancelAlert(TimerSourceId, observedBy, AlarmText);
            }
        }
    }

    private void HandleCastFailed(string observedBy, DateTime now)
    {
        lock (_gate)
        {
            if (!_watch.TryGetValue(observedBy, out WatchState? state)
                || state.CastStartedUtc is not { } started
                || (now - started).TotalSeconds > CastRecoveryWindowSeconds)
            {
                return; // not a failed Complete Heal of the chain
            }

            state.CastStartedUtc = null;
            state.AwaitingCast = true;
            state.AlarmShown = false;
            state.AlarmDueUtc = now;
            state.NextAlarmUtc = now;
            state.DeadlineUtc = now.AddSeconds(AlarmWindowSeconds);
        }
    }

    private WatchState GetStateLocked(string characterName)
    {
        if (!_watch.TryGetValue(characterName, out WatchState? state))
        {
            state = new WatchState();
            _watch[characterName] = state;
        }

        return state;
    }

    private void CancelAlarmLocked(string characterName)
    {
        if (_watch.TryGetValue(characterName, out WatchState? state) && state.AlarmShown)
        {
            _engine.CancelAlert(TimerSourceId, characterName, AlarmText);
            state.AlarmShown = false;
        }
    }

    /// <summary>
    /// For the settings' "try a line": the position a raid line would cue (its call with the cue words), or null. The line may have
    /// the log's [timestamp] in front.
    /// </summary>
    public static int? CuedPosition(ChChainSettings settings, string line)
    {
        ChainPatterns patterns = ChainPatterns.Build(settings.Sanitized());
        string message = line.Trim();
        if (message.StartsWith('[') && message.IndexOf("] ", StringComparison.Ordinal) is > 0 and var close)
        {
            message = message[(close + 2)..];
        }

        Match say = patterns.Say.Match(message);
        if (!say.Success && message.Contains(", '", StringComparison.Ordinal))
        {
            return null; // a chat line in a channel that isn't ticked
        }

        string body = say.Success ? say.Groups["body"].Value : message.Trim('\'');
        if (!body.Contains(patterns.CueKeyword, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int slot = SlotIn(patterns, body);
        return slot > 0 ? slot : null;
    }

    /// <summary>
    /// For the settings' "try a line": which of <paramref name="names"/> a cue line calls by name ("Grumpie GO NOW!"), or null. The
    /// speaker is never cued by their own line.
    /// </summary>
    public static string? CuedName(ChChainSettings settings, string line, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        ChainPatterns patterns = ChainPatterns.Build(settings.Sanitized());
        string message = line.Trim();
        if (message.StartsWith('[') && message.IndexOf("] ", StringComparison.Ordinal) is > 0 and var close)
        {
            message = message[(close + 2)..];
        }

        Match say = patterns.Say.Match(message);
        if (!say.Success && message.Contains(", '", StringComparison.Ordinal))
        {
            return null;
        }

        string body = say.Success ? say.Groups["body"].Value : message.Trim('\'');
        string speaker = say.Success && say.Groups["caster"].Success ? say.Groups["caster"].Value : string.Empty;
        if (!body.Contains(patterns.CueKeyword, StringComparison.OrdinalIgnoreCase) || SlotIn(patterns, body) > 0)
        {
            return null;
        }

        return names.FirstOrDefault(n => n.Length > 0 && !n.Equals(speaker, StringComparison.OrdinalIgnoreCase) && NamesWord(body, n));
    }

    // ───────────────────────── patterns ─────────────────────────

    /// <summary>The raid-say pattern, the position-tag pattern and the cue keyword built from the settings.</summary>
    private sealed record ChainPatterns(Regex Say, Regex Tag, string CueKeyword)
    {
        public static ChainPatterns Build(ChChainSettings settings)
        {
            // "{N}-{N}-{N}" becomes (?<pos>\d+)\-\k<pos>\-\k<pos>: every {N} must be the same number.
            bool letters = ChChainSettings.UsesLetters(settings.PositionTagFormat);
            string tag = letters
                ? BuildTag(settings.PositionTagFormat, ChChainSettings.LetterToken, firstGroup: @"(?<pos>[A-Za-z])", repeat: @"\k<pos>")
                : BuildTag(settings.PositionTagFormat, ChChainSettings.PositionToken, firstGroup: @"(?<pos>\d+)", repeat: @"\k<pos>");

            RegexOptions options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
            TimeSpan timeout = TriggerEngineService.MatchTimeout;

            // Ream tells the raid, '...'   or   You tell your raid, '...'   (the quoted text is read only for the tag and the cue)
            // Auction, OOC and shout are public: a call there must also speak of the heal.
            var heard = new List<string>();
            var mine = new List<string>();
            var open = new List<string>();
            var openMine = new List<string>();
            foreach (string channel in settings.Channels)
            {
                (string other, string self, bool isPublic) = channel switch
                {
                    "raid" => ("tells the raid,", "You tell your raid,", false),
                    "group" => ("tells the group,", "You tell your party,", false),
                    "guild" => ("tells the guild,", "You say to your guild,", false),
                    "auction" => ("auctions,", "You auction,", true),
                    "ooc" => ("says out of character,", "You say out of character,", true),
                    "shout" => ("shouts,", "You shout,", true),
                    "say" => ("says,", "You say,", false),
                    _ => ($@"tells {Regex.Escape(channel)}\d*:\d+,", $@"You tell {Regex.Escape(channel)}\d*:\d+,", false), // "tells chchain:3,"
                };
                (isPublic ? open : heard).Add(other);
                (isPublic ? openMine : mine).Add(self);
            }

            string Alt(List<string> parts) => parts.Count == 0 ? "(?!)" : string.Join("|", parts);

            // Ream tells the raid, '...' (or the other ticked channels)   or   You tell your raid, '...'
            var say = new Regex(
                $@"^(?:(?<caster>[^\s']+) (?:{Alt(heard)}|(?<pub>{Alt(open)}))|(?:{Alt(mine)})|(?<pub>{Alt(openMine)}))\s*'(?<body>.*)'\s*$",
                options, timeout);

            // the tag anywhere in the text, but not as part of a longer number ("13-13-13" is not "3-3-3")
            // (letters: "CCC" but not inside a word)
            var tagRegex = letters
                ? new Regex($@"(?<![A-Za-z]){tag}(?![A-Za-z])", options, timeout)
                : new Regex($@"(?<!\d){tag}(?!\d)", options, timeout);

            return new ChainPatterns(say, tagRegex, settings.CueKeyword);
        }

        private static string BuildTag(string format, string positionToken, string firstGroup, string repeat)
        {
            var sb = new System.Text.StringBuilder();
            bool first = true;
            int index = 0;
            while (index < format.Length)
            {
                int token = format.IndexOf(positionToken, index, StringComparison.Ordinal);
                if (token < 0)
                {
                    sb.Append(Regex.Escape(format[index..]));
                    break;
                }

                sb.Append(Regex.Escape(format[index..token]));
                sb.Append(first ? firstGroup : repeat);
                first = false;
                index = token + positionToken.Length;
            }

            return sb.ToString();
        }
    }
}
