using System.Globalization;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1291InterruptAlertTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 19, 56, 0);

    private static void Feed(LiveDpsTracker tracker, string owner, DateTime at, string message)
    {
        string line = "[" + at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture) + "] " + message;
        tracker.OnLogOwner(owner);
        if (CombatLineParser.TryParse(line, at, owner, out CombatEvent e))
        {
            tracker.OnCombatEvent(e);
        }
        else
        {
            tracker.OnLogClock(at);
            tracker.OnNonCombatMessage(line.AsSpan(LogLineFormat.MessageOffset));
        }
    }

    [Theory]
    [InlineData("Qua Thall begins to cast the gate spell.", "Qua Thall", InterruptSpell.Gate, false, MobCastForm.GateLine)]
    [InlineData("Qua Thall begins casting Gate.", "Qua Thall", InterruptSpell.Gate, false, MobCastForm.SpellName)]
    [InlineData("Pli Thall begins casting Complete Heal.", "Pli Thall", InterruptSpell.CompleteHeal, false, MobCastForm.SpellName)]
    [InlineData("Pli Thall begins to cast a spell. <Complete Heal>", "Pli Thall", InterruptSpell.CompleteHeal, false, MobCastForm.SpellName)]
    [InlineData("Pli Thall's Complete Heal spell is interrupted.", "Pli Thall", InterruptSpell.CompleteHeal, true, MobCastForm.SpellName)]
    [InlineData("a goblin's Gate spell is interrupted.", "a goblin", InterruptSpell.Gate, true, MobCastForm.SpellName)]
    public void Gate_and_complete_heal_lines_are_read(string message, string caster, InterruptSpell spell, bool interrupted, MobCastForm form)
    {
        Assert.True(MobCastLineParser.TryParse(message, out MobCastLine line));
        Assert.Equal(new MobCastLine(caster, spell, interrupted, form), line);
    }

    [Theory]
    [InlineData("You begin casting Complete Heal.")]
    [InlineData("Pli Thall begins casting Word of Command.")]
    [InlineData("Pli Thall's Superior Healing spell is interrupted.")]
    [InlineData("Qua Thall begins casting Gate Reflection.")]
    public void Other_lines_are_not(string message) => Assert.False(MobCastLineParser.TryParse(message, out _));

    [Fact]
    public void Only_mobs_in_a_fight_alert_and_each_cast_once_across_logs()
    {
        var tracker = new LiveDpsTracker();
        tracker.AddKnownPlayer("Stackprime");
        tracker.AddKnownPlayer("Oodles");
        tracker.AddKnownPlayer("Mendwell");
        var seen = new List<string>();
        tracker.MobCast += (who, l) => seen.Add($"{who}:{l.Caster}:{l.Spell}:{(l.Interrupted ? "stop" : "start")}");

        Feed(tracker, "Mendwell", T0, "Mendwell begins casting Complete Heal."); // a player, no fight
        Feed(tracker, "Stackprime", T0.AddSeconds(1), "You slash Pli Thall for 100 points of damage.");
        Feed(tracker, "Stackprime", T0.AddSeconds(2), "Mendwell begins casting Complete Heal."); // a player during a fight
        Feed(tracker, "Stackprime", T0.AddSeconds(2), "Pli Thall begins casting Complete Heal.");
        Feed(tracker, "Oodles", T0.AddSeconds(2), "Pli Thall begins casting Complete Heal."); // the same cast in a box's log
        Feed(tracker, "Stackprime", T0.AddSeconds(3), "Pli Thall's Complete Heal spell is interrupted.");
        Feed(tracker, "Oodles", T0.AddSeconds(3), "Pli Thall's Complete Heal spell is interrupted.");

        // Gate: both lines of one cast count once; two mobs with the same name gating are two casts.
        Feed(tracker, "Stackprime", T0.AddSeconds(4), "Qua Thall begins to cast the gate spell.");
        Feed(tracker, "Stackprime", T0.AddSeconds(4), "Qua Thall begins casting Gate.");
        Feed(tracker, "Stackprime", T0.AddSeconds(4), "Qua Thall begins to cast the gate spell.");
        Feed(tracker, "Stackprime", T0.AddSeconds(4), "Qua Thall begins casting Gate.");
        Feed(tracker, "Oodles", T0.AddSeconds(4), "Qua Thall begins to cast the gate spell.");

        Assert.Equal(new[]
        {
            "Stackprime:Pli Thall:CompleteHeal:start",
            "Stackprime:Pli Thall:CompleteHeal:stop",
            "Stackprime:Qua Thall:Gate:start",
            "Stackprime:Qua Thall:Gate:start",
        }, seen);
    }

    [Fact]
    public void Lines_read_in_from_an_old_log_never_alert()
    {
        var tracker = new LiveDpsTracker();
        tracker.AddKnownPlayer("Stackprime");
        int seen = 0;
        tracker.MobCast += (_, _) => seen++;
        tracker.BeginBatch();
        Feed(tracker, "Stackprime", T0, "You slash Pli Thall for 100 points of damage.");
        Feed(tracker, "Stackprime", T0.AddSeconds(1), "Pli Thall begins casting Complete Heal.");
        tracker.EndBatch();
        Assert.Equal(0, seen);
    }
}
