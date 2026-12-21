using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Interrupt alerts: a mob you're fighting starts casting Gate or Complete Heal. A flashing line on the floating text overlay, a cast bar
// on Raid Triggers and a spoken word, so someone can stun or interrupt it. Each cast has its own bar (mobs with the same name too); an
// interrupted line ends the oldest bar of that mob and spell, and so does the mob's death.
public partial class MainViewModel
{
    public static readonly Guid InterruptAlertSourceId = new("3c9e51b7-4a20-4f6d-8a1e-6d2b7f90c4e3");
    private const string InterruptAlertSourceName = "Interrupt alerts";

    /// <summary>How long each cast takes (its bar's length, and the most its text shows).</summary>
    public static readonly TimeSpan GateCastTime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CompleteHealCastTime = TimeSpan.FromSeconds(10);

    private static readonly System.Windows.Media.Color GateColor = System.Windows.Media.Color.FromRgb(0xFF, 0x5A, 0x4A);
    private static readonly System.Windows.Media.Color CompleteHealColor = System.Windows.Media.Color.FromRgb(0xFF, 0xB3, 0x47);

    [ObservableProperty] private bool _gateAlert = true;
    [ObservableProperty] private bool _gateAlertText = true;
    [ObservableProperty] private bool _gateAlertBar = true;
    [ObservableProperty] private bool _gateAlertSpeak = true;
    [ObservableProperty] private bool _completeHealAlert = true;
    [ObservableProperty] private bool _completeHealAlertText = true;
    [ObservableProperty] private bool _completeHealAlertBar = true;
    [ObservableProperty] private bool _completeHealAlertSpeak = true;

    partial void OnGateAlertChanged(bool value) => InterruptSettingChanged(value, InterruptSpell.Gate);
    partial void OnGateAlertTextChanged(bool value) => SaveUnlessRestoring();
    partial void OnGateAlertBarChanged(bool value) => SaveUnlessRestoring();
    partial void OnGateAlertSpeakChanged(bool value) => SaveUnlessRestoring();
    partial void OnCompleteHealAlertChanged(bool value) => InterruptSettingChanged(value, InterruptSpell.CompleteHeal);
    partial void OnCompleteHealAlertTextChanged(bool value) => SaveUnlessRestoring();
    partial void OnCompleteHealAlertBarChanged(bool value) => SaveUnlessRestoring();
    partial void OnCompleteHealAlertSpeakChanged(bool value) => SaveUnlessRestoring();

    /// <summary>One cast showing: its mob, spell, bar label, banner key and when it ends.</summary>
    private sealed record InterruptCast(string Mob, InterruptSpell Spell, string Label, string BannerKey, DateTime Until);

    private readonly object _interruptGate = new();
    private readonly List<InterruptCast> _interruptCasts = new();
    private int _interruptNumber;

    private void InitializeInterruptAlerts()
    {
        _pipeline.LiveDps.MobCast += OnMobCast;
        _pipeline.LiveDps.EncounterKilled += fight => EndInterruptCasts(fight.TargetName, null, all: true);
    }

    private void RestoreInterruptAlerts(AppSettings settings)
    {
        GateAlert = settings.GateAlert;
        GateAlertText = settings.GateAlertText;
        GateAlertBar = settings.GateAlertBar;
        GateAlertSpeak = settings.GateAlertSpeak;
        CompleteHealAlert = settings.CompleteHealAlert;
        CompleteHealAlertText = settings.CompleteHealAlertText;
        CompleteHealAlertBar = settings.CompleteHealAlertBar;
        CompleteHealAlertSpeak = settings.CompleteHealAlertSpeak;
    }

    private void SaveInterruptAlerts(AppSettings settings)
    {
        settings.GateAlert = GateAlert;
        settings.GateAlertText = GateAlertText;
        settings.GateAlertBar = GateAlertBar;
        settings.GateAlertSpeak = GateAlertSpeak;
        settings.CompleteHealAlert = CompleteHealAlert;
        settings.CompleteHealAlertText = CompleteHealAlertText;
        settings.CompleteHealAlertBar = CompleteHealAlertBar;
        settings.CompleteHealAlertSpeak = CompleteHealAlertSpeak;
    }

    private void InterruptSettingChanged(bool on, InterruptSpell spell)
    {
        if (!on)
        {
            List<string> mobs;
            lock (_interruptGate)
            {
                mobs = _interruptCasts.Where(c => c.Spell == spell).Select(c => c.Mob).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            foreach (string mob in mobs)
            {
                EndInterruptCasts(mob, spell, all: true);
            }
        }

        SaveUnlessRestoring();
    }

    /// <summary>The casts showing now (for tests).</summary>
    public IReadOnlyList<(string Mob, string Label)> InterruptCastsShowing()
    {
        lock (_interruptGate)
        {
            return _interruptCasts.Select(c => (c.Mob, c.Label)).ToList();
        }
    }

    internal void OnMobCast(string character, MobCastLine line)
    {
        DateTime now = BoxAlertClock();
        bool gate = line.Spell == InterruptSpell.Gate;
        if (line.Interrupted)
        {
            EndInterruptCasts(line.Caster, line.Spell, all: false);
            return;
        }

        if (!(gate ? GateAlert : CompleteHealAlert))
        {
            return;
        }

        TimeSpan castTime = gate ? GateCastTime : CompleteHealCastTime;
        string spellName = gate ? "Gate" : "Complete Heal";
        InterruptCast cast;
        lock (_interruptGate)
        {
            _interruptCasts.RemoveAll(c => c.Until <= now);
            // Each cast its own bar: "Gate", then "Gate (2)" for a second one of the same name while the first still shows.
            var used = _interruptCasts.Where(c => c.Spell == line.Spell && c.Mob.Equals(line.Caster, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int n = 1;
            while (used.Contains(n == 1 ? spellName : $"{spellName} ({n})"))
            {
                n++;
            }

            string label = n == 1 ? spellName : $"{spellName} ({n})";
            cast = new InterruptCast(line.Caster, line.Spell, label, $"interrupt|{++_interruptNumber}|", now + castTime);
            _interruptCasts.Add(cast);
        }

        if (gate ? GateAlertBar : CompleteHealAlertBar)
        {
            _pipeline.Triggers.StartTimer(InterruptAlertSourceId, InterruptAlertSourceName, line.Caster, cast.Label, castTime.TotalSeconds, now);
        }

        if (gate ? GateAlertText : CompleteHealAlertText)
        {
            string text = gate ? $"{line.Caster} is GATING!" : $"{line.Caster} – Complete Heal!";
            StartControlBanner(cast.BannerKey, line.Caster, text, now, now + castTime, stun: false, AlertOverlay.FloatingText,
                gate ? GateColor : CompleteHealColor);
        }

        if (gate ? GateAlertSpeak : CompleteHealAlertSpeak)
        {
            _pipeline.Triggers.PublishAudio(InterruptAlertSourceId, InterruptAlertSourceName, character, gate ? "Gating" : "Complete heal", now);
        }
    }

    /// <summary>Ends the oldest (or, with <paramref name="all"/>, every) cast of the mob and spell (any spell when null).</summary>
    private void EndInterruptCasts(string mob, InterruptSpell? spell, bool all)
    {
        List<InterruptCast> ended;
        lock (_interruptGate)
        {
            ended = _interruptCasts
                .Where(c => c.Mob.Equals(mob.Trim(), StringComparison.OrdinalIgnoreCase) && (spell is null || c.Spell == spell))
                .Take(all ? int.MaxValue : 1)
                .ToList();
            foreach (InterruptCast cast in ended)
            {
                _interruptCasts.Remove(cast);
            }
        }

        foreach (InterruptCast cast in ended)
        {
            _pipeline.Triggers.CancelTimer(InterruptAlertSourceId, cast.Mob, cast.Label);
            EndControlAlerts(cast.BannerKey);
        }
    }
}
