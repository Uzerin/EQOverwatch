using System.Text;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing;
using EQOverwatch.Core.Sharing.Import;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>"Only after" lines, number checks, counters, times from the line, per-target and count-up bars, variables, clipboard,
/// snooze and dismiss, and the importers that now carry them over.</summary>
public sealed class TriggerImportGapsTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private readonly TriggerEngineService _engine = new();
    private readonly List<TriggerFiredEvent> _fired = new();

    public TriggerImportGapsTests() => _engine.TriggerFired += _fired.Add;

    private void Use(params TriggerRule[] rules) => Assert.Empty(_engine.SetTriggers(rules.SelectMany(r => r.ToDefinitions())));

    private void Line(string message, DateTime at, string who = "Stackprime") => _engine.OnLine(who, message, at);

    private IReadOnlyList<ActiveTimerSnapshot> Bars(DateTime now) =>
        _engine.Snapshot.GetActive(now).Where(t => t.Kind == TimerKind.Countdown).ToList();

    [Fact]
    public void Only_after_this_line_fires_within_the_window_and_any_number_of_times()
    {
        Use(new TriggerRule
        {
            Name = "Gaze",
            Pattern = "gazes at you",
            UseRegex = false,
            AlertTextTemplate = "Look away",
            PreviousEnabled = true,
            PreviousPattern = "opens its eye",
            PreviousWithinSeconds = 10,
        });

        Line("A beholder gazes at you.", T0);
        Assert.Empty(_fired); // no earlier line yet

        Line("A beholder opens its eye.", T0.AddSeconds(1));
        Line("A beholder gazes at you.", T0.AddSeconds(3));
        Line("A beholder gazes at you.", T0.AddSeconds(9));
        Assert.Equal(2, _fired.Count);

        Line("A beholder gazes at you.", T0.AddSeconds(12));
        Assert.Equal(2, _fired.Count); // too late

        Line("A beholder opens its eye.", T0.AddSeconds(20), "Ream");
        Line("A beholder gazes at you.", T0.AddSeconds(21));
        Assert.Equal(2, _fired.Count); // another character's log does not count
    }

    [Fact]
    public void Number_checks_and_the_fire_counter_work_and_an_early_end_starts_the_count_over()
    {
        Use(new TriggerRule
        {
            Name = "Big hit",
            Pattern = @"hits you for (?<N>\d+) points",
            AlertTextTemplate = "Big hit ${Counter}",
            NumberChecks = "N >= 1000",
            TimerDurationSeconds = 30,
            TimerLabelTemplate = "Hits",
            EndEarlyEnabled = true,
            EndEarlyPhrases = "You have been slain",
        });

        Line("A drake hits you for 300 points of damage.", T0);
        Assert.Empty(_fired);
        Line("A drake hits you for 1200 points of damage.", T0.AddSeconds(1));
        Line("A drake hits you for 1500 points of damage.", T0.AddSeconds(2));
        Assert.Equal(new[] { "Big hit 1", "Big hit 2" }, _fired.Where(f => f.Actions.HasFlag(TriggerActions.TextOverlay)).Select(f => f.DisplayText));

        Line("You have been slain by a drake!", T0.AddSeconds(3));
        _fired.Clear();
        Line("A drake hits you for 2000 points of damage.", T0.AddSeconds(4));
        Assert.Equal("Big hit 1", _fired.Single(f => f.Actions.HasFlag(TriggerActions.TextOverlay)).DisplayText);
    }

    [Fact]
    public void A_time_in_the_line_sets_the_length_and_per_target_bars_are_kept_apart()
    {
        Use(new TriggerRule
        {
            Name = "Lockout",
            Pattern = @"locked for (?<TS>\d+(?::\d+)?)",
            AlertTextTemplate = string.Empty,
            TimerDurationSeconds = 10,
            TimerLabelTemplate = "Lockout",
            TimerFromLine = true,
        });
        Line("You are locked for 1:30.", T0);
        Assert.Equal(90, Assert.Single(Bars(T0)).DurationSeconds);

        _engine.ClearTimers();
        Use(new TriggerRule
        {
            Name = "Dot",
            Pattern = "Your poison bites (?<mob>.+)\\.",
            AlertTextTemplate = string.Empty,
            TimerDurationSeconds = 30,
            TimerLabelTemplate = "Poison",
            RestartMode = TimerRestartMode.PerTarget,
        });
        Line("Your poison bites a gnoll.", T0);
        Line("Your poison bites an orc.", T0.AddSeconds(1));
        Line("Your poison bites a gnoll.", T0.AddSeconds(5));
        IReadOnlyList<ActiveTimerSnapshot> bars = Bars(T0.AddSeconds(5));
        Assert.Equal(new[] { "Poison: an orc", "Poison: a gnoll" }, bars.Select(b => b.Text));
        Assert.Equal(T0.AddSeconds(5), bars.Single(b => b.Text.EndsWith("gnoll", StringComparison.Ordinal)).StartedUtc);
    }

    [Fact]
    public void Variables_count_and_gate_and_the_clipboard_text_rides_on_the_event()
    {
        Use(
            new TriggerRule
            {
                Name = "Add spawns",
                Pattern = "An add appears",
                UseRegex = false,
                AlertTextTemplate = "Add",
                VariableEnabled = true,
                VariableName = "adds",
                VariableAction = VariableAction.Add,
                ClipboardEnabled = true,
                ClipboardText = "/rs add ${Counter}",
            },
            new TriggerRule
            {
                Name = "Too many",
                Pattern = "An add appears",
                UseRegex = false,
                AlertTextTemplate = "Too many adds",
                ConditionEnabled = true,
                ConditionText = "adds >= 2",
            },
            new TriggerRule
            {
                Name = "Reset",
                Pattern = "The adds are gone",
                UseRegex = false,
                AlertTextTemplate = string.Empty,
                AudioText = "clear",
                VariableEnabled = true,
                VariableName = "adds",
                VariableAction = VariableAction.Clear,
            });

        Line("An add appears.", T0);
        Assert.DoesNotContain(_fired, f => f.DisplayText == "Too many adds"); // checked before this line's change
        Assert.Equal("/rs add 1", _fired.Single(f => f.TriggerName == "Add spawns").ClipboardText);
        Line("An add appears.", T0.AddSeconds(1));
        Assert.Equal("2", _engine.GetVariable("Stackprime", "adds"));
        Line("An add appears.", T0.AddSeconds(2));
        Assert.Contains(_fired, f => f.DisplayText == "Too many adds");
        Assert.Equal("3", _engine.GetVariable("Stackprime", "adds"));
        Assert.Null(_engine.GetVariable("Ream", "adds"));

        Line("The adds are gone.", T0.AddSeconds(3));
        Assert.Null(_engine.GetVariable("Stackprime", "adds"));
    }

    [Fact]
    public void Snooze_mutes_every_definition_of_the_rule_and_dismiss_removes_a_bar_and_its_repeats()
    {
        var rule = new TriggerRule
        {
            Name = "Mez",
            Pattern = "You mesmerize",
            UseRegex = false,
            AlertTextTemplate = "Mez",
            TimerDurationSeconds = 30,
            TimerLabelTemplate = "Mez",
            RepeatEnabled = true,
            RepeatCount = 0,
        };
        Use(rule);

        _engine.Snooze(rule.Id, T0.AddMinutes(5));
        Line("You mesmerize a gnoll.", T0.AddMinutes(1));
        Assert.Empty(_fired);
        Assert.Equal(T0.AddMinutes(5), _engine.SnoozedUntil(rule.Id, T0.AddMinutes(1)));

        Line("You mesmerize a gnoll.", T0.AddMinutes(6));
        Assert.Equal(2, _fired.Count);
        Assert.Null(_engine.SnoozedUntil(rule.Id, T0.AddMinutes(6)));

        ActiveTimerSnapshot bar = Assert.Single(Bars(T0.AddMinutes(6)));
        Assert.Equal(rule.Id, bar.GroupId);
        Assert.True(_engine.Dismiss(bar.Id));
        _engine.Tick(T0.AddMinutes(7));
        Assert.Empty(Bars(T0.AddMinutes(7))); // no repeat after a dismiss
    }

    [Fact]
    public void An_early_end_gives_its_own_alert_and_warning_and_ended_alerts_carry_their_sounds()
    {
        Use(new TriggerRule
        {
            Name = "Mez",
            Pattern = "You mesmerize (?<mob>.+)\\.",
            AlertTextTemplate = string.Empty,
            TimerDurationSeconds = 30,
            TimerLabelTemplate = "Mez ${mob}",
            WarningEnabled = true,
            WarningSeconds = 10,
            WarningSound = @"C:\sounds\warn.wav",
            EndedEnabled = true,
            EndedSound = @"C:\sounds\end.wav",
            EndEarlyEnabled = true,
            EndEarlyPhrases = "has been awakened",
            EndEarlyText = "${mob} broke",
            TimerCountUp = true,
        });

        Line("You mesmerize a gnoll.", T0);
        Assert.True(Assert.Single(Bars(T0)).CountUp);
        _engine.Tick(T0.AddSeconds(20));
        Assert.Equal(@"C:\sounds\warn.wav", _fired.Last().AudioFilePath);

        Line("A gnoll has been awakened.", T0.AddSeconds(21));
        Assert.Equal("a gnoll broke", _fired.Last().DisplayText);

        Line("You mesmerize a gnoll.", T0.AddSeconds(40));
        _engine.Tick(T0.AddSeconds(70));
        Assert.Equal(@"C:\sounds\end.wav", _fired.Last().AudioFilePath);
    }

    [Fact]
    public void Conditions_and_number_checks_read_their_text()
    {
        Assert.Equal(new[] { new NumberCheck("N", ">", 5), new NumberCheck("N2", "<=", 1000) }, NumberCheck.ParseAll("N>5; N2 <= 1000; bad"));
        IReadOnlyList<VariableCondition> c = VariableCondition.ParseAll("adds < 3; boss = Vulak; phase is set; name contains ak");
        Assert.Equal(4, c.Count);
        Assert.True(c[0].Holds("2"));
        Assert.False(c[0].Holds("3"));
        Assert.True(c[0].Holds(null)); // unset counts as 0
        Assert.True(c[1].Holds("vulak"));
        Assert.False(c[2].Holds(null));
        Assert.True(c[3].Holds("Vulak"));
        Assert.Equal(90, TriggerEngineService.ParseDuration("1:30"));
        Assert.Equal(3723, TriggerEngineService.ParseDuration("1:02:03"));
        Assert.Equal(0, TriggerEngineService.ParseDuration("soon"));
    }

    [Fact]
    public void The_new_settings_travel_in_a_share_token()
    {
        var rule = new TriggerRule
        {
            Name = "Gaze",
            Pattern = "gazes at you",
            UseRegex = false,
            TimerDurationSeconds = 20,
            PreviousEnabled = true,
            PreviousPattern = "opens its eye",
            PreviousWithinSeconds = 15,
            TimerCountUp = true,
            TimerFromLine = true,
            NumberChecks = "N>5",
            EndEarlyEnabled = true,
            EndEarlyPhrases = "dies",
            EndEarlyText = "done",
            ClipboardEnabled = true,
            ClipboardText = "/rs gaze",
            VariableEnabled = true,
            VariableName = "gazes",
            VariableAction = VariableAction.Set,
            VariableValue = "${Character}",
            ConditionEnabled = true,
            ConditionText = "phase = 2",
            RestartMode = TimerRestartMode.PerTarget,
        };

        Assert.True(TriggerShareSerializer.TryImport(TriggerShareSerializer.Export(rule), out SharedItem? item, out string error), error);
        TriggerRule back = item!.Trigger!;
        Assert.True(back.PreviousEnabled);
        Assert.Equal("opens its eye", back.PreviousPattern);
        Assert.Equal(15, back.PreviousWithinSeconds);
        Assert.True(back.TimerCountUp);
        Assert.True(back.TimerFromLine);
        Assert.Equal("N>5", back.NumberChecks);
        Assert.Equal("done", back.EndEarlyText);
        Assert.Equal("/rs gaze", back.ClipboardText);
        Assert.Equal("gazes", back.VariableName);
        Assert.Equal(VariableAction.Set, back.VariableAction);
        Assert.Equal("${Character}", back.VariableValue);
        Assert.Equal("phase = 2", back.ConditionText);
        Assert.Equal(TimerRestartMode.PerTarget, back.RestartMode);
    }

    // ─────────────────────────── importers ───────────────────────────

    [Fact]
    public void Gina_stopwatches_counters_number_checks_times_clipboard_and_alert_sounds_come_across()
    {
        const string xml = """
            <SharedData><TriggerGroups><TriggerGroup><Name>Raid</Name><Triggers>
              <Trigger><Name>Watch</Name><TriggerText>{S} starts a fight</TriggerText><TimerType>Stopwatch</TimerType><TimerName>Fight</TimerName>
                <UseText>True</UseText><DisplayText>Fight {COUNTER}</DisplayText>
                <CopyToClipboard>True</CopyToClipboard><ClipboardText>/rs go {S}</ClipboardText></Trigger>
              <Trigger><Name>Lock</Name><TriggerText>hits for {N&gt;500} and locks {TS}</TriggerText><TimerType>Timer</TimerType><TimerDuration>10</TimerDuration>
                <TimerName>Lock</TimerName><UseTimerEnding>True</UseTimerEnding><TimerEndingTime>5</TimerEndingTime>
                <TimerEndingTrigger><PlayMediaFile>True</PlayMediaFile><MediaFileName>C:\nowhere\warn.wav</MediaFileName></TimerEndingTrigger>
                <UseTimerEnded>True</UseTimerEnded><TimerEndedTrigger><PlayMediaFile>True</PlayMediaFile><MediaFileName>end.wav</MediaFileName></TimerEndedTrigger></Trigger>
            </Triggers></TriggerGroup></TriggerGroups></SharedData>
            """;
        ForeignTriggerSet set = GinaTriggerReader.ReadXml(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "share.xml");

        TriggerRule watch = set.Triggers.Single(t => t.Rule.Name == "Watch").Rule;
        Assert.True(watch.TimerCountUp);
        Assert.Equal(3600, watch.TimerDurationSeconds);
        Assert.Equal("Fight ${Counter}", watch.AlertTextTemplate);
        Assert.True(watch.ClipboardEnabled);
        Assert.Equal("/rs go ${S}", watch.ClipboardText);
        Assert.Equal(string.Empty, watch.Notes);

        ForeignTrigger lockout = set.Triggers.Single(t => t.Rule.Name == "Lock");
        Assert.Equal("N>500", lockout.Rule.NumberChecks);
        Assert.True(lockout.Rule.TimerFromLine);
        Assert.True(lockout.Rule.WarningEnabled);
        Assert.Equal(@"C:\nowhere\warn.wav", lockout.Rule.WarningSound);
        Assert.Equal("end.wav", lockout.Rule.EndedSound);
        Assert.Contains("is not on this PC", lockout.Rule.Notes);
    }

    [Fact]
    public void Eqlogparser_previous_lines_early_alerts_progress_bars_sounds_and_variables_come_across()
    {
        const string json = """
            [ { "Name": "Raid", "Nodes": [
              { "Name": "Gaze", "TriggerData": { "Pattern": "gazes at you", "PreviousPattern": "opens its eye", "PreviousUseRegex": false,
                "TimerType": 3, "DurationSeconds": 20.0, "EndEarlyPattern": "dies", "EndEarlyTextToDisplay": "Gaze over",
                "WarningSeconds": 5, "WarningSoundToPlay": "warn.wav", "EndSoundToPlay": "end.wav",
                "VariableActions": [ { "ActionType": 0, "DataType": 1, "VariableName": "gazes" } ], "MatchVariableCondition": "phase = 2" } } ] } ]
            """;
        ForeignTrigger gaze = Assert.Single(EqlpTriggerReader.ReadExport(Encoding.UTF8.GetBytes(json), "x.tgf").Triggers);
        TriggerRule r = gaze.Rule;
        Assert.True(r.PreviousEnabled);
        Assert.Equal("(?i)opens\\ its\\ eye", r.PreviousPattern);
        Assert.True(r.TimerCountUp);
        Assert.Equal("Gaze over", r.EndEarlyText);
        Assert.Equal("warn.wav", r.WarningSound);
        Assert.Equal("end.wav", r.EndedSound);
        Assert.True(r.VariableEnabled);
        Assert.Equal(VariableAction.Add, r.VariableAction);
        Assert.Equal("phase = 2", r.ConditionText);
    }

    [Fact]
    public void Nag_sequences_conditions_variables_clipboard_per_target_timers_and_extra_alerts_come_across()
    {
        const string json = """
            { "folders": [], "triggers": [ {
              "name": "Curse", "useRegEx": false,
              "capturePhrases": [ { "phraseId": "a", "phrase": "begins to chant", "useRegEx": false },
                                  { "phraseId": "b", "phrase": "{S} is cursed", "useRegEx": false, "requirePreviousPhrase": true, "duration": 6 } ],
              "conditions": [ { "conditionType": 3, "operatorType": 4, "variableName": "curses", "variableValue": "3" } ],
              "actions": [
                { "actionType": 0, "displayText": "Cursed {S}" },
                { "actionType": 0, "displayText": "Cure {S} now" },
                { "actionType": 8, "displayText": "curses" },
                { "actionType": 9, "displayText": "/rs cure {S}" },
                { "actionType": 6, "displayText": "Curse", "duration": 24 } ] } ] }
            """;
        ForeignTriggerSet set = NagTriggerReader.ReadQuickShare(json, "{NAG:quick-share/x}");
        Assert.Equal(2, set.Triggers.Count);

        TriggerRule main = set.Triggers[0].Rule;
        Assert.Equal("Curse", main.Name);
        Assert.Equal("Cursed ${S}", main.AlertTextTemplate);
        Assert.True(main.PreviousEnabled);
        Assert.Equal("begins to chant", main.PreviousPattern);
        Assert.Equal(6, main.PreviousWithinSeconds);
        Assert.Equal("curses < 3", main.ConditionText);
        Assert.Equal("curses", main.VariableName);
        Assert.Equal(VariableAction.Add, main.VariableAction);
        Assert.Equal("/rs cure ${S}", main.ClipboardText);
        Assert.Equal(TimerRestartMode.PerTarget, main.RestartMode);
        Assert.Equal(24, main.TimerDurationSeconds);

        TriggerRule extra = set.Triggers[1].Rule;
        Assert.Equal("Curse (2)", extra.Name);
        Assert.Equal("Cure ${S} now", extra.AlertTextTemplate);
        Assert.Equal(main.PreviousPattern, extra.PreviousPattern);
        Assert.Equal(main.ConditionText, extra.ConditionText);
        Assert.False(extra.VariableEnabled);
        Assert.Equal(0, extra.TimerDurationSeconds);
    }
}
