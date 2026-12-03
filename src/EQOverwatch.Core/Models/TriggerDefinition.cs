namespace EQOverwatch.Core.Models;

[Flags]
public enum TriggerActions
{
    None = 0,
    /// <summary>Show a text alert on the overlay for <see cref="TriggerDefinition.DurationSeconds"/>.</summary>
    TextOverlay = 1,
    /// <summary>Show a countdown bar for <see cref="TriggerDefinition.DurationSeconds"/>.</summary>
    CountdownTimer = 2,
    /// <summary>Ask the host to speak text (TTS) and/or play a sound file. Core never plays audio itself.</summary>
    Audio = 4,
}

/// <summary>
/// A user-defined trigger. <see cref="Pattern"/> is matched against the message text <i>after</i> the timestamp wrapper.
/// Templates (<see cref="DisplayText"/>, <see cref="AudioText"/>) may use <c>${Character}</c> (the character whose log
/// matched), <c>${Trigger}</c> (this trigger's name), and any named or numbered regex group, e.g. <c>${caster}</c>.
/// Unknown tokens are left as written.
/// </summary>
public sealed record TriggerDefinition
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    public string Pattern { get; init; } = string.Empty;
    public TriggerActions Actions { get; init; } = TriggerActions.TextOverlay;

    /// <summary>Alert/timer length. Values &lt;= 0 fall back to <see cref="DefaultDurationSeconds"/>.</summary>
    public double DurationSeconds { get; init; } = DefaultDurationSeconds;

    public string DisplayText { get; init; } = "${Character}: ${Trigger}";

    /// <summary>
    /// TTS template. When null, <see cref="DisplayText"/> is spoken instead, unless <see cref="AudioFilePath"/> is set
    /// (a sound-file-only trigger stays silent apart from the sound).
    /// </summary>
    public string? AudioText { get; init; }

    public string? AudioFilePath { get; init; }
    public bool IsEnabled { get; init; } = true;

    /// <summary>Which timer overlay shows this trigger's alert and countdown.</summary>
    public TimerOverlayCategory OverlayCategory { get; init; } = TimerOverlayCategory.RaidTriggers;

    /// <summary>Only fire for these characters (case-insensitive). Null or empty means every watched character.</summary>
    public IReadOnlyCollection<string>? Characters { get; init; }

    // ── Countdown extras (only used with CountdownTimer) ──

    /// <summary>Seconds before the end the warning comes; 0 for no warning.</summary>
    public double WarningSeconds { get; init; }

    /// <summary>Warning flash text (template), or null.</summary>
    public string? WarningText { get; init; }

    /// <summary>Warning speech (template), or null.</summary>
    public string? WarningSpeak { get; init; }

    /// <summary>Flash text (template) when the timer runs out, or null.</summary>
    public string? EndedText { get; init; }

    /// <summary>Speech (template) when the timer runs out, or null.</summary>
    public string? EndedSpeak { get; init; }

    /// <summary>Regex patterns; a line matching any of them removes this trigger's running timers.</summary>
    public IReadOnlyList<string>? EndEarlyPatterns { get; init; }

    public TimerRestartMode RestartMode { get; init; } = TimerRestartMode.Restart;

    /// <summary>-1: no repeat. 0: repeat until ended early. N: start again N more times after it ends.</summary>
    public int RepeatCount { get; init; } = -1;

    // ── Gates and actions shared by a rule's definitions ──

    /// <summary>The rule this definition came from: snooze, counters, "only after" lines and variables are kept per rule.</summary>
    public Guid GroupId { get; init; }

    /// <summary>Regex for a line that must have come first (same character's log), or null.</summary>
    public string? PreviousPattern { get; init; }

    /// <summary>How long after the previous line the trigger may fire.</summary>
    public double PreviousWithinSeconds { get; init; } = 10;

    /// <summary>Number checks on named groups that must all hold, or null.</summary>
    public IReadOnlyList<NumberCheck>? NumberChecks { get; init; }

    /// <summary>Variable conditions that must all hold, or null.</summary>
    public IReadOnlyList<VariableCondition>? Conditions { get; init; }

    /// <summary>The variable change made when the rule fires (only on the rule's first definition), or null.</summary>
    public VariableChange? Variable { get; init; }

    /// <summary>Clipboard text (template) copied when it fires (only on the rule's first definition), or null.</summary>
    public string? ClipboardText { get; init; }

    /// <summary>The bar counts up (a stopwatch) instead of down.</summary>
    public bool CountUp { get; init; }

    /// <summary>A named group holding a time ("1:30", "90") that sets this run's length, or null.</summary>
    public string? DurationGroup { get; init; }

    /// <summary>Sound files for the warning and the ended alert, or null.</summary>
    public string? WarningSound { get; init; }

    public string? EndedSound { get; init; }

    /// <summary>Flash text and speech (templates) when the timer is ended early, or null.</summary>
    public string? EarlyText { get; init; }

    public string? EarlySpeak { get; init; }

    public const double DefaultDurationSeconds = 5.0;

    public double EffectiveDurationSeconds => DurationSeconds > 0 ? DurationSeconds : DefaultDurationSeconds;
}

/// <summary>What a trigger does when it fires again while its timer is still running.</summary>
public enum TimerRestartMode
{
    /// <summary>Start the timer over.</summary>
    Restart,

    /// <summary>Leave the running timer and start another one next to it.</summary>
    StartAnother,

    /// <summary>Leave the running timer alone.</summary>
    Ignore,

    /// <summary>One bar per target (the first captured group): the same target restarts its own bar.</summary>
    PerTarget,
}

/// <summary>How a trigger changes its variable.</summary>
public enum VariableAction
{
    /// <summary>Set it to the value (a template).</summary>
    Set,

    /// <summary>Add one (a counter).</summary>
    Add,

    /// <summary>Clear it.</summary>
    Clear,
}

/// <summary>A change to a named variable (kept per character until the app restarts).</summary>
public sealed record VariableChange(string Name, VariableAction Action, string Value);

/// <summary>A check on a named group's number: <c>N &gt;= 5</c>.</summary>
public sealed record NumberCheck(string Group, string Operator, double Value)
{
    public bool Holds(double n) => Operator switch
    {
        "<" => n < Value,
        "<=" => n <= Value,
        ">" => n > Value,
        ">=" => n >= Value,
        "!=" => n != Value,
        _ => n == Value,
    };

    private static readonly System.Text.RegularExpressions.Regex Shape = new(
        @"^\s*(?<g>[A-Za-z_][A-Za-z0-9_]*)\s*(?<op><=|>=|!=|<|>|==?)\s*(?<v>-?\d+(?:\.\d+)?)\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Reads "N>5; N2&lt;=10" (separated by ; or new lines). Bad parts are skipped.</summary>
    public static IReadOnlyList<NumberCheck> ParseAll(string? text)
    {
        var list = new List<NumberCheck>();
        foreach (string part in (text ?? string.Empty).Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            System.Text.RegularExpressions.Match m = Shape.Match(part.Trim('\r'));
            if (m.Success)
            {
                string op = m.Groups["op"].Value == "==" ? "=" : m.Groups["op"].Value;
                list.Add(new NumberCheck(m.Groups["g"].Value, op, double.Parse(m.Groups["v"].Value, System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return list;
    }
}

/// <summary>A check on a variable: <c>name = value</c>, <c>name &lt; 3</c>, <c>name contains x</c>, <c>name is empty</c>, <c>name is set</c>.</summary>
public sealed record VariableCondition(string Name, string Operator, string Value)
{
    public bool Holds(string? current)
    {
        bool empty = string.IsNullOrEmpty(current);
        switch (Operator)
        {
            case "is empty":
                return empty;
            case "is set":
                return !empty;
            case "contains":
                return !empty && current!.Contains(Value, StringComparison.OrdinalIgnoreCase);
        }

        bool numbers = double.TryParse(empty ? "0" : current, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double a)
            & double.TryParse(Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double b);
        int cmp = numbers ? a.CompareTo(b) : string.Compare(current ?? string.Empty, Value, StringComparison.OrdinalIgnoreCase);
        return Operator switch
        {
            "<" => cmp < 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            ">=" => cmp >= 0,
            "!=" => cmp != 0,
            _ => cmp == 0,
        };
    }

    private static readonly System.Text.RegularExpressions.Regex Shape = new(
        @"^\s*(?<n>[A-Za-z_][A-Za-z0-9_ ]*?)\s+(?<op>is empty|is set)\s*$|^\s*(?<n>[A-Za-z_][A-Za-z0-9_ ]*?)\s*(?<op><=|>=|!=|<|>|==?|\bcontains\b)\s*(?<v>.*?)\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Reads conditions separated by ; or new lines. Bad parts are skipped.</summary>
    public static IReadOnlyList<VariableCondition> ParseAll(string? text)
    {
        var list = new List<VariableCondition>();
        foreach (string part in (text ?? string.Empty).Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            System.Text.RegularExpressions.Match m = Shape.Match(part.Trim('\r'));
            if (m.Success && m.Groups["n"].Value.Trim().Length > 0)
            {
                string op = m.Groups["op"].Value.ToLowerInvariant();
                list.Add(new VariableCondition(m.Groups["n"].Value.Trim(), op == "==" ? "=" : op, m.Groups["v"].Value));
            }
        }

        return list;
    }
}

public sealed record TriggerCompileError(TriggerDefinition Trigger, string Message);

/// <summary>Raised on the consumer thread each time a trigger matches. Hosts use it for audio and logging.</summary>
public sealed record TriggerFiredEvent(
    Guid TriggerId,
    string TriggerName,
    string CharacterName,
    TriggerActions Actions,
    string DisplayText,
    string? AudioText,
    string? AudioFilePath,
    double DurationSeconds,
    DateTime ReceivedUtc,
    TimerOverlayCategory Category = TimerOverlayCategory.RaidTriggers)
{
    /// <summary>Text to copy to the clipboard, or null.</summary>
    public string? ClipboardText { get; init; }

    /// <summary>The rule the definition came from (Guid.Empty when none).</summary>
    public Guid GroupId { get; init; }
}
