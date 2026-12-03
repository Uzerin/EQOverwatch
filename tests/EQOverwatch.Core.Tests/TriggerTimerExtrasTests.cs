using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>A trigger countdown's warning, ended alert, early end, fire-again choice and repeats.</summary>
public sealed class TriggerTimerExtrasTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private readonly TriggerEngineService _engine = new();
    private readonly List<TriggerFiredEvent> _fired = new();

    public TriggerTimerExtrasTests() => _engine.TriggerFired += _fired.Add;

    private static TriggerRule Rule(Action<TriggerRule>? setup = null)
    {
        var rule = new TriggerRule
        {
            Name = "Mez",
            Pattern = "You mesmerize (?<mob>.+)\\.",
            UseRegex = true,
            AlertTextTemplate = string.Empty,
            TimerDurationSeconds = 30,
            TimerLabelTemplate = "Mez ${mob}",
        };
        setup?.Invoke(rule);
        return rule;
    }

    private void Use(TriggerRule rule) => Assert.Empty(_engine.SetTriggers(rule.ToDefinitions()));

    private void Line(string message, DateTime at) => _engine.OnLine("Stackprime", message, at);

    private IReadOnlyList<ActiveTimerSnapshot> Bars(DateTime now) =>
        _engine.Snapshot.GetActive(now).Where(t => t.Kind == TimerKind.Countdown).ToList();

    [Fact]
    public void The_warning_comes_at_its_own_seconds_and_the_ended_alert_when_it_runs_out()
    {
        Use(Rule(r =>
        {
            r.WarningEnabled = true;
            r.WarningSeconds = 12;
            r.WarningText = "${mob} breaks soon";
            r.WarningSpeak = "Mez soon";
            r.EndedEnabled = true;
            r.EndedSpeak = "${mob} is loose";
        }));

        Line("You mesmerize a gnoll.", T0);
        _fired.Clear();

        _engine.Tick(T0.AddSeconds(17.9));
        Assert.Empty(_fired);

        _engine.Tick(T0.AddSeconds(18));
        TriggerFiredEvent warning = Assert.Single(_fired);
        Assert.Equal("a gnoll breaks soon", warning.DisplayText);
        Assert.Equal("Mez soon", warning.AudioText);
        Assert.Contains(_engine.Snapshot.Timers, t => t.Kind == TimerKind.TextAlert && t.Text == "a gnoll breaks soon");

        _engine.Tick(T0.AddSeconds(25));
        Assert.Single(_fired); // only once

        _engine.Tick(T0.AddSeconds(30));
        Assert.Equal(2, _fired.Count);
        Assert.Equal("a gnoll is loose", _fired[1].AudioText);
        Assert.Equal(TriggerActions.Audio, _fired[1].Actions);
        Assert.Empty(Bars(T0.AddSeconds(30)));
    }

    [Fact]
    public void An_early_end_phrase_removes_the_timer_and_its_alerts()
    {
        Use(Rule(r =>
        {
            r.EndEarlyEnabled = true;
            r.EndEarlyPhrases = "has been awakened\r\nYou have been slain";
            r.EndedEnabled = true;
            r.EndedText = "ended";
        }));

        Line("You mesmerize a gnoll.", T0);
        Assert.Single(Bars(T0.AddSeconds(1)));

        Line("A gnoll has been awakened by Ream.", T0.AddSeconds(5));
        Assert.Empty(Bars(T0.AddSeconds(5)));

        _fired.Clear();
        _engine.Tick(T0.AddSeconds(31));
        Assert.Empty(_fired); // no ended alert for a timer that was ended early
    }

    [Fact]
    public void Firing_again_restarts_starts_another_or_leaves_it_by_the_rules_choice()
    {
        Use(Rule());
        Line("You mesmerize a gnoll.", T0);
        Line("You mesmerize a gnoll.", T0.AddSeconds(10));
        ActiveTimerSnapshot restarted = Assert.Single(Bars(T0.AddSeconds(10)));
        Assert.Equal(T0.AddSeconds(10), restarted.StartedUtc);

        _engine.ClearTimers();
        Use(Rule(r => r.RestartMode = TimerRestartMode.Ignore));
        Line("You mesmerize a gnoll.", T0);
        Line("You mesmerize a gnoll.", T0.AddSeconds(10));
        Assert.Equal(T0, Assert.Single(Bars(T0.AddSeconds(10))).StartedUtc);

        _engine.ClearTimers();
        Use(Rule(r => r.RestartMode = TimerRestartMode.StartAnother));
        Line("You mesmerize a gnoll.", T0);
        Line("You mesmerize a gnoll.", T0.AddSeconds(10));
        IReadOnlyList<ActiveTimerSnapshot> two = Bars(T0.AddSeconds(10));
        Assert.Equal(2, two.Count);
        Assert.All(two, b => Assert.Equal("Mez a gnoll", b.Text));
    }

    [Fact]
    public void A_repeating_timer_starts_again_the_set_number_of_times()
    {
        Use(Rule(r =>
        {
            r.RepeatEnabled = true;
            r.RepeatCount = 2;
        }));

        Line("You mesmerize a gnoll.", T0);
        for (int run = 1; run <= 2; run++)
        {
            _engine.Tick(T0.AddSeconds(30 * run));
            ActiveTimerSnapshot bar = Assert.Single(Bars(T0.AddSeconds(30 * run)));
            Assert.Equal(T0.AddSeconds(30 * run), bar.StartedUtc);
        }

        _engine.Tick(T0.AddSeconds(90));
        Assert.Empty(Bars(T0.AddSeconds(90)));
    }

    [Fact]
    public void Warning_seconds_are_kept_between_1_and_600_and_off_means_no_warning()
    {
        IReadOnlyList<TriggerDefinition> off = Rule(r => r.WarningText = "x").ToDefinitions();
        Assert.Equal(0, off.Single(d => d.Actions == TriggerActions.CountdownTimer).WarningSeconds);

        IReadOnlyList<TriggerDefinition> big = Rule(r =>
        {
            r.WarningEnabled = true;
            r.WarningSeconds = 5000;
            r.WarningSpeak = "x";
        }).ToDefinitions();
        Assert.Equal(600, big.Single(d => d.Actions == TriggerActions.CountdownTimer).WarningSeconds);
    }

    [Fact]
    public void The_new_settings_travel_in_a_share_token()
    {
        TriggerRule rule = Rule(r =>
        {
            r.WarningEnabled = true;
            r.WarningSeconds = 7;
            r.WarningSpeak = "soon";
            r.EndEarlyEnabled = true;
            r.EndEarlyPhrases = "awakened";
            r.RestartMode = TimerRestartMode.StartAnother;
            r.RepeatEnabled = true;
            r.RepeatCount = 0;
        });

        Assert.True(Sharing.TriggerShareSerializer.TryImport(Sharing.TriggerShareSerializer.Export(rule), out Sharing.SharedItem? item, out string error), error);
        TriggerRule back = item!.Trigger!;
        Assert.True(back.WarningEnabled);
        Assert.Equal(7, back.WarningSeconds);
        Assert.Equal("soon", back.WarningSpeak);
        Assert.Equal("awakened", back.EndEarlyPhrases);
        Assert.Equal(TimerRestartMode.StartAnother, back.RestartMode);
        Assert.True(back.RepeatEnabled);
        Assert.Equal(0, back.RepeatCount);
    }
}
