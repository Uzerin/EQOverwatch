using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.GameNotes;

/// <summary>What a note is: a monthly game update, a hotfix, or something else (the FAQ).</summary>
public enum GameNoteKind
{
    Other,
    Patch,
    Hotfix,
}

/// <summary>One post from the EverQuest forums' Game Update Notes: Live board.</summary>
/// <param name="Id">The forum thread number.</param>
/// <param name="Slug">The thread's address name ("hotfix-notes-december-8-2026").</param>
/// <param name="Body">The first post as plain text: "## " starts a heading line, "• " a list item (indented two spaces per level).</param>
public sealed record GameNote(long Id, string Slug, string Title, DateTime PostedUtc, string Body)
{
    public const string ForumUrl = "https://forums.everquest.com/index.php?forums/game-update-notes-live.9/";

    /// <summary>The News and Announcements board (the News tab).</summary>
    public const string NewsUrl = "https://forums.everquest.com/index.php?forums/news-and-announcements.2/";

    public string Url => $"https://forums.everquest.com/index.php?threads/{Slug}.{Id.ToString(CultureInfo.InvariantCulture)}/";

    public GameNoteKind Kind => KindOf(Title);

    public static GameNoteKind KindOf(string title) =>
        title.Contains("hotfix", StringComparison.OrdinalIgnoreCase) ? GameNoteKind.Hotfix
        : title.Contains("update notes", StringComparison.OrdinalIgnoreCase) || title.Contains("patch", StringComparison.OrdinalIgnoreCase)
            ? GameNoteKind.Patch
            : GameNoteKind.Other;
}

/// <summary>A thread as the forum's list pages show it, before its text is read.</summary>
public sealed record GameNoteListing(long Id, string Slug, string Title, DateTime PostedUtc)
{
    /// <summary>When the thread's last reply was posted (the list is in this order); default when the page didn't say.</summary>
    public DateTime LastPostUtc { get; init; }
}

/// <summary>Reads the forum's (XenForo) list pages and thread pages.</summary>
public static partial class GameNoteParser
{
    [GeneratedRegex(@"js-threadListItem-(\d+)""")]
    private static partial Regex ItemStart();

    // The address name may hold escaped characters: "let%E2%80%99s-welcome-2027".
    [GeneratedRegex(@"<div class=""structItem-title"">[\s\S]*?<a href=""/index\.php\?threads/([^""/]+)\.(\d+)/""[^>]*>([^<]{1,300})</a>")]
    private static partial Regex ItemTitle();

    [GeneratedRegex(@"structItem-startDate[\s\S]*?data-time=""(\d+)""")]
    private static partial Regex ItemTime();

    [GeneratedRegex(@"structItem-latestDate[^>]*data-time=""(\d+)""")]
    private static partial Regex ItemLatest();

    /// <summary>The threads on one list page, in page order.</summary>
    public static IReadOnlyList<GameNoteListing> ParseList(string html)
    {
        var list = new List<GameNoteListing>();
        MatchCollection starts = ItemStart().Matches(html);
        for (int i = 0; i < starts.Count; i++)
        {
            int from = starts[i].Index;
            int to = i + 1 < starts.Count ? starts[i + 1].Index : html.Length;
            string block = html[from..to];
            Match title = ItemTitle().Match(block);
            Match time = ItemTime().Match(block);
            if (!title.Success || !long.TryParse(title.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
            {
                continue;
            }

            DateTime posted = time.Success && long.TryParse(time.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long unix)
                ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime
                : default;
            string name = WebUtility.HtmlDecode(title.Groups[3].Value).Trim();
            Match latest = ItemLatest().Match(block);
            DateTime last = latest.Success && long.TryParse(latest.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long lastUnix)
                ? DateTimeOffset.FromUnixTimeSeconds(lastUnix).UtcDateTime
                : default;
            if (list.All(l => l.Id != id))
            {
                list.Add(new GameNoteListing(id, title.Groups[1].Value, name, posted) { LastPostUtc = last });
            }
        }

        return list;
    }

    /// <summary>The highest page number a list page of <paramref name="forumUrl"/>'s board links to (1 when it has no page links).</summary>
    public static int LastPage(string html, string forumUrl = GameNote.ForumUrl)
    {
        string board = forumUrl[(forumUrl.IndexOf("forums/", StringComparison.Ordinal) + "forums/".Length)..].TrimEnd('/');
        int last = 1;
        foreach (Match m in Regex.Matches(html, "forums/" + Regex.Escape(board) + @"/page-(\d+)(?=\x22)"))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int page) && page > last && page < 1000)
            {
                last = page;
            }
        }

        return last;
    }

    /// <summary>The first post of a thread page as plain text (see <see cref="GameNote.Body"/>), or null when the page has none.</summary>
    public static string? ParseThreadBody(string html)
    {
        int article = html.IndexOf("<article class=\"message", StringComparison.Ordinal);
        if (article < 0)
        {
            return null;
        }

        const string Wrapper = "<div class=\"bbWrapper\">";
        int start = html.IndexOf(Wrapper, article, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += Wrapper.Length;
        int end = html.IndexOf("<div class=\"js-selectToQuoteEnd\">", start, StringComparison.Ordinal);
        if (end < 0)
        {
            end = html.IndexOf("</article>", start, StringComparison.Ordinal);
        }

        if (end < 0)
        {
            return null;
        }

        string inner = html[start..end].TrimEnd();
        if (inner.EndsWith("</div>", StringComparison.Ordinal))
        {
            inner = inner[..^"</div>".Length];
        }

        return HtmlToText(inner);
    }

    [GeneratedRegex(@"<(/?)([a-zA-Z0-9]+)[^>]*>|([^<]+)")]
    private static partial Regex Token();

    /// <summary>Turns a post's HTML into the plain text format of <see cref="GameNote.Body"/>.</summary>
    public static string HtmlToText(string html)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        string prefix = string.Empty;
        int depth = 0;

        void Flush(bool blankIfEmpty = false)
        {
            string text = Regex.Replace(line.ToString(), @"[ \t ]+", " ").Trim();
            line.Clear();
            if (text.Length > 0)
            {
                lines.Add(prefix + text);
            }
            else if (blankIfEmpty && prefix.Length == 0 && lines.Count > 0 && lines[^1].Length > 0)
            {
                lines.Add(string.Empty);
            }

            prefix = string.Empty;
        }

        foreach (Match m in Token().Matches(html))
        {
            if (m.Groups[3].Success)
            {
                string text = WebUtility.HtmlDecode(m.Groups[3].Value).Replace("​", string.Empty, StringComparison.Ordinal)
                    .Replace('\r', ' ').Replace('\n', ' ');
                line.Append(text);
                continue;
            }

            bool closing = m.Groups[1].Value == "/";
            string tag = m.Groups[2].Value.ToLowerInvariant();
            switch (tag)
            {
                case "br":
                    Flush(blankIfEmpty: true);
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    Flush();
                    if (!closing)
                    {
                        if (lines.Count > 0 && lines[^1].Length > 0)
                        {
                            lines.Add(string.Empty);
                        }

                        prefix = "## ";
                    }

                    break;
                case "ul" or "ol":
                    Flush();
                    depth = Math.Max(0, depth + (closing ? -1 : 1));
                    break;
                case "li":
                    Flush();
                    if (!closing)
                    {
                        prefix = new string(' ', 2 * Math.Max(0, depth - 1)) + "• ";
                    }

                    break;
                case "p" or "div" or "blockquote" or "table":
                    Flush(blankIfEmpty: closing && tag == "p");
                    break;
                case "tr":
                    Flush();
                    break;
                case "td" or "th":
                    if (closing)
                    {
                        line.Append("  ");
                    }

                    break;
            }
        }

        Flush();
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        // At most one blank line in a row.
        var result = new StringBuilder();
        bool blank = false;
        foreach (string l in lines)
        {
            if (l.Length == 0)
            {
                if (blank || result.Length == 0)
                {
                    continue;
                }

                blank = true;
            }
            else
            {
                blank = false;
            }

            result.Append(l).Append('\n');
        }

        return result.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// When the next monthly game update is likely: the game's FAQ says updates usually come on the third Wednesday of the month. Returns
    /// this month's third Wednesday when it is still ahead (or today) and no update was posted this month yet, else next month's.
    /// </summary>
    public static DateTime NextPatchDay(DateTime today, DateTime? latestPatchLocal)
    {
        DateTime ThirdWednesday(int year, int month)
        {
            var first = new DateTime(year, month, 1);
            int offset = ((int)DayOfWeek.Wednesday - (int)first.DayOfWeek + 7) % 7;
            return first.AddDays(offset + 14);
        }

        today = today.Date;
        DateTime thisMonth = ThirdWednesday(today.Year, today.Month);
        bool postedThisMonth = latestPatchLocal is { } p && p.Year == today.Year && p.Month == today.Month;
        if (thisMonth >= today && !postedThisMonth)
        {
            return thisMonth;
        }

        DateTime next = today.AddMonths(1);
        return ThirdWednesday(next.Year, next.Month);
    }
}
