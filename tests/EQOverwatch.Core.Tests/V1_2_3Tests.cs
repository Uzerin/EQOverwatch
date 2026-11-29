using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1_2_3Tests
{
    [Fact]
    public void Daily_shares_follow_the_pacific_calendar_day()
    {
        var tenPm = new DateTime(2026, 11, 29, 6, 0, 0, DateTimeKind.Utc);      // Nov 28, 10 PM PST
        var afterMidnight = new DateTime(2026, 11, 29, 8, 5, 0, DateTimeKind.Utc); // Nov 29, 12:05 AM PST
        Assert.Equal(new DateOnly(2026, 11, 28), PacificDay.Of(tenPm));
        Assert.False(PacificDay.Same(tenPm, afterMidnight)); // two uploads two hours apart
        Assert.Equal(new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc), PacificDay.NextMidnightUtc(tenPm));

        var summer = new DateTime(2026, 7, 1, 6, 0, 0, DateTimeKind.Utc); // June 30, 11 PM PDT
        Assert.Equal(new DateTime(2026, 7, 1, 7, 0, 0, DateTimeKind.Utc), PacificDay.NextMidnightUtc(summer));
    }
}
