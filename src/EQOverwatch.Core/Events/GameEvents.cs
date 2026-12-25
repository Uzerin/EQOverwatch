using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Events;

/// <summary>
/// An event of the in-game calendar: its title, its first and last Pacific day, and the description from the player's own /calendar
/// export (empty for the dates that come with the app).
/// </summary>
public sealed record GameEvent(string Title, DateOnly First, DateOnly Last, string Text = "")
{
    /// <summary>Holidays, anniversaries, heritage and raid events get reminders; hot zones, game updates and raid tier unlocks do not.</summary>
    public bool Reminds => !Title.StartsWith("Hot Zones", StringComparison.OrdinalIgnoreCase)
        && !Title.Contains("Game Update", StringComparison.OrdinalIgnoreCase)
        && !Title.Contains("Raid Tier", StringComparison.OrdinalIgnoreCase);

    public bool IsOn(DateOnly day) => day >= First && day <= Last;
}

/// <summary>
/// The events of the game's /calendar window: the ones known when this version came out, with the player's own exports
/// ("EQCalendarExportDecember2026.ics") on top. Expansion unlocks are left out; the TLP tab has them.
/// </summary>
public static partial class GameEvents
{
    /// <summary>How far apart two starts of the same title may be and still be one event whose dates moved (monthly ones are 28 days apart).</summary>
    private const int SameEventDays = 25;

    public static IReadOnlyList<GameEvent> BuiltIn { get; } = new[]
    {
        E("Frostfell Celebration", 2026, 12, 3, 2027, 1, 7),
        E("New Year", 2026, 12, 26, 2027, 1, 21),
        E(HotZones, 2027, 1, 1, 2027, 3, 31),
        E("FOF: Raid Tier 1 Unlock", 2027, 1, 9, 2027, 1, 9),
        E("FOF: Raid Tier 2 Unlock", 2027, 2, 6, 2027, 2, 6),
        E("Erollisi Day Celebration", 2027, 2, 7, 2027, 2, 20),
        E("Brew Day Celebration", 2027, 2, 21, 2027, 2, 28),
        E("FOF: Raid Tier 3 Unlock", 2027, 3, 6, 2027, 3, 6),
        E("Anniversary: Overseer Quests", 2027, 3, 8, 2027, 4, 25),
        E("14th to 21st Anniversary Events", 2027, 3, 16, 2027, 5, 10),
        E("22nd-Current Anniversary Events", 2027, 3, 16, 2027, 5, 10),
        E("Bristlebane Day Celebration", 2027, 3, 24, 2027, 4, 6),
        E("Stomples Day Celebration", 2027, 3, 24, 2027, 4, 27),
        E(HotZones, 2027, 4, 1, 2027, 6, 30),
        E("5th-13th Anniversary Events", 2027, 4, 12, 2027, 5, 10),
        E("Rathe Day Conservation", 2027, 4, 19, 2027, 5, 2),
        E("Tempest Festival", 2027, 5, 3, 2027, 5, 16),
        E("Hardcore Heritage: Blackburrow, Cazic Thule, The Ruins of Old Guk, and The Estate of Unrest", 2027, 6, 2, 2027, 6, 15),
        E("Hardcore Heritage: City of Mist", 2027, 6, 2, 2027, 7, 6),
        E("Hardcore Heritage: Crushbone, The Permafrost Caverns, The Castle of Mistmoore, Nagafen's Lair, and Old Sebilis", 2027, 6, 16, 2027, 7, 6),
        E("Scorched Sky Celebration", 2027, 6, 28, 2027, 7, 11),
        E(HotZones, 2027, 7, 1, 2027, 9, 30),
        E("Death, Death, Death!", 2027, 7, 21, 2027, 8, 10),
        E("Living Legacy Raids", 2027, 8, 4, 2027, 8, 31),
        E("Stone Cold Summer", 2027, 8, 25, 2027, 9, 21),
        E("Festival of Shadow", 2027, 9, 14, 2027, 10, 11),
        E(HotZones, 2027, 10, 1, 2027, 12, 31),
        E("Nights of the Dead Celebration", 2027, 10, 13, 2027, 11, 9),
        E("Champions' Festival", 2027, 11, 5, 2027, 11, 15),
        E("Feast of Giving", 2027, 11, 10, 2027, 11, 28),
        E("Dragons, Dragons, Dragons! and Giants, Giants, Giants!", 2027, 11, 10, 2027, 11, 30),
        E("Frostfell Celebration", 2027, 12, 3, 2028, 1, 7),
        E("New Year", 2027, 12, 26, 2028, 1, 21),
    };

    private const string HotZones = "Hot Zones: Find the latest Hot Zone for your level!";

    private static GameEvent E(string title, int y1, int m1, int d1, int y2, int m2, int d2) =>
        new(title, new DateOnly(y1, m1, d1), new DateOnly(y2, m2, d2));

    /// <summary>The events in one export, without expansion unlocks.</summary>
    public static IReadOnlyList<GameEvent> Parse(string text, TimeZoneInfo? local = null)
    {
        var events = new List<GameEvent>();
        foreach (CalendarEntry e in TlpCalendar.Entries(text))
        {
            if (Title(e.Summary) is not { Length: > 0 } title || TlpCalendar.PacificDay(e.Start, local) is not { } first)
            {
                continue;
            }

            DateOnly last = TlpCalendar.PacificDay(e.End, local) is { } end && end >= first ? end : first;
            events.Add(new GameEvent(title, first, last, Clean(e.Description)));
        }

        return events;
    }

    /// <summary>Every event of the exports in the folder, the newest file winning.</summary>
    public static IReadOnlyList<GameEvent> ReadFolder(string? folder)
    {
        var all = new List<GameEvent>();
        foreach (string text in TlpCalendar.ReadTexts(folder))
        {
            Merge(all, Parse(text));
        }

        return all;
    }

    /// <summary>The built-in events with the exports' on top (their dates and descriptions replace the built-in ones), by first day.</summary>
    public static IReadOnlyList<GameEvent> Combine(IReadOnlyList<GameEvent> exported)
    {
        var all = BuiltIn.ToList();
        Merge(all, exported);
        return all.OrderBy(e => e.First).ThenBy(e => e.Last).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Merge(List<GameEvent> all, IReadOnlyList<GameEvent> newer)
    {
        foreach (GameEvent e in newer)
        {
            all.RemoveAll(o => o.Title.Equals(e.Title, StringComparison.OrdinalIgnoreCase) && Math.Abs(o.First.DayNumber - e.First.DayNumber) <= SameEventDays);
            all.Add(e);
        }
    }

    /// <summary>
    /// The title to show, or null for an expansion unlock. The calendar puts a short label before a colon ("Frostfell: Frostfell
    /// Celebration"), which is dropped unless the rest needs it ("FOF: Raid Tier 1 Unlock").
    /// </summary>
    internal static string? Title(string summary)
    {
        summary = summary.Trim();
        if (UnlocksRegex().IsMatch(summary))
        {
            return null;
        }

        int colon = summary.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return summary;
        }

        string label = summary[..colon].Trim(), rest = summary[(colon + 1)..].Trim();
        if (TlpServers.FindBuiltIn(label) is not null && rest.Contains("unlock", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        bool keep = rest.Length == 0 || rest.StartsWith("Raid Tier", StringComparison.OrdinalIgnoreCase)
            || label.Equals("Hot Zones", StringComparison.OrdinalIgnoreCase) || label.Equals("Anniversary", StringComparison.OrdinalIgnoreCase);
        return keep ? summary : rest;
    }

    /// <summary>A description without the game's color codes, its line breaks as lines.</summary>
    internal static string Clean(string description)
    {
        string text = BreakRegex().Replace(description, "\n").Replace("\\n", "\n", StringComparison.Ordinal);
        text = WebUtility.HtmlDecode(TagRegex().Replace(text, string.Empty));
        text = string.Join("\n", text.Split('\n').Select(l => SpacesRegex().Replace(l, " ").Trim()));
        return LinesRegex().Replace(text, "\n\n").Trim();
    }

    /// <summary>
    /// The achievements of an event: the holidays' are named after it ("Frostfell: Lost Toymakers"), the anniversaries' carry the year
    /// ("14th Anniversary Tasks") that the event's title gives a range of.
    /// </summary>
    public static IReadOnlyList<AchievementEntry> AchievementsFor(GameEvent e, IEnumerable<AchievementEntry> achievements)
    {
        Match range = AnniversaryRegex().Match(e.Title);
        int from = range.Success ? int.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        int to = !range.Success ? 0 : range.Groups[2].Success ? int.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture) : int.MaxValue;
        return achievements.Where(a => a.Category.StartsWith(EventCategory, StringComparison.OrdinalIgnoreCase)
            && !a.Category.EndsWith("Collections", StringComparison.OrdinalIgnoreCase) && Matches(a.Name)).ToList();

        bool Matches(string name)
        {
            if (range.Success)
            {
                Match year = YearRegex().Match(name);
                return year.Success && int.Parse(year.Groups[1].Value, CultureInfo.InvariantCulture) is int n && n >= from && n <= to;
            }

            int colon = name.IndexOf(": ", StringComparison.Ordinal);
            return colon > 0
                ? e.Title.StartsWith(name[..colon], StringComparison.OrdinalIgnoreCase)
                : name.StartsWith(e.Title + " ", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The achievement categories whose steps are kept for this tab: "Events: Holiday", "Events: Anniversary" and so on.</summary>
    public const string EventCategory = "Events: ";

    [GeneratedRegex(@"\bUnlocks\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnlocksRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"</?[a-z][^<>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex LinesRegex();

    [GeneratedRegex(@"^(\d+)(?:st|nd|rd|th)\s*(?:-|to)\s*(?:(\d+)(?:st|nd|rd|th)|Current) Anniversary", RegexOptions.IgnoreCase)]
    private static partial Regex AnniversaryRegex();

    [GeneratedRegex(@"^(\d+)(?:st|nd|rd|th) Anniversary", RegexOptions.IgnoreCase)]
    private static partial Regex YearRegex();
}
