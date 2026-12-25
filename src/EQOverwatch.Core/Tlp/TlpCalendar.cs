using System.Globalization;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Tlp;

/// <summary>An unlock read from the game's /calendar export: the server, the expansion (1 = Classic), its Pacific day and any level cap.</summary>
public sealed record TlpCalendarEvent(string Server, int Expansion, DateOnly Date, int? LevelCap);

/// <summary>One event of an export as written (times as the file has them, the color codes still in the description).</summary>
public sealed record CalendarEntry(string Start, string End, string Summary, string Description);

/// <summary>
/// Reads the files the game's /calendar window exports to the EverQuest folder ("EQCalendarExportDecember2026.ics"): each event
/// like "Fangbreaker: Prophecy of Ro Unlocks" becomes that server's unlock day. Times in the file are the player's local time; the
/// unlock day is the Pacific day of that moment.
/// </summary>
public static partial class TlpCalendar
{
    public const string FilePattern = "EQCalendarExport*.ics";

    /// <summary>Every unlock in every export in <paramref name="folder"/>; for the same server and expansion the newest file wins.</summary>
    public static IReadOnlyList<TlpCalendarEvent> ReadFolder(string? folder)
    {
        var byUnlock = new Dictionary<(string, int), TlpCalendarEvent>();
        foreach (string text in ReadTexts(folder))
        {
            foreach (TlpCalendarEvent e in Parse(text))
            {
                byUnlock[(e.Server, e.Expansion)] = e;
            }
        }

        return byUnlock.Values.OrderBy(e => e.Date).ThenBy(e => e.Server, StringComparer.Ordinal).ToList();
    }

    /// <summary>The text of every export in the folder, oldest file first (files that can't be read are skipped).</summary>
    public static IEnumerable<string> ReadTexts(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            yield break;
        }

        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(folder).GetFiles(FilePattern).OrderBy(f => f.LastWriteTimeUtc).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (FileInfo file in files)
        {
            string text;
            try
            {
                text = File.ReadAllText(file.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            yield return text;
        }
    }

    /// <summary>The unlocks in one iCal file (events that name no known server or expansion are skipped).</summary>
    public static IReadOnlyList<TlpCalendarEvent> Parse(string text) =>
        Entries(text).Select(e => ToEvent(e.Start, e.Summary)).OfType<TlpCalendarEvent>().ToList();

    /// <summary>Every event with a start and a title in one iCal file.</summary>
    public static IReadOnlyList<CalendarEntry> Entries(string text)
    {
        var events = new List<CalendarEntry>();
        string? start = null, summary = null;
        string end = string.Empty, description = string.Empty;
        bool inEvent = false;

        // Long lines are folded: a line starting with a space or tab continues the one before.
        var lines = new List<string>();
        foreach (string raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && lines.Count > 0)
            {
                lines[^1] += raw[1..];
            }
            else
            {
                lines.Add(raw.TrimEnd('\r'));
            }
        }

        foreach (string line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                (inEvent, start, summary, end, description) = (true, null, null, string.Empty, string.Empty);
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && start is not null && summary is not null)
                {
                    events.Add(new CalendarEntry(start, end, summary, description));
                }

                inEvent = false;
                continue;
            }

            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (!inEvent || colon <= 0)
            {
                continue;
            }

            string name = line[..colon].Split(';')[0];
            string value = line[(colon + 1)..];
            if (name.Equals("DTSTART", StringComparison.OrdinalIgnoreCase))
            {
                start = value;
            }
            else if (name.Equals("SUMMARY", StringComparison.OrdinalIgnoreCase))
            {
                summary = Unescape(value);
            }
            else if (name.Equals("DTEND", StringComparison.OrdinalIgnoreCase))
            {
                end = value;
            }
            else if (name.Equals("DESCRIPTION", StringComparison.OrdinalIgnoreCase))
            {
                description = Unescape(value);
            }
        }

        return events;
    }

    private static string Unescape(string value) =>
        value.Replace("\\,", ",", StringComparison.Ordinal).Replace("\\;", ";", StringComparison.Ordinal);

    private static TlpCalendarEvent? ToEvent(string start, string summary)
    {
        DateOnly? day = PacificDay(start);
        if (day is not { } date)
        {
            return null;
        }

        int colon = summary.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !summary.Contains("unlock", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        TlpServer? server = TlpServers.FindBuiltIn(summary[..colon].Trim());
        string rest = summary[(colon + 1)..];
        IReadOnlyList<string> names = Maps.ZoneDirectory.ExpansionNames;
        int expansion = Enumerable.Range(0, names.Count)
            .Where(i => rest.Contains(names[i], StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => names[i].Length).Select(i => i + 1).FirstOrDefault();
        if (server is null || expansion == 0)
        {
            return null;
        }

        Match cap = LevelCapRegex().Match(rest);
        int? levelCap = cap.Success && int.TryParse(cap.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int c) ? c : null;
        return new TlpCalendarEvent(server.Key, expansion, date, levelCap);
    }

    /// <summary>
    /// The Pacific day of a DTSTART. The game writes the time in the player's own time zone ("All dates and times are in your local
    /// time zone"), a trailing Z means UTC, and a day alone is taken as it is.
    /// </summary>
    internal static DateOnly? PacificDay(string start, TimeZoneInfo? local = null)
    {
        if (DateTime.TryParseExact(start, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmmss'Z'" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at))
        {
            DateTime utc = start.EndsWith('Z')
                ? DateTime.SpecifyKind(at, DateTimeKind.Utc)
                : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), local ?? TimeZoneInfo.Local);
            return TlpServers.Today(utc);
        }

        return start.Length >= 8 && DateOnly.TryParseExact(start[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;
    }

    [GeneratedRegex(@"level cap\D{0,30}?(\d{2,3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex LevelCapRegex();
}
