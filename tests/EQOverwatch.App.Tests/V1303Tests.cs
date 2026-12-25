using EQOverwatch.Core.Experience;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.30.3: Lesson of the Devoted on the Leveling tab instead of a bonus.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void The_bonus_line_names_the_lesson_and_keeps_a_real_bonus_current()
    {
        using var h = new Harness();
        h.Dialogs.LogFiles = new[] { h.CreateLog("Quillwick") };
        h.Vm.AddLogCommand.Execute(null);
        string server = h.Vm.Logs[0].ServerName ?? string.Empty;
        DateTime now = DateTime.UtcNow;
        h.Pipeline.Activity.OnLogLine("Quillwick", server, "You say, 'hi'", now);
        h.Pipeline.Lessons.OnLine("Quillwick", server, LessonClock.LandedLine, now);
        h.Vm.Refresh();
        Assert.Equal("Lesson of the Devoted: +100% XP, 30 min left.", h.Vm.BonusXpText);

        for (int i = 0; i < 4; i++)
        {
            h.Vm.BonusXp.Observe(i < 2 ? 1.2 : 2, 5, FightStart.AddMinutes(i));
        }

        Assert.Contains("+60%", h.Vm.BonusXpText, StringComparison.Ordinal);
        h.Vm.BonusXp.Observe(2, 5, FightStart.AddMinutes(4));
        h.Vm.BonusXp.Observe(2, 5, FightStart.AddMinutes(5));
        h.Vm.Refresh();
        Assert.Contains("+100% over your usual kills", h.Vm.BonusXpText, StringComparison.Ordinal);
    }
}
