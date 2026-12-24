using System.Text.RegularExpressions;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Services;

/// <summary>
/// Wall-clock trigger and timer engine for every trigger-enabled log. Lines arrive as spans; each trigger's regex is first
/// run against the span (no allocation) and only a line that matches is turned into a string to read capture groups.
/// Timer start/expiry use the <c>receivedUtc</c> stamped when the line was read from disk, never the log's own timestamp.
/// <para>
/// Matching is protected by a per-match timeout, so a pathological user pattern is reported through <see cref="Error"/>
/// instead of stalling the pipeline. Timers are keyed by (trigger, character, kind, text): re-triggering the same alert
/// restarts it rather than stacking duplicates, while the same trigger on two characters yields two timers.
/// </para>
/// </summary>
public sealed partial class TriggerEngineService : ITriggerLineSink
{
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(50);

    private sealed class CompiledTrigger
    {
        public CompiledTrigger(TriggerDefinition definition, Regex regex)
        {
            Definition = definition;
            Regex = regex;
            if (definition.Characters is { Count: > 0 } characters)
            {
                Characters = new HashSet<string>(characters, StringComparer.OrdinalIgnoreCase);
            }

            MeGroup = regex.GroupNumberFromName(Sharing.Import.ForeignTriggerConverter.CharacterGroup);
            if (definition.EndEarlyPatterns is { Count: > 0 } enders)
            {
                EndEarly = enders.Select(p => new Regex(p, RegexOptions.CultureInvariant, MatchTimeout)).ToArray();
            }

            if (!string.IsNullOrWhiteSpace(definition.PreviousPattern))
            {
                Previous = new Regex(definition.PreviousPattern, RegexOptions.CultureInvariant, MatchTimeout);
            }

            TargetGroup = FirstTargetGroup(regex);
        }

        /// <summary>The line that must come first, or null.</summary>
        public Regex? Previous { get; }

        /// <summary>The group a per-target timer is keyed by (the first captured group that is not the character), or -1.</summary>
        public int TargetGroup { get; }

        /// <summary>The rule this definition belongs to (its own id when none was given).</summary>
        public Guid Group => Definition.GroupId == Guid.Empty ? Definition.Id : Definition.GroupId;

        /// <summary>Lines that end this trigger's running timers early, or null.</summary>
        public Regex[]? EndEarly { get; }

        /// <summary>True when firing this trigger needs a timer plan (warning, ended alert or repeat).</summary>
        public bool NeedsPlan =>
            Definition.Actions.HasFlag(TriggerActions.CountdownTimer)
            && (Definition.WarningSeconds > 0 || Definition.EndedText is not null || Definition.EndedSpeak is not null || Definition.EndedSound is not null
                || Definition.EarlyText is not null || Definition.EarlySpeak is not null || Definition.RepeatCount >= 0);

        /// <summary>True when firing this trigger needs more than the plain restart of its countdown.</summary>
        public bool NeedsExtras =>
            NeedsPlan || (Definition.Actions.HasFlag(TriggerActions.CountdownTimer)
                && ((Definition.RestartMode is not TimerRestartMode.Restart and not TimerRestartMode.PerTarget) || Definition.CountUp));

        /// <summary>The group an imported GINA-style {C} became (-1 when none): it must hold the log's own character.</summary>
        public int MeGroup { get; }

        public TriggerDefinition Definition { get; }
        public Regex Regex { get; }
        public HashSet<string>? Characters { get; }
    }

    private readonly record struct TimerKey(Guid TriggerId, string Character, TimerKind Kind, string Text, string Server = "");

    private readonly record struct PauseState(DateTime At, bool Hidden, bool IncludeSongs);

    /// <summary>The rendered texts a running trigger countdown needs later (warning, ended alert), and its repeats.</summary>
    private sealed record TimerExtras(
        TriggerDefinition Definition, string? WarnText, string? WarnSpeak, string? EndText, string? EndSpeak, string? EarlyText = null, string? EarlySpeak = null)
    {
        public bool NeedsPlan =>
            Definition.WarningSeconds > 0 || EndText is not null || EndSpeak is not null || Definition.EndedSound is not null
            || EarlyText is not null || EarlySpeak is not null || Definition.RepeatCount >= 0;
    }

    /// <summary>A trigger countdown with a warning, an ended alert or repeats, followed by <see cref="Tick"/>.</summary>
    private sealed class TimerPlan
    {
        public required TimerExtras Extras { get; init; }
        public required long BarId { get; set; }
        public required DateTime ExpiresUtc { get; set; }
        public required double DurationSeconds { get; set; }
        public bool Warned { get; set; }

        /// <summary>-1: none. 0: until ended early. N: N more runs.</summary>
        public int RepeatsLeft { get; set; }
    }

    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);
    private readonly Dictionary<TimerKey, TimerPlan> _plans = new();
    private readonly Timer? _tickTimer;
    private long _anotherCounter;

    // Per rule and character: when the "only after" line was last seen, and how many times the rule fired. Variables per character.
    private readonly Dictionary<(Guid Group, string Character), DateTime> _previousSeen = new();
    private readonly Dictionary<(Guid Group, string Character), int> _counters = new();
    private readonly Dictionary<(string Character, string Name), string> _variables = new();
    private readonly Dictionary<Guid, DateTime> _snoozed = new();

    /// <summary>Mutes a rule (all its definitions, every character) until <paramref name="untilUtc"/> (DateTime.MaxValue: until restart).</summary>
    public void Snooze(Guid groupId, DateTime untilUtc)
    {
        lock (_gate)
        {
            _snoozed[groupId] = untilUtc;
        }
    }

    public void Unsnooze(Guid groupId)
    {
        lock (_gate)
        {
            _snoozed.Remove(groupId);
        }
    }

    /// <summary>When the rule's snooze ends, or null when it is not snoozed at <paramref name="nowUtc"/>.</summary>
    public DateTime? SnoozedUntil(Guid groupId, DateTime nowUtc)
    {
        lock (_gate)
        {
            return IsSnoozedLocked(groupId, nowUtc) ? _snoozed[groupId] : null;
        }
    }

    private bool IsSnoozedLocked(Guid groupId, DateTime nowUtc)
    {
        if (!_snoozed.TryGetValue(groupId, out DateTime until))
        {
            return false;
        }

        if (until > nowUtc)
        {
            return true;
        }

        _snoozed.Remove(groupId);
        return false;
    }

    /// <summary>A variable's value for a character (null when unset).</summary>
    public string? GetVariable(string character, string name)
    {
        lock (_gate)
        {
            return _variables.TryGetValue((character.ToLowerInvariant(), name.ToLowerInvariant()), out string? v) ? v : null;
        }
    }

    /// <summary>
    /// Removes one alert or bar now (overlay right-click "Dismiss"); its warning, ended alert and repeats go with it. Returns false when
    /// it was not showing.
    /// </summary>
    public bool Dismiss(long barId)
    {
        lock (_gate)
        {
            foreach (KeyValuePair<TimerKey, ActiveTimerSnapshot> pair in _timers)
            {
                if (pair.Value.Id == barId)
                {
                    _timers.Remove(pair.Key);
                    _plans.Remove(pair.Key);
                    PublishLocked();
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The first captured group that is not the character's own (a per-target timer's target), or -1.</summary>
    private static int FirstTargetGroup(Regex regex)
    {
        foreach (int number in regex.GetGroupNumbers())
        {
            if (number == 0)
            {
                continue;
            }

            string name = regex.GroupNameFromNumber(number);
            if (name != Sharing.Import.ForeignTriggerConverter.CharacterGroup && !name.Equals("TS", StringComparison.Ordinal))
            {
                return number;
            }
        }

        return -1;
    }

    /// <param name="autoTick">True to run <see cref="Tick"/> about four times a second (the app). Tests call it themselves.</param>
    public TriggerEngineService(bool autoTick = false)
    {
        if (autoTick)
        {
            _tickTimer = new Timer(_ => Tick(DateTime.UtcNow), null, TickInterval, TickInterval);
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<TimerKey, ActiveTimerSnapshot> _timers = new();
    private readonly Dictionary<(Guid Source, string Subject, string Server), PauseState> _paused = new();
    private CompiledTrigger[] _compiled = Array.Empty<CompiledTrigger>();
    private TriggerSnapshot _snapshot = TriggerSnapshot.Empty;
    private long _version;
    private long _nextTimerId;

    /// <summary>Raised on the calling thread (the pipeline consumer for live lines) whenever a trigger matches, after timers are updated.</summary>
    public event Action<TriggerFiredEvent>? TriggerFired;

    /// <summary>Raised for regex timeouts and exceptions from <see cref="TriggerFired"/> handlers.</summary>
    public event Action<Exception>? Error;

    /// <summary>Latest running alerts/timers. Safe to read from any thread without locking.</summary>
    public TriggerSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>
    /// Replaces the active trigger set. Disabled triggers are skipped; triggers with an empty or invalid pattern are
    /// returned as errors and skipped while the rest stay active. Running timers are left alone.
    /// </summary>
    public IReadOnlyList<TriggerCompileError> SetTriggers(IEnumerable<TriggerDefinition> triggers)
    {
        ArgumentNullException.ThrowIfNull(triggers);

        CompiledTrigger[] compiled = Compile(triggers, out List<TriggerCompileError> errors);
        CompiledTrigger[] before = Volatile.Read(ref _compiled);
        lock (_gate)
        {
            var now = new HashSet<Guid>(compiled.Select(t => t.Definition.Id));
            foreach (CompiledTrigger t in before)
            {
                if (!now.Contains(t.Definition.Id))
                {
                    _turnedOff.Add(t.Definition.Id);
                }
            }

            _turnedOff.ExceptWith(now);
        }

        Volatile.Write(ref _compiled, compiled);
        return errors;
    }

    private readonly HashSet<Guid> _turnedOff = new();

    /// <summary>
    /// False when an alert from <paramref name="triggerId"/> should no longer be spoken: the trigger was turned off or removed, or its
    /// rule (<paramref name="groupId"/>) is snoozed. Alerts that don't come from a trigger always play.
    /// </summary>
    public bool MayStillAlert(Guid triggerId, Guid groupId, DateTime nowUtc)
    {
        lock (_gate)
        {
            return !_turnedOff.Contains(triggerId) && (groupId == Guid.Empty || !IsSnoozedLocked(groupId, nowUtc));
        }
    }

    /// <summary>
    /// Evaluates <paramref name="definitions"/> against one line as if it had just been read from <paramref name="characterName"/>'s
    /// log, without touching the active trigger set. Matches update timers, raise <see cref="TriggerFired"/> and are returned.
    /// Used by the editor's "Test / Fire" button and the overlay self-test. Disabled definitions are ignored.
    /// </summary>
    public IReadOnlyList<TriggerFiredEvent> Test(
        IEnumerable<TriggerDefinition> definitions,
        string characterName,
        string message,
        DateTime receivedUtc)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        CompiledTrigger[] compiled = Compile(definitions, out _);
        return Process(compiled, characterName, message, receivedUtc);
    }

    /// <summary>
    /// Starts (or restarts) a countdown bar that was not produced by a trigger, e.g. by the buff tracker. A bar is identified by
    /// (<paramref name="sourceId"/>, <paramref name="subject"/>, <paramref name="label"/>, <paramref name="server"/>), so calling this again resets it.
    /// </summary>
    /// <param name="sourceId">Identifies the feature that owns the bar.</param>
    /// <param name="sourceName">Shown as the bar's trigger name.</param>
    /// <param name="subject">Whom the bar is about (shown as the bar's character).</param>
    public void StartTimer(
        Guid sourceId,
        string sourceName,
        string subject,
        string label,
        double durationSeconds,
        DateTime nowUtc,
        TimerOverlayCategory category = TimerOverlayCategory.RaidTriggers,
        string? note = null,
        string server = "")
    {
        if (durationSeconds <= 0)
        {
            return;
        }

        lock (_gate)
        {
            PruneLocked(nowUtc);
            var key = new TimerKey(sourceId, subject, TimerKind.Countdown, label, ServerKey(server));
            if (key.Server.Length > 0)
            {
                _timers.Remove(key with { Server = string.Empty }); // the same bar, saved before bars had a server
            }

            ActiveTimerSnapshot timer = new(
                ++_nextTimerId, sourceId, sourceName, subject, TimerKind.Countdown, label,
                nowUtc, nowUtc.AddSeconds(durationSeconds), durationSeconds, category)
            {
                Note = note ?? string.Empty,
                Server = server,
            };
            if (_paused.TryGetValue(PauseKey(sourceId, subject, server), out PauseState pause) && (pause.IncludeSongs || category != TimerOverlayCategory.Songs))
            {
                timer = timer with { PausedUtc = nowUtc, Hidden = pause.Hidden }; // started while the character's clock is stopped
            }

            _timers[key] = timer;
            PublishLocked();
        }
    }

    /// <summary>
    /// Whether <paramref name="timer"/> belongs to the subject (a character) of a pause request: same source, same name and server
    /// (capitals ignored), and a countdown bar.
    /// </summary>
    private static bool IsSubjectBar(ActiveTimerSnapshot timer, Guid sourceId, string subject, string server) =>
        timer.TriggerId == sourceId && timer.Kind == TimerKind.Countdown
        && string.Equals(timer.CharacterName, subject, StringComparison.OrdinalIgnoreCase)
        && string.Equals(timer.Server, server, StringComparison.OrdinalIgnoreCase);

    private static string ServerKey(string server) => server.ToLowerInvariant();

    private static (Guid Source, string Subject, string Server) PauseKey(Guid sourceId, string subject, string server) =>
        (sourceId, subject.Trim().ToLowerInvariant(), ServerKey(server));

    // The bar of that server, or the same bar from before bars had a server.
    private bool RemoveLocked(TimerKey key, out ActiveTimerSnapshot? removed) =>
        _timers.Remove(key, out removed) || (key.Server.Length > 0 && _timers.Remove(key with { Server = string.Empty }, out removed));

    /// <summary>
    /// Gives the bars and stopped clock saved for <paramref name="subject"/> before bars had a server to <paramref name="server"/>.
    /// </summary>
    public void AdoptSubject(Guid sourceId, string subject, string server)
    {
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrEmpty(server))
        {
            return;
        }

        lock (_gate)
        {
            if (_paused.Remove(PauseKey(sourceId, subject, string.Empty), out PauseState pause))
            {
                _paused[PauseKey(sourceId, subject, server)] = pause;
            }

            foreach (TimerKey old in _timers.Where(p => IsSubjectBar(p.Value, sourceId, subject.Trim(), string.Empty)).Select(p => p.Key).ToList())
            {
                _timers.Remove(old, out ActiveTimerSnapshot? bar);
                _timers.TryAdd(old with { Server = ServerKey(server) }, bar! with { Server = server });
            }

            PublishLocked();
        }
    }

    /// <summary>
    /// Stops the clock of every bar of <paramref name="subject"/> from <paramref name="sourceId"/> (bars started later while it is stopped
    /// start stopped too). <paramref name="hidden"/> also keeps the bars off the overlays. Bars in the Songs overlay are left running
    /// unless <paramref name="includeSongs"/> is true. Calling it again changes the hidden and songs settings and keeps the original stop time.
    /// </summary>
    public void PauseSubject(Guid sourceId, string subject, DateTime nowUtc, bool hidden, bool includeSongs, string server = "")
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return;
        }

        lock (_gate)
        {
            var key = PauseKey(sourceId, subject, server);
            DateTime at = _paused.TryGetValue(key, out PauseState existing) ? existing.At : nowUtc;
            _paused[key] = new PauseState(at, hidden, includeSongs);
            foreach (TimerKey timerKey in _timers.Keys.ToList())
            {
                ActiveTimerSnapshot timer = _timers[timerKey];
                if (!IsSubjectBar(timer, sourceId, subject.Trim(), server))
                {
                    continue;
                }

                bool applies = includeSongs || timer.Category != TimerOverlayCategory.Songs;
                _timers[timerKey] = applies
                    ? timer with { PausedUtc = timer.PausedUtc ?? nowUtc, Hidden = hidden }
                    : timer;
            }

            PublishLocked();
        }
    }

    /// <summary>Starts the clock again for the bars <see cref="PauseSubject"/> stopped: each one gets back the time it was stopped for.</summary>
    public void ResumeSubject(Guid sourceId, string subject, DateTime nowUtc, string server = "")
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return;
        }

        lock (_gate)
        {
            _paused.Remove(PauseKey(sourceId, subject, server));
            foreach (TimerKey timerKey in _timers.Keys.ToList())
            {
                ActiveTimerSnapshot timer = _timers[timerKey];
                if (!IsSubjectBar(timer, sourceId, subject.Trim(), server) || timer.PausedUtc is not { } pausedAt)
                {
                    continue;
                }

                TimeSpan stopped = nowUtc > pausedAt ? nowUtc - pausedAt : TimeSpan.Zero;
                _timers[timerKey] = timer with
                {
                    StartedUtc = timer.StartedUtc + stopped,
                    ExpiresUtc = timer.ExpiresUtc + stopped,
                    PausedUtc = null,
                    Hidden = false,
                };
            }

            PublishLocked();
        }
    }

    /// <summary>Removes every bar of <paramref name="subject"/> from <paramref name="sourceId"/> (a character who died loses their buffs). Returns how many.</summary>
    public int CancelSubject(Guid sourceId, string subject, string server = "")
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return 0;
        }

        lock (_gate)
        {
            List<TimerKey> doomed = _timers
                .Where(p => IsSubjectBar(p.Value, sourceId, subject.Trim(), server))
                .Select(p => p.Key)
                .ToList();
            foreach (TimerKey key in doomed)
            {
                _timers.Remove(key);
            }

            if (doomed.Count > 0)
            {
                PublishLocked();
            }

            return doomed.Count;
        }
    }

    /// <summary>True when <paramref name="subject"/>'s bars from <paramref name="sourceId"/> are stopped right now.</summary>
    public bool IsSubjectPaused(Guid sourceId, string subject, string server = "")
    {
        lock (_gate)
        {
            return _paused.ContainsKey(PauseKey(sourceId, subject, server));
        }
    }

    /// <summary>The bars of <paramref name="sourceId"/> as they are now, for saving to disk.</summary>
    public IReadOnlyList<ActiveTimerSnapshot> BarsOf(Guid sourceId)
    {
        lock (_gate)
        {
            return _timers.Values.Where(t => t.TriggerId == sourceId && t.Kind == TimerKind.Countdown).OrderBy(t => t.Id).ToList();
        }
    }

    /// <summary>
    /// Puts back a bar saved by an earlier run. A bar that was running keeps its end time (the game's clock kept going); a bar that was
    /// stopped keeps the time it had left and stays stopped until <see cref="ResumeSubject"/>. A bar that has run out is dropped.
    /// </summary>
    public bool RestoreBar(ActiveTimerSnapshot saved, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ActiveTimerSnapshot bar = saved;
        if (saved.PausedUtc is { } pausedAt)
        {
            double left = Math.Max(0.0, (saved.ExpiresUtc - pausedAt).TotalSeconds);
            if (left <= 0)
            {
                return false;
            }

            DateTime expires = nowUtc.AddSeconds(left);
            bar = saved with { ExpiresUtc = expires, StartedUtc = expires.AddSeconds(-saved.DurationSeconds), PausedUtc = nowUtc };
        }
        else if (saved.ExpiresUtc <= nowUtc)
        {
            return false;
        }

        lock (_gate)
        {
            _timers[new TimerKey(bar.TriggerId, bar.CharacterName, TimerKind.Countdown, bar.Text, ServerKey(bar.Server))] = bar with { Id = ++_nextTimerId };
            PublishLocked();
        }

        return true;
    }

    /// <summary>Marks a subject as stopped without a bar yet (used when saved state is put back).</summary>
    public void RestorePausedSubject(Guid sourceId, string subject, DateTime nowUtc, bool hidden, bool includeSongs, string server = "")
    {
        lock (_gate)
        {
            _paused[PauseKey(sourceId, subject, server)] = new PauseState(nowUtc, hidden, includeSongs);
        }
    }

    /// <summary>
    /// Speaks <paramref name="audioText"/> through the same <see cref="TriggerFired"/> event trigger audio uses, without a
    /// trigger or a timer behind it (e.g. a raid boss warning).
    /// </summary>
    public void PublishAudio(Guid sourceId, string sourceName, string characterName, string audioText, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(audioText))
        {
            return;
        }

        var fired = new TriggerFiredEvent(
            sourceId, sourceName, characterName, TriggerActions.Audio, audioText, audioText, null, 0, nowUtc);
        try
        {
            TriggerFired?.Invoke(fired);
        }
        catch (Exception ex)
        {
            Error?.Invoke(ex);
        }
    }

    /// <summary>Removes a bar started with <see cref="StartTimer"/>. Returns false if it was not running.</summary>
    /// <summary>
    /// Replaces a running countdown with a short green "cured" bar: the bar with <paramref name="label"/> is removed and a bar reading
    /// <paramref name="curedText"/> runs for <paramref name="showSeconds"/> in the same overlay. Returns false when no such bar was running.
    /// </summary>
    public bool CureTimer(Guid sourceId, string subject, string label, string curedText, double showSeconds, DateTime nowUtc, string server = "")
    {
        lock (_gate)
        {
            if (!RemoveLocked(new TimerKey(sourceId, subject, TimerKind.Countdown, label, ServerKey(server)), out ActiveTimerSnapshot? old) || old is null)
            {
                return false;
            }

            if (showSeconds > 0)
            {
                _timers[new TimerKey(sourceId, subject, TimerKind.Countdown, curedText, ServerKey(old.Server))] = new ActiveTimerSnapshot(
                    ++_nextTimerId, sourceId, old.TriggerName, subject, TimerKind.Countdown, curedText,
                    nowUtc, nowUtc.AddSeconds(showSeconds), showSeconds, old.Category)
                {
                    Cured = true,
                    Server = old.Server,
                };
            }

            PublishLocked();
            return true;
        }
    }

    public bool CancelTimer(Guid sourceId, string subject, string label, string server = "")
    {
        lock (_gate)
        {
            if (!RemoveLocked(new TimerKey(sourceId, subject, TimerKind.Countdown, label, ServerKey(server)), out _))
            {
                return false;
            }

            PublishLocked();
            return true;
        }
    }

    /// <summary>
    /// Shows (or refreshes) a flash banner that was not produced by a trigger, e.g. the Complete Heal late-cast alarm. Like
    /// <see cref="StartTimer"/>, an alert is identified by (<paramref name="sourceId"/>, <paramref name="subject"/>, <paramref name="text"/>).
    /// </summary>
    public void StartAlert(
        Guid sourceId,
        string sourceName,
        string subject,
        string text,
        double durationSeconds,
        DateTime nowUtc,
        TimerOverlayCategory category = TimerOverlayCategory.RaidTriggers,
        string server = "")
    {
        if (durationSeconds <= 0)
        {
            return;
        }

        lock (_gate)
        {
            PruneLocked(nowUtc);
            var key = new TimerKey(sourceId, subject, TimerKind.TextAlert, text, ServerKey(server));
            _timers[key] = new ActiveTimerSnapshot(
                ++_nextTimerId, sourceId, sourceName, subject, TimerKind.TextAlert, text,
                nowUtc, nowUtc.AddSeconds(durationSeconds), durationSeconds, category)
            {
                Server = server,
            };
            PublishLocked();
        }
    }

    /// <summary>Removes an alert started with <see cref="StartAlert"/>. Returns false if it was not showing.</summary>
    public bool CancelAlert(Guid sourceId, string subject, string text)
    {
        lock (_gate)
        {
            if (!_timers.Remove(new TimerKey(sourceId, subject, TimerKind.TextAlert, text)))
            {
                return false;
            }

            PublishLocked();
            return true;
        }
    }

    /// <summary>Removes every running alert and timer.</summary>
    public void ClearTimers()
    {
        lock (_gate)
        {
            _timers.Clear();
            _plans.Clear();
            _counters.Clear();
            PublishLocked();
        }
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        CompiledTrigger[] triggers = Volatile.Read(ref _compiled);
        if (triggers.Length == 0)
        {
            return;
        }

        Process(triggers, characterName, message, receivedUtc);
    }

    private static CompiledTrigger[] Compile(IEnumerable<TriggerDefinition> triggers, out List<TriggerCompileError> errors)
    {
        var compiled = new List<CompiledTrigger>();
        errors = new List<TriggerCompileError>();

        foreach (TriggerDefinition trigger in triggers)
        {
            if (!trigger.IsEnabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(trigger.Pattern))
            {
                errors.Add(new TriggerCompileError(trigger, "Pattern is empty."));
                continue;
            }

            try
            {
                var regex = new Regex(trigger.Pattern, RegexOptions.CultureInvariant, MatchTimeout);
                compiled.Add(new CompiledTrigger(trigger, regex));
            }
            catch (ArgumentException ex) // RegexParseException derives from ArgumentException
            {
                errors.Add(new TriggerCompileError(trigger, ex.Message));
            }
        }

        return compiled.ToArray();
    }

    private IReadOnlyList<TriggerFiredEvent> Process(
        CompiledTrigger[] triggers,
        string characterName,
        ReadOnlySpan<char> message,
        DateTime receivedUtc)
    {
        string? line = null; // materialized once, and only if some trigger matches
        List<TriggerFiredEvent>? fired = null;
        List<TimerExtras?>? extras = null;
        HashSet<Guid>? endedEarly = null;
        List<Guid>? previousHits = null;
        List<(string Key, VariableChange Change, string Value)>? changes = null;
        HashSet<Guid>? counted = null;
        string who = characterName.ToLowerInvariant();

        foreach (CompiledTrigger trigger in triggers)
        {
            if (trigger.EndEarly is { } enders)
            {
                try
                {
                    foreach (Regex ender in enders)
                    {
                        if (ender.IsMatch(message))
                        {
                            (endedEarly ??= new HashSet<Guid>()).Add(trigger.Definition.Id);
                            break;
                        }
                    }
                }
                catch (RegexMatchTimeoutException ex)
                {
                    Error?.Invoke(ex);
                }
            }

            if (trigger.Characters is not null && !trigger.Characters.Contains(characterName))
            {
                continue;
            }

            try
            {
                if (trigger.Previous is { } previous && previous.IsMatch(message))
                {
                    (previousHits ??= new List<Guid>()).Add(trigger.Group);
                }

                if (!trigger.Regex.IsMatch(message))
                {
                    continue;
                }

                line ??= message.ToString();
                Match match = trigger.Regex.Match(line);
                if (!match.Success
                    || (trigger.MeGroup >= 0 && !match.Groups[trigger.MeGroup].Value.Equals(characterName, StringComparison.OrdinalIgnoreCase))
                    || !NumbersHold(trigger.Definition, match))
                {
                    continue;
                }

                TriggerDefinition def = trigger.Definition;
                int count;
                lock (_gate)
                {
                    if (IsSnoozedLocked(trigger.Group, receivedUtc))
                    {
                        continue;
                    }

                    if (trigger.Previous is not null
                        && (!_previousSeen.TryGetValue((trigger.Group, who), out DateTime seen)
                            || (receivedUtc - seen).TotalSeconds > def.PreviousWithinSeconds || receivedUtc < seen))
                    {
                        continue;
                    }

                    if (def.Conditions is { } conditions
                        && !conditions.All(c => c.Holds(_variables.TryGetValue((who, c.Name.ToLowerInvariant()), out string? v) ? v : null)))
                    {
                        continue;
                    }

                    _counters.TryGetValue((trigger.Group, who), out count);
                    if ((counted ??= new HashSet<Guid>()).Add(trigger.Group))
                    {
                        _counters[(trigger.Group, who)] = ++count;
                    }
                }

                (fired ??= new List<TriggerFiredEvent>()).Add(Build(trigger, match, characterName, receivedUtc, line, count));
                (extras ??= new List<TimerExtras?>()).Add(trigger.NeedsExtras ? BuildExtras(trigger, match, characterName, line, count) : null);
                if (def.Variable is { } change)
                {
                    string value = change.Action == VariableAction.Set
                        ? TriggerTemplate.Render(WithCounter(change.Value, count), trigger.Regex, match, characterName, def.Name, line)
                        : string.Empty;
                    (changes ??= new()).Add((change.Name.ToLowerInvariant(), change, value));
                }
            }
            catch (RegexMatchTimeoutException ex)
            {
                Error?.Invoke(ex);
            }
        }

        if (previousHits is not null || changes is not null)
        {
            lock (_gate)
            {
                foreach (Guid group in previousHits ?? Enumerable.Empty<Guid>())
                {
                    _previousSeen[(group, who)] = receivedUtc;
                }

                foreach ((string key, VariableChange change, string value) in changes ?? Enumerable.Empty<(string, VariableChange, string)>())
                {
                    switch (change.Action)
                    {
                        case VariableAction.Clear:
                            _variables.Remove((who, key));
                            break;
                        case VariableAction.Add:
                            double n = _variables.TryGetValue((who, key), out string? old)
                                && double.TryParse(old, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
                            _variables[(who, key)] = (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            break;
                        default:
                            _variables[(who, key)] = value;
                            break;
                    }
                }
            }
        }

        if (endedEarly is not null)
        {
            List<TriggerFiredEvent>? early = null;
            lock (_gate)
            {
                if (EndEarlyLocked(endedEarly, triggers, ref early, receivedUtc))
                {
                    UpsertAlertsLocked(early);
                    PublishLocked();
                }
            }

            Raise(early);
        }

        if (fired is null)
        {
            return Array.Empty<TriggerFiredEvent>();
        }

        lock (_gate)
        {
            // A line several characters' logs saw (a boss emote, a raid shout) alerts once, under the log that saw it first. Lines about
            // yourself ("Your protective skin fades.") are each character's own and alert for each of them.
            if (IsAboutYou(line!))
            {
                // A line about you (an AoE that hit every character you play) shows and speaks once when several of your characters'
                // logs fire the same trigger with the same words; each character still gets its own timer.
                for (int i = 0; i < fired.Count; i++)
                {
                    TriggerFiredEvent e = fired[i];
                    TriggerActions drop = TriggerActions.None;
                    if ((e.Actions & TriggerActions.TextOverlay) != 0 && _yourAlerts.IsRepeat(e.TriggerId + "|text|" + e.DisplayText, receivedUtc, characterName))
                    {
                        drop |= TriggerActions.TextOverlay;
                    }

                    if ((e.Actions & TriggerActions.Audio) != 0
                        && _yourAlerts.IsRepeat(e.TriggerId + "|audio|" + e.AudioText + "|" + e.AudioFilePath, receivedUtc, characterName))
                    {
                        drop |= TriggerActions.Audio;
                    }

                    if (drop != TriggerActions.None)
                    {
                        fired[i] = e with { Actions = e.Actions & ~drop };
                    }
                }
            }
            else
            {
                for (int i = fired.Count - 1; i >= 0; i--)
                {
                    if (_sharedLines.IsRepeat(fired[i].TriggerId + "|" + line, receivedUtc, characterName))
                    {
                        fired.RemoveAt(i);
                        extras!.RemoveAt(i);
                    }
                }

                if (fired.Count == 0)
                {
                    return Array.Empty<TriggerFiredEvent>();
                }
            }

            PruneLocked(receivedUtc);
            for (int i = 0; i < fired.Count; i++)
            {
                ApplyLocked(fired[i], extras![i]);
            }

            PublishLocked();
        }

        foreach (TriggerFiredEvent e in fired)
        {
            try
            {
                TriggerFired?.Invoke(e);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }

        return fired;
    }

    private readonly RepeatFilter _sharedLines = new();
    private readonly RepeatFilter _yourAlerts = new();

    /// <summary>True when the line is about the log's own character: "You", "Your", "yourself" and so on as a word.</summary>
    public static bool IsAboutYou(string line) => AboutYouRegex().IsMatch(line);

    [GeneratedRegex(@"\b(?:you|your|yours|yourself)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AboutYouRegex();

    /// <summary>True when every number check on the trigger holds for this match (a group that is missing or not a number fails).</summary>
    private static bool NumbersHold(TriggerDefinition def, Match match)
    {
        if (def.NumberChecks is not { Count: > 0 } checks)
        {
            return true;
        }

        foreach (NumberCheck check in checks)
        {
            Group g = match.Groups[check.Group];
            if (!g.Success || !double.TryParse(g.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n)
                || !check.Holds(n))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Puts the fire count in for <c>${Counter}</c> (any capitals).</summary>
    private static string WithCounter(string template, int count) =>
        template.Contains("${", StringComparison.Ordinal)
            ? CounterToken().Replace(template, count.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : template;

    [GeneratedRegex(@"\$\{counter\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CounterToken();

    /// <summary>A time from the line ("1:30", "1:02:03", "90") in seconds, or 0 when it is not one.</summary>
    public static double ParseDuration(string text)
    {
        string[] parts = text.Trim().Split(':');
        if (parts.Length is < 1 or > 3)
        {
            return 0;
        }

        double total = 0;
        foreach (string part in parts)
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n))
            {
                return 0;
            }

            total = (total * 60) + n;
        }

        return total;
    }

    private static TriggerFiredEvent Build(CompiledTrigger trigger, Match match, string characterName, DateTime receivedUtc, string line, int count)
    {
        TriggerDefinition def = trigger.Definition;
        string display = TriggerTemplate.Render(WithCounter(def.DisplayText, count), trigger.Regex, match, characterName, def.Name, line);
        double duration = def.EffectiveDurationSeconds;
        if (def.Actions.HasFlag(TriggerActions.CountdownTimer))
        {
            if (def.DurationGroup is { } group && match.Groups[group] is { Success: true } time && ParseDuration(time.Value) is > 0 and var fromLine)
            {
                duration = Math.Min(fromLine, 86400);
            }

            if (def.RestartMode == TimerRestartMode.PerTarget && trigger.TargetGroup > 0 && match.Groups[trigger.TargetGroup] is { Success: true } target
                && target.Value.Length > 0 && !display.Contains(target.Value, StringComparison.OrdinalIgnoreCase))
            {
                display += ": " + target.Value; // each target its own bar
            }
        }

        string? audioText = null;
        if (def.Actions.HasFlag(TriggerActions.Audio))
        {
            if (def.AudioText is not null)
            {
                audioText = TriggerTemplate.Render(WithCounter(def.AudioText, count), trigger.Regex, match, characterName, def.Name, line);
            }
            else if (string.IsNullOrWhiteSpace(def.AudioFilePath))
            {
                audioText = display; // no explicit TTS text and no sound file: speak the display text
            }
        }

        return new TriggerFiredEvent(
            def.Id, def.Name, characterName, def.Actions, display, audioText,
            def.AudioFilePath, duration, receivedUtc, def.OverlayCategory)
        {
            GroupId = trigger.Group,
            ClipboardText = def.ClipboardText is null
                ? null
                : TriggerTemplate.Render(WithCounter(def.ClipboardText, count), trigger.Regex, match, characterName, def.Name, line),
        };
    }

    private static TimerExtras BuildExtras(CompiledTrigger trigger, Match match, string characterName, string line, int count)
    {
        TriggerDefinition def = trigger.Definition;
        string? Render(string? template) =>
            template is null ? null : TriggerTemplate.Render(WithCounter(template, count), trigger.Regex, match, characterName, def.Name, line);

        return new TimerExtras(
            def,
            def.WarningSeconds > 0 ? Render(def.WarningText) : null,
            def.WarningSeconds > 0 ? Render(def.WarningSpeak) : null,
            Render(def.EndedText),
            Render(def.EndedSpeak),
            Render(def.EarlyText),
            Render(def.EarlySpeak));
    }

    private void ApplyLocked(TriggerFiredEvent e, TimerExtras? extras)
    {
        if (e.Actions.HasFlag(TriggerActions.TextOverlay))
        {
            Upsert(new TimerKey(e.TriggerId, e.CharacterName, TimerKind.TextAlert, e.DisplayText), e, TimerKind.TextAlert);
        }

        if (e.Actions.HasFlag(TriggerActions.CountdownTimer))
        {
            var key = new TimerKey(e.TriggerId, e.CharacterName, TimerKind.Countdown, e.DisplayText);
            TimerRestartMode mode = extras?.Definition.RestartMode ?? TimerRestartMode.Restart;
            if (mode != TimerRestartMode.Restart && _timers.TryGetValue(key, out ActiveTimerSnapshot? running) && !running.IsExpired(e.ReceivedUtc))
            {
                if (mode == TimerRestartMode.Ignore)
                {
                    return;
                }

                key = key with { Text = e.DisplayText + "\u0001" + ++_anotherCounter }; // another bar beside the running one
            }

            ActiveTimerSnapshot bar = Upsert(key, e, TimerKind.Countdown, extras?.Definition.CountUp == true);
            if (extras is { NeedsPlan: true })
            {
                _plans[key] = new TimerPlan
                {
                    Extras = extras,
                    BarId = bar.Id,
                    ExpiresUtc = bar.ExpiresUtc,
                    DurationSeconds = bar.DurationSeconds,
                    RepeatsLeft = extras.Definition.RepeatCount,
                };
            }
            else
            {
                _plans.Remove(key);
            }
        }
    }

    private ActiveTimerSnapshot Upsert(TimerKey key, TriggerFiredEvent e, TimerKind kind, bool countUp = false)
    {
        var bar = new ActiveTimerSnapshot(
            ++_nextTimerId, e.TriggerId, e.TriggerName, e.CharacterName, kind, e.DisplayText,
            e.ReceivedUtc, e.ReceivedUtc.AddSeconds(e.DurationSeconds), e.DurationSeconds, e.Category)
        {
            GroupId = e.GroupId,
            CountUp = countUp,
        };
        _timers[key] = bar;
        return bar;
    }

    private void UpsertAlertsLocked(List<TriggerFiredEvent>? alerts)
    {
        foreach (TriggerFiredEvent e in alerts?.Where(e => e.Actions.HasFlag(TriggerActions.TextOverlay)) ?? Enumerable.Empty<TriggerFiredEvent>())
        {
            Upsert(new TimerKey(e.TriggerId, e.CharacterName, TimerKind.TextAlert, e.DisplayText), e, TimerKind.TextAlert);
        }
    }

    private void Raise(List<TriggerFiredEvent>? events)
    {
        foreach (TriggerFiredEvent e in events ?? Enumerable.Empty<TriggerFiredEvent>())
        {
            try
            {
                TriggerFired?.Invoke(e);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }
    }

    /// <summary>
    /// Removes the running countdowns (and their plans) of the triggers whose early-end phrase a line matched, gives their ended-early
    /// alerts and starts their fire counts over.
    /// </summary>
    private bool EndEarlyLocked(HashSet<Guid> triggerIds, CompiledTrigger[] triggers, ref List<TriggerFiredEvent>? alerts, DateTime nowUtc)
    {
        bool changed = false;
        foreach (TimerKey key in _plans.Keys.Where(k => triggerIds.Contains(k.TriggerId)).ToList())
        {
            TimerPlan plan = _plans[key];
            if (_timers.TryGetValue(key, out ActiveTimerSnapshot? bar) && bar.Id == plan.BarId && !bar.IsExpired(nowUtc))
            {
                AddAlert(ref alerts, key, plan.Extras.Definition, plan.Extras.EarlyText, plan.Extras.EarlySpeak, null, nowUtc);
            }

            _plans.Remove(key);
        }

        List<TimerKey> keys = _timers.Keys.Where(k => k.Kind == TimerKind.Countdown && triggerIds.Contains(k.TriggerId)).ToList();
        foreach (TimerKey key in keys)
        {
            _timers.Remove(key);
            changed = true;
        }

        foreach (CompiledTrigger trigger in triggers.Where(t => triggerIds.Contains(t.Definition.Id)))
        {
            foreach ((Guid, string) counter in _counters.Keys.Where(k => k.Group == trigger.Group).ToList())
            {
                _counters.Remove(counter);
            }
        }

        return changed || alerts is not null;
    }

    /// <summary>
    /// Gives trigger countdowns their warning and ended alerts and starts repeats when they are due. Called by the internal timer;
    /// public so tests can drive it.
    /// </summary>
    public void Tick(DateTime nowUtc)
    {
        List<TriggerFiredEvent>? due = null;

        lock (_gate)
        {
            if (_plans.Count == 0)
            {
                return;
            }

            bool changed = false;
            foreach (KeyValuePair<TimerKey, TimerPlan> pair in _plans.ToList())
            {
                TimerKey key = pair.Key;
                TimerPlan plan = pair.Value;
                TriggerDefinition def = plan.Extras.Definition;

                if (_timers.TryGetValue(key, out ActiveTimerSnapshot? bar) && bar.Id == plan.BarId)
                {
                    if (bar.IsPaused)
                    {
                        continue;
                    }

                    plan.ExpiresUtc = bar.ExpiresUtc;
                }
                else if (plan.ExpiresUtc > nowUtc)
                {
                    _plans.Remove(key); // removed before its end (cancelled or replaced)
                    continue;
                }
                else
                {
                    bar = null; // ran out and was already pruned
                }

                if (!plan.Warned && def.WarningSeconds > 0 && plan.DurationSeconds > def.WarningSeconds
                    && nowUtc >= plan.ExpiresUtc.AddSeconds(-def.WarningSeconds))
                {
                    plan.Warned = true;
                    if (nowUtc < plan.ExpiresUtc)
                    {
                        AddAlert(ref due, key, def, plan.Extras.WarnText, plan.Extras.WarnSpeak, def.WarningSound, nowUtc);
                    }
                }

                if (nowUtc < plan.ExpiresUtc)
                {
                    continue;
                }

                AddAlert(ref due, key, def, plan.Extras.EndText, plan.Extras.EndSpeak, def.EndedSound, nowUtc);
                _timers.Remove(key);
                changed = true;

                if (plan.RepeatsLeft >= 0)
                {
                    DateTime start = nowUtc - plan.ExpiresUtc > TimeSpan.FromSeconds(2) ? nowUtc : plan.ExpiresUtc;
                    ActiveTimerSnapshot next = new(
                        ++_nextTimerId, key.TriggerId, def.Name, key.Character, TimerKind.Countdown, bar?.Text ?? key.Text,
                        start, start.AddSeconds(plan.DurationSeconds), plan.DurationSeconds, def.OverlayCategory)
                    {
                        GroupId = def.GroupId,
                        CountUp = def.CountUp,
                    };
                    _timers[key] = next;
                    plan.BarId = next.Id;
                    plan.ExpiresUtc = next.ExpiresUtc;
                    plan.Warned = false;
                    if (plan.RepeatsLeft == 1)
                    {
                        plan.RepeatsLeft = -1; // this is the last run
                    }
                    else if (plan.RepeatsLeft > 1)
                    {
                        plan.RepeatsLeft--;
                    }
                }
                else
                {
                    _plans.Remove(key);
                }
            }

            UpsertAlertsLocked(due);

            if (changed || due is not null)
            {
                PublishLocked();
            }
        }

        if (due is null)
        {
            return;
        }

        foreach (TriggerFiredEvent e in due)
        {
            try
            {
                TriggerFired?.Invoke(e);
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }
    }

    private static void AddAlert(
        ref List<TriggerFiredEvent>? due, TimerKey key, TriggerDefinition def, string? text, string? speak, string? sound, DateTime nowUtc)
    {
        if (text is null && speak is null && sound is null)
        {
            return;
        }

        TriggerActions actions = (text is null ? TriggerActions.None : TriggerActions.TextOverlay)
            | (speak is null && sound is null ? TriggerActions.None : TriggerActions.Audio);
        (due ??= new List<TriggerFiredEvent>()).Add(new TriggerFiredEvent(
            key.TriggerId, def.Name, key.Character, actions, text ?? speak ?? def.Name, speak, sound,
            Settings.TriggerRule.AlertDurationSeconds, nowUtc, def.OverlayCategory)
        {
            GroupId = def.GroupId,
        });
    }

    private void PruneLocked(DateTime nowUtc)
    {
        List<TimerKey>? expired = null;
        foreach (KeyValuePair<TimerKey, ActiveTimerSnapshot> pair in _timers)
        {
            if (pair.Value.IsExpired(nowUtc))
            {
                (expired ??= new List<TimerKey>()).Add(pair.Key);
            }
        }

        if (expired is not null)
        {
            foreach (TimerKey key in expired)
            {
                _timers.Remove(key);
            }
        }
    }

    private void PublishLocked()
    {
        ActiveTimerSnapshot[] timers = _timers.Values.OrderBy(t => t.ExpiresUtc).ThenBy(t => t.Id).ToArray();
        Volatile.Write(ref _snapshot, new TriggerSnapshot(++_version, Array.AsReadOnly(timers)));
    }
}
