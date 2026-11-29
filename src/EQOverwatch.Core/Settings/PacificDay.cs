namespace EQOverwatch.Core.Settings;

/// <summary>
/// The Pacific calendar day (with daylight saving), which the daily shares follow: each one goes up once per Pacific day, so an app open
/// at 10 PM uploads then and again just after midnight.
/// </summary>
public static class PacificDay
{
    private static readonly TimeZoneInfo Pacific = FindPacific();

    private static TimeZoneInfo FindPacific()
    {
        foreach (string id in new[] { "America/Los_Angeles", "Pacific Standard Time" })
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone))
            {
                return zone;
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("Pacific", TimeSpan.FromHours(-8), "Pacific", "Pacific");
    }

    /// <summary>The Pacific date a moment (UTC) falls on.</summary>
    public static DateOnly Of(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Pacific));

    /// <summary>True when the two moments (UTC) fall on the same Pacific day.</summary>
    public static bool Same(DateTime a, DateTime b) => Of(a) == Of(b);

    /// <summary>The next Pacific midnight after <paramref name="utc"/>, in UTC.</summary>
    public static DateTime NextMidnightUtc(DateTime utc)
    {
        DateOnly tomorrow = Of(utc).AddDays(1);
        DateTime local = tomorrow.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, Pacific);
    }
}
