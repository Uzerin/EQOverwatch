using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

/// <summary>Editable wrapper around a <see cref="TriggerRule"/> for the trigger editor form.</summary>
public sealed partial class TriggerRuleViewModel : ObservableObject
{
    public TriggerRuleViewModel(TriggerRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        Id = rule.Id;
        _name = rule.Name;
        _pattern = rule.Pattern;
        _useRegex = rule.UseRegex;
        _isEnabled = rule.IsEnabled;
        _timerDurationSeconds = rule.TimerDurationSeconds;
        _timerLabelTemplate = rule.TimerLabelTemplate;
        _alertTextTemplate = rule.AlertTextTemplate;
        _audioText = rule.AudioText;
        _audioFilePath = rule.AudioFilePath;
        _overlayCategory = rule.OverlayCategory;
        _customOverlayId = rule.CustomOverlayId;
        _folder = rule.Folder ?? string.Empty;
        _zone = rule.Zone ?? string.Empty;
        _warningEnabled = rule.WarningEnabled;
        _warningSeconds = rule.WarningSeconds;
        _warningText = rule.WarningText ?? string.Empty;
        _warningSpeak = rule.WarningSpeak ?? string.Empty;
        _endedEnabled = rule.EndedEnabled;
        _endedText = rule.EndedText ?? string.Empty;
        _endedSpeak = rule.EndedSpeak ?? string.Empty;
        _endEarlyEnabled = rule.EndEarlyEnabled;
        _endEarlyPhrases = rule.EndEarlyPhrases ?? string.Empty;
        _endEarlyRegex = rule.EndEarlyRegex;
        _restartMode = rule.RestartMode;
        _repeatEnabled = rule.RepeatEnabled;
        _repeatCount = rule.RepeatCount;
        _notes = rule.Notes ?? string.Empty;
        _previousEnabled = rule.PreviousEnabled;
        _previousPattern = rule.PreviousPattern ?? string.Empty;
        _previousRegex = rule.PreviousRegex;
        _previousWithinSeconds = rule.PreviousWithinSeconds;
        _timerCountUp = rule.TimerCountUp;
        _timerFromLine = rule.TimerFromLine;
        _numberChecks = rule.NumberChecks ?? string.Empty;
        _warningSound = rule.WarningSound ?? string.Empty;
        _endedSound = rule.EndedSound ?? string.Empty;
        _endEarlyText = rule.EndEarlyText ?? string.Empty;
        _endEarlySpeak = rule.EndEarlySpeak ?? string.Empty;
        _clipboardEnabled = rule.ClipboardEnabled;
        _clipboardText = rule.ClipboardText ?? string.Empty;
        _variableEnabled = rule.VariableEnabled;
        _variableName = rule.VariableName ?? string.Empty;
        _variableAction = rule.VariableAction;
        _variableValue = rule.VariableValue ?? string.Empty;
        _conditionEnabled = rule.ConditionEnabled;
        _conditionText = rule.ConditionText ?? string.Empty;
    }

    [ObservableProperty]
    private bool _previousEnabled;

    [ObservableProperty]
    private string _previousPattern;

    [ObservableProperty]
    private bool _previousRegex;

    /// <summary>How long after the earlier line it may fire (1 to 3600 s).</summary>
    [ObservableProperty]
    private int _previousWithinSeconds;

    partial void OnPreviousWithinSecondsChanged(int value)
    {
        int clamped = Math.Clamp(value, 1, 3600);
        if (clamped != value)
        {
            PreviousWithinSeconds = clamped;
        }
    }

    [ObservableProperty]
    private bool _timerCountUp;

    [ObservableProperty]
    private bool _timerFromLine;

    [ObservableProperty]
    private string _numberChecks;

    [ObservableProperty]
    private string _warningSound;

    [ObservableProperty]
    private string _endedSound;

    [ObservableProperty]
    private string _endEarlyText;

    [ObservableProperty]
    private string _endEarlySpeak;

    [ObservableProperty]
    private bool _clipboardEnabled;

    [ObservableProperty]
    private string _clipboardText;

    [ObservableProperty]
    private bool _variableEnabled;

    [ObservableProperty]
    private string _variableName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VariableNeedsValue))]
    private VariableAction _variableAction;

    /// <summary>Only "Set" uses the value box.</summary>
    public bool VariableNeedsValue => VariableAction == VariableAction.Set;

    [ObservableProperty]
    private string _variableValue;

    [ObservableProperty]
    private bool _conditionEnabled;

    [ObservableProperty]
    private string _conditionText;

    /// <summary>"Snoozed until 9:42 PM" while the trigger is snoozed; empty otherwise. Set by the main view model. Not persisted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSnoozed))]
    private string _snoozeText = string.Empty;

    public bool IsSnoozed => SnoozeText.Length > 0;

    [ObservableProperty]
    private bool _warningEnabled;

    /// <summary>Seconds left when the warning comes (1 to 600).</summary>
    [ObservableProperty]
    private int _warningSeconds;

    [ObservableProperty]
    private string _warningText;

    [ObservableProperty]
    private string _warningSpeak;

    [ObservableProperty]
    private bool _endedEnabled;

    [ObservableProperty]
    private string _endedText;

    [ObservableProperty]
    private string _endedSpeak;

    [ObservableProperty]
    private bool _endEarlyEnabled;

    /// <summary>One phrase per line.</summary>
    [ObservableProperty]
    private string _endEarlyPhrases;

    [ObservableProperty]
    private bool _endEarlyRegex;

    [ObservableProperty]
    private TimerRestartMode _restartMode;

    [ObservableProperty]
    private bool _repeatEnabled;

    [ObservableProperty]
    private int _repeatCount;

    [ObservableProperty]
    private string _notes;

    /// <summary>True when the trigger has a countdown (the timer extras apply).</summary>
    public bool HasTimer => TimerDurationSeconds > 0;

    partial void OnTimerDurationSecondsChanged(double value) => OnPropertyChanged(nameof(HasTimer));

    partial void OnWarningSecondsChanged(int value)
    {
        int clamped = Math.Clamp(value, 1, 600);
        if (clamped != value)
        {
            WarningSeconds = clamped;
        }
    }

    partial void OnRepeatCountChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 1000);
        if (clamped != value)
        {
            RepeatCount = clamped;
        }
    }

    /// <summary>Your own folder ("" shows as General).</summary>
    [ObservableProperty]
    private string _folder;

    /// <summary>The zone the trigger is for ("" for any zone).</summary>
    [ObservableProperty]
    private string _zone;

    /// <summary>The list's first grouping level: the expansion or your folder. Set by the main view model.</summary>
    [ObservableProperty]
    private string _groupTop = string.Empty;

    /// <summary>The second level: the zone (empty when grouped by folder).</summary>
    [ObservableProperty]
    private string _groupSub = string.Empty;

    /// <summary>Sorts the first-level groups (expansion release order; "Any zone" first).</summary>
    [ObservableProperty]
    private int _groupOrder;

    public Guid Id { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _pattern;

    [ObservableProperty]
    private bool _useRegex;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private double _timerDurationSeconds;

    [ObservableProperty]
    private string _timerLabelTemplate;

    [ObservableProperty]
    private string _alertTextTemplate;

    [ObservableProperty]
    private string _audioText;

    [ObservableProperty]
    private string _audioFilePath;

    /// <summary>Which timer overlay shows this trigger's alert and countdown.</summary>
    [ObservableProperty]
    private TimerOverlayCategory _overlayCategory;

    /// <summary>One of your own overlays that shows this trigger instead, or null.</summary>
    [ObservableProperty]
    private string? _customOverlayId;

    /// <summary>Compile error from the engine (bad regex, empty pattern), or null. Not persisted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    public TriggerRule ToRule() => new()
    {
        Id = Id,
        Name = Name ?? string.Empty,
        Pattern = Pattern ?? string.Empty,
        UseRegex = UseRegex,
        IsEnabled = IsEnabled,
        TimerDurationSeconds = double.IsFinite(TimerDurationSeconds) ? Math.Max(0, TimerDurationSeconds) : 0,
        TimerLabelTemplate = TimerLabelTemplate ?? string.Empty,
        AlertTextTemplate = AlertTextTemplate ?? string.Empty,
        AudioText = AudioText ?? string.Empty,
        AudioFilePath = AudioFilePath ?? string.Empty,
        OverlayCategory = OverlayCategory,
        CustomOverlayId = string.IsNullOrEmpty(CustomOverlayId) ? null : CustomOverlayId,
        Folder = (Folder ?? string.Empty).Trim(),
        Zone = (Zone ?? string.Empty).Trim(),
        WarningEnabled = WarningEnabled,
        WarningSeconds = Math.Clamp(WarningSeconds, 1, 600),
        WarningText = WarningText ?? string.Empty,
        WarningSpeak = WarningSpeak ?? string.Empty,
        EndedEnabled = EndedEnabled,
        EndedText = EndedText ?? string.Empty,
        EndedSpeak = EndedSpeak ?? string.Empty,
        EndEarlyEnabled = EndEarlyEnabled,
        EndEarlyPhrases = (EndEarlyPhrases ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim(),
        EndEarlyRegex = EndEarlyRegex,
        RestartMode = RestartMode,
        RepeatEnabled = RepeatEnabled,
        RepeatCount = Math.Clamp(RepeatCount, 0, 1000),
        Notes = Notes ?? string.Empty,
        PreviousEnabled = PreviousEnabled,
        PreviousPattern = (PreviousPattern ?? string.Empty).Trim(),
        PreviousRegex = PreviousRegex,
        PreviousWithinSeconds = Math.Clamp(PreviousWithinSeconds, 1, 3600),
        TimerCountUp = TimerCountUp,
        TimerFromLine = TimerFromLine,
        NumberChecks = (NumberChecks ?? string.Empty).Trim(),
        WarningSound = (WarningSound ?? string.Empty).Trim(),
        EndedSound = (EndedSound ?? string.Empty).Trim(),
        EndEarlyText = EndEarlyText ?? string.Empty,
        EndEarlySpeak = EndEarlySpeak ?? string.Empty,
        ClipboardEnabled = ClipboardEnabled,
        ClipboardText = ClipboardText ?? string.Empty,
        VariableEnabled = VariableEnabled,
        VariableName = (VariableName ?? string.Empty).Trim(),
        VariableAction = VariableAction,
        VariableValue = VariableValue ?? string.Empty,
        ConditionEnabled = ConditionEnabled,
        ConditionText = (ConditionText ?? string.Empty).Trim(),
    };
}

/// <summary>A choice in the editor's "fires again" box.</summary>
public sealed record RestartModeOption(TimerRestartMode Value, string Display)
{
    public static readonly IReadOnlyList<RestartModeOption> All = new[]
    {
        new RestartModeOption(TimerRestartMode.Restart, "Restart the timer"),
        new RestartModeOption(TimerRestartMode.StartAnother, "Start another timer"),
        new RestartModeOption(TimerRestartMode.Ignore, "Leave it running"),
        new RestartModeOption(TimerRestartMode.PerTarget, "One bar per target"),
    };
}

/// <summary>A choice in the editor's variable box.</summary>
public sealed record VariableActionOption(VariableAction Value, string Display)
{
    public static readonly IReadOnlyList<VariableActionOption> All = new[]
    {
        new VariableActionOption(VariableAction.Add, "+1"),
        new VariableActionOption(VariableAction.Set, "= value"),
        new VariableActionOption(VariableAction.Clear, "clear"),
    };
}
