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
    TimerOverlayCategory Category = TimerOverlayCategory.RaidTriggers);
