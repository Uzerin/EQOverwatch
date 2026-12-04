using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

/// <summary>Custom trigger extras: snooze, overlay Dismiss, clipboard text, and Undo after Remove.</summary>
public sealed partial class MainViewModel
{
    /// <summary>How long the status bar offers to undo a Remove.</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(30);

    private DispatcherTimer? _triggerExtrasTimer;
    private List<(int Index, TriggerRule Rule)>? _removedRules;
    private DateTime _removedAtUtc;
    private IReadOnlyList<TriggerRuleViewModel> _pickedRules = Array.Empty<TriggerRuleViewModel>();

    /// <summary>"Removed 'X'." while Undo is offered; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoRemove))]
    private string _undoRemoveText = string.Empty;

    public bool CanUndoRemove => UndoRemoveText.Length > 0;

    private void InitializeTriggerExtras()
    {
        _pipeline.Triggers.TriggerFired += OnTriggerFiredClipboard;

        TimerOverlayViewModel.DismissBar = id => _pipeline.Triggers.Dismiss(id);
        TimerOverlayViewModel.IsCustomTrigger = IsCustomTrigger;
        TimerOverlayViewModel.SnoozeTrigger = SnoozeTrigger;

        if (System.Windows.Application.Current?.Dispatcher is not null)
        {
            _triggerExtrasTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _triggerExtrasTimer.Tick += (_, _) => TickTriggerExtras(DateTime.UtcNow);
            _triggerExtrasTimer.Start();
        }
    }

    /// <summary>True when <paramref name="group"/> is one of your custom triggers.</summary>
    public bool IsCustomTrigger(Guid group) => group != Guid.Empty && Rules.Any(r => r.Id == group);

    /// <summary>Mutes a custom trigger for every character (null length: until the app restarts).</summary>
    public void SnoozeTrigger(Guid group, TimeSpan? length)
    {
        DateTime until = length is { } span ? DateTime.UtcNow + span : DateTime.MaxValue;
        _pipeline.Triggers.Snooze(group, until);
        RefreshSnoozeText();
        string name = Rules.FirstOrDefault(r => r.Id == group)?.Name ?? "the trigger";
        StatusMessage = length is { } m
            ? $"Snoozed '{name}' for {m.TotalMinutes.ToString("0", CultureInfo.CurrentCulture)} minutes."
            : $"Snoozed '{name}' until the app restarts.";
    }

    /// <summary>Ends an Undo offer once it is old, and keeps the "Snoozed until" text current.</summary>
    public void TickTriggerExtras(DateTime nowUtc)
    {
        if (_removedRules is not null && nowUtc - _removedAtUtc >= UndoWindow)
        {
            _removedRules = null;
            UndoRemoveText = string.Empty;
        }

        RefreshSnoozeText();
        SavePartyIfChanged();
    }

    private void OnTriggerFiredClipboard(TriggerFiredEvent e)
    {
        if (string.IsNullOrEmpty(e.ClipboardText))
        {
            return;
        }

        string text = e.ClipboardText;
        void Copy()
        {
            try
            {
                _clipboard.SetText(text);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
            {
                // The clipboard is busy (another program has it open); skip this one.
            }
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Copy);
        }
        else
        {
            Copy();
        }
    }

    partial void OnSelectedRuleChanged(TriggerRuleViewModel? value) => RefreshSnoozeText();

    private void RefreshSnoozeText()
    {
        if (SelectedRule is not { } rule)
        {
            return;
        }

        DateTime? until = _pipeline.Triggers.SnoozedUntil(rule.Id, DateTime.UtcNow);
        rule.SnoozeText = until switch
        {
            null => string.Empty,
            { } max when max == DateTime.MaxValue => "Snoozed until the app restarts",
            { } at => "Snoozed until " + at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture),
        };
    }

    [RelayCommand]
    private void UnsnoozeRule()
    {
        if (SelectedRule is { } rule)
        {
            _pipeline.Triggers.Unsnooze(rule.Id);
            RefreshSnoozeText();
        }
    }

    /// <summary>The rules picked in the list (several with Ctrl or Shift); Remove takes all of them.</summary>
    public void SetPickedRules(IReadOnlyList<TriggerRuleViewModel> rules) => _pickedRules = rules;

    [RelayCommand]
    private void RemoveRule()
    {
        List<TriggerRuleViewModel> doomed = _pickedRules.Count > 1
            ? _pickedRules.Where(Rules.Contains).ToList()
            : SelectedRule is { } one ? new List<TriggerRuleViewModel> { one } : new List<TriggerRuleViewModel>();
        if (doomed.Count == 0)
        {
            return;
        }

        int firstIndex = doomed.Min(Rules.IndexOf);
        var removed = doomed.Select(r => (Index: Rules.IndexOf(r), Rule: r.ToRule())).OrderBy(r => r.Index).ToList();
        foreach (TriggerRuleViewModel rule in doomed)
        {
            rule.PropertyChanged -= OnRulePropertyChanged;
            Rules.Remove(rule);
        }

        _pickedRules = Array.Empty<TriggerRuleViewModel>();
        SelectedRule = Rules.Count == 0 ? null : Rules[Math.Min(firstIndex, Rules.Count - 1)];
        TestResultText = string.Empty;
        OnRulesChanged();

        _removedRules = removed;
        _removedAtUtc = DateTime.UtcNow;
        UndoRemoveText = removed.Count == 1 ? $"Removed '{removed[0].Rule.Name}'." : $"Removed {removed.Count} triggers.";
    }

    /// <summary>Puts the last removed trigger(s) back where they were, with all their settings.</summary>
    [RelayCommand]
    private void UndoRemove()
    {
        if (_removedRules is not { Count: > 0 } removed)
        {
            return;
        }

        TriggerRuleViewModel? last = null;
        foreach ((int index, TriggerRule rule) in removed)
        {
            last = CreateRule(rule);
            Rules.Insert(Math.Clamp(index, 0, Rules.Count), last);
        }

        _removedRules = null;
        UndoRemoveText = string.Empty;
        SelectedRule = last;
        OnRulesChanged();
        StatusMessage = removed.Count == 1 ? $"Put back '{removed[0].Rule.Name}'." : $"Put back {removed.Count} triggers.";
    }

    [RelayCommand]
    private void PickWarningWav()
    {
        if (SelectedRule is not null && _dialogs.PickWavFile() is { } path)
        {
            SelectedRule.WarningSound = path;
        }
    }

    [RelayCommand]
    private void PickEndedWav()
    {
        if (SelectedRule is not null && _dialogs.PickWavFile() is { } path)
        {
            SelectedRule.EndedSound = path;
        }
    }
}
