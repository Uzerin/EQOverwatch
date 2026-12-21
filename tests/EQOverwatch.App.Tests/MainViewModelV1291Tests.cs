using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void A_mob_casting_complete_heal_or_gate_shows_text_a_bar_and_speaks_each_cast()
    {
        (Harness h, List<string> spoken) = BoxHarness();
        using (h)
        {
            StartFight(h, "Pli Thall");
            Line(h, "Stackprime", "Pli Thall begins casting Complete Heal.", 1);
            Line(h, "Stackprime", "Pli Thall begins casting Complete Heal.", 1); // a second Pli Thall
            Assert.Equal(new[] { "Complete heal", "Complete heal" }, spoken);
            Assert.Equal(new[] { ("Pli Thall", "Complete Heal"), ("Pli Thall", "Complete Heal (2)") }, h.Vm.InterruptCastsShowing());
            Assert.Contains(h.Pipeline.Triggers.Snapshot.Timers, t => t.Text == "Complete Heal (2)" && t.CharacterName == "Pli Thall");
            FloatingBanner banner = h.Vm.FloatingBanners(FightStart).First();
            Assert.Equal("Pli Thall – Complete Heal!", banner.Text);
            Assert.NotNull(banner.Color);

            // An interrupt ends the oldest; the mob's death ends the rest.
            Line(h, "Stackprime", "Pli Thall's Complete Heal spell is interrupted.", 2);
            Assert.Equal(new[] { ("Pli Thall", "Complete Heal (2)") }, h.Vm.InterruptCastsShowing());
            Assert.DoesNotContain(h.Pipeline.Triggers.Snapshot.Timers, t => t.Text == "Complete Heal");

            h.Vm.GateAlertSpeak = false;
            Line(h, "Stackprime", "Qua Thall begins to cast the gate spell.", 3);
            Line(h, "Stackprime", "Qua Thall begins casting Gate.", 3);
            Assert.Equal(2, spoken.Count);
            Assert.Contains(("Qua Thall", "Gate"), h.Vm.InterruptCastsShowing());
            Assert.Contains(h.Vm.FloatingBanners(FightStart), b => b.Text == "Qua Thall is GATING!");

            h.Vm.CompleteHealAlert = false;
            Assert.DoesNotContain(h.Vm.InterruptCastsShowing(), c => c.Mob == "Pli Thall");
            Line(h, "Stackprime", "Pli Thall begins casting Complete Heal.", 4);
            Assert.DoesNotContain(h.Vm.InterruptCastsShowing(), c => c.Mob == "Pli Thall");

            AppSettings saved = h.Vm.BuildSettings();
            Assert.False(saved.CompleteHealAlert);
            Assert.False(saved.GateAlertSpeak);
            Assert.True(saved.GateAlertBar);
        }
    }
}
