using EQOverwatch.Core.Experience;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.24.5: a character name used on two servers has its own experience row on each.</summary>
public class SameNameExperienceTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Experience_is_counted_per_character_and_server()
    {
        var xp = new ExperienceTracker(T0);
        xp.SetStartingPoint("Quillwick", 60, 10, "frostreaver");
        xp.SetStartingPoint("Quillwick", 22, 40, "vaniki");
        xp.OnLine("Quillwick", "frostreaver", "You gain experience! (1.5%)", T0.AddMinutes(1));
        xp.OnLine("Quillwick", "vaniki", "You gain party experience! (4.0%)", T0.AddMinutes(2));
        xp.OnLine("Quillwick", "vaniki", "You gain party experience! (4.0%)", T0.AddMinutes(3));

        IReadOnlyList<ExperienceRow> rows = xp.Rows(T0.AddMinutes(4), (_, _) => 0);
        Assert.Equal(2, rows.Count);
        ExperienceRow frost = rows.Single(r => r.Server == "frostreaver");
        ExperienceRow vaniki = rows.Single(r => r.Server == "vaniki");
        Assert.Equal(("Quillwick", 60, 1.5, 1), (frost.Character, frost.Level, frost.XpPercent, frost.Kills));
        Assert.Equal(("Quillwick", 22, 8.0, 2), (vaniki.Character, vaniki.Level, vaniki.XpPercent, vaniki.Kills));
        Assert.Equal(48.0, vaniki.ProgressPercent!.Value, 3);
    }
}
