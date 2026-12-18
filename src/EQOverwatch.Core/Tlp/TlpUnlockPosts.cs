using System.Globalization;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Tlp;

/// <summary>
/// Unlock days from the News forum's server posts ("[Teek &amp; Tormax] Welcome to House of Thule!"): the ones kept in the app, and any
/// newer ones the News tab downloads. A post's day is the Pacific day it went up.
/// </summary>
public static partial class TlpUnlockPosts
{
    /// <summary>The unlock days in the kept posts (Pacific day and title).</summary>
    public static IReadOnlyList<TlpCalendarEvent> Known() =>
        KnownPosts.SelectMany(line =>
        {
            int bar = line.IndexOf('|', StringComparison.Ordinal);
            return Parse(line[(bar + 1)..], DateOnly.ParseExact(line[..bar], "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }).ToList();

    /// <summary>The unlock days in posts of the News forum (posted time in UTC).</summary>
    public static IReadOnlyList<TlpCalendarEvent> FromPosts(IEnumerable<(string Title, DateTime PostedUtc)> posts) =>
        posts.Where(p => p.PostedUtc != default).SelectMany(p => Parse(p.Title, TlpServers.Today(p.PostedUtc))).ToList();

    /// <summary>
    /// The unlocks one post title announces: every named server ("[Aradune &amp; Rizlona]", "[Rizlona] &amp; [Aradune]") gets each named
    /// expansion on the day. Titles that name no known server or no expansion give nothing.
    /// </summary>
    public static IReadOnlyList<TlpCalendarEvent> Parse(string title, DateOnly day)
    {
        string t = title.Trim();
        int close = t.LastIndexOf(']');
        if (!t.StartsWith('[') || close < 0)
        {
            return Array.Empty<TlpCalendarEvent>();
        }

        string rest = Norm(t[(close + 1)..]);
        if (!rest.Contains("welcome", StringComparison.Ordinal) && !rest.Contains("unlock", StringComparison.Ordinal))
        {
            return Array.Empty<TlpCalendarEvent>();
        }

        IReadOnlyList<string> names = Maps.ZoneDirectory.ExpansionNames;
        var found = Enumerable.Range(1, names.Count).Where(e => Regex.IsMatch(rest, @"\b" + Regex.Escape(Bare(names[e - 1])) + @"\b")).ToList();
        found = found.Where(e => !found.Any(o => o != e && Bare(names[o - 1]).Contains(Bare(names[e - 1]), StringComparison.Ordinal))).ToList();
        if (found.Count == 0)
        {
            return Array.Empty<TlpCalendarEvent>();
        }

        Match level = LevelRegex().Match(rest);
        int? cap = level.Success ? int.Parse(level.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        var events = new List<TlpCalendarEvent>();
        foreach (string who in ServerSplit().Split(t[..(close + 1)].Replace("[", " ", StringComparison.Ordinal).Replace("]", " ", StringComparison.Ordinal)))
        {
            if (who.Trim() is { Length: > 0 } name && TlpServers.FindBuiltIn(name) is { } server)
            {
                events.AddRange(found.Select(e => new TlpCalendarEvent(server.Key, e, day, cap)));
            }
        }

        return events;
    }

    private static string Norm(string s) => s.ToLowerInvariant().Replace('\u2019', '\'');

    /// <summary>An expansion's name in lower case without a leading "The" ("shadows of luclin").</summary>
    private static string Bare(string name)
    {
        string n = Norm(name);
        return n.StartsWith("the ", StringComparison.Ordinal) ? n[4..] : n;
    }

    [GeneratedRegex(@"\s*(?:&|,|\band\b)\s*|\s{2,}")]
    private static partial Regex ServerSplit();

    [GeneratedRegex(@"\blevel (\d{2,3})\b")]
    private static partial Regex LevelRegex();

    /// <summary>The server posts of News and Announcements (forums.everquest.com), read Dec 17, 2026: Pacific day and title.</summary>
    private static readonly string[] KnownPosts =
    {
        "2026-12-10|[Fangbreaker] Welcome to Prophecy of Ro!",
        "2026-12-03|[Yelinak] Welcome to Torment of Velious!",
        "2026-12-03|[Teek & Tormax] Welcome to House of Thule!",
        "2026-11-19|[Lethar] Welcome to The Buried Sea!",
        "2026-11-05|[Mischief] Welcome to The Outer Brood!",
        "2026-11-05|[Oakwynd] Welcome to The Darkened Sea",
        "2026-10-15|[Fangbreaker] Welcome to Depths of Darkhollow!",
        "2026-10-08|[Teek & Tormax] Welcome to the Underfoot!",
        "2026-10-08|[Yelinak] Welcome to The Burning Lands!",
        "2026-08-13|[Mischief] Welcome to Laurion's Song!",
        "2026-07-23|[Fangbreaker] Welcome to Omens of War & Dragons of Norrath!",
        "2026-07-16|[Yelinak] Welcome to Ring of Scale!",
        "2026-07-16|[Teek & Tormax] Welcome to Seeds of Destruction!",
        "2026-06-18|[Aradune] Welcome to Shattering of Ro",
        "2026-06-18|[Mischief] Welcome to the Night of Shadows",
        "2026-06-18|[Oakwynd] Welcome to Rain of Fear",
        "2026-05-28|[Fangbreaker] Welcome to Gates of Discord",
        "2026-05-21|[Yelinak] Welcome to Empires of Kunark!",
        "2026-04-30|[Fangbreaker] Welcome Lost Dungeons of Norrath!",
        "2026-04-23|[Aradune] Welcome to The Outer Brood!",
        "2026-04-23|[Teek & Tormax] Welcome to Secrets of Faydwer!",
        "2026-03-26|[Mischief] Welcome to Terror of Luclin!",
        "2026-03-26|[Oakwynd] Welcome to Veil of Alaris!",
        "2026-03-26|[Yelinak] Welcome to The Broken Mirror",
        "2026-02-26|[Teek & Tormax] Welcome to The Buried Sea!",
        "2026-02-05|[Fangbreaker] Welcome to Planes of Power!",
        "2026-01-29|[Mischief] Welcome to Claws of Veeshan!",
        "2026-01-29|[Aradune & Rizlona] Welcome to Laurion's Song!",
        "2025-12-04|[Aradune & Rizlona] Welcome to Night of Shadows!",
        "2025-12-04|[Teek & Tormax] Welcome to The Serpent's Spine!",
        "2025-11-06|[Yelinak] Welcome to Call of the Forsaken!",
        "2025-11-06|[Mischief] Welcome to Torment of Velious!",
        "2025-11-06|[Oakwynd] Welcome to Underfoot!",
        "2025-10-09|[Teek & Tormax] Welcome to Prophecy of Ro",
        "2025-09-11|[Aradune & Rizlona] Welcome to Terror of Luclin!",
        "2025-09-11|[Mischief] Welcome to The Burning Lands",
        "2025-08-14|[Yelinak] Welcome to Rain of Fear!",
        "2025-08-14|[Oakwynd] Welcome to Seeds of Destruction!",
        "2025-08-14|[Teek & Tormax] Welcome to Depths of Darkhollow!",
        "2025-07-17|[Aradune & Rizlona] Welcome to Claws of Veeshan!",
        "2025-06-19|[Mischief] Welcome to Ring of Scale!",
        "2025-05-22|[Teek & Tormax] Welcome to Omens of War and Dragons of Norrath!",
        "2025-05-22|[Oakwynd] Welcome to Secrets of Faydwer!",
        "2025-05-22|[Yelinak] Welcome to Veil of Alaris!",
        "2025-04-24|[Aradune & Rizlona] Welcome to Torment of Velious!",
        "2025-04-24|[Mischief] Welcome to Empires of Kunark!",
        "2025-03-27|[Oakwynd] Welcome to The Buried Sea!",
        "2025-03-27|[Teek & Tormax] Welcome to Gates of Discord!",
        "2025-02-27|[Yelinak] Welcome to House of Thule!",
        "2025-02-27|[Mischief] Welcome to The Broken Mirror!",
        "2025-02-27|[Aradune & Rizlona] Welcome to The Burning Lands!",
        "2025-02-27|[Teek & Tormax] Welcome to Lost Dungeons of Norrath!",
        "2025-01-02|[Yelinak] Welcome to the Underfoot!",
        "2025-01-02|[Oakwynd] Welcome to The Serpent's Spine!",
        "2024-12-05|[Aradune & Rizlona] Welcome to Ring of Scale",
        "2024-12-05|[Mischief] Welcome to The Darkened Sea",
        "2024-12-05|[Teek & Tormax] Welcome to The Planes of Power & The Legacy of Ykesha",
        "2024-11-21|[Vaniki] Welcome to Laurion's Song",
        "2024-11-14|[Mangler] Welcome to Laurion's Song!",
        "2024-11-07|[Oakwynd] Welcome to Prophecy of Ro!",
        "2024-10-10|[Teek & Tormax] Welcome to The Shadows of Luclin",
        "2024-10-10|[Aradune & Rizlona] Welcome to the Empires of Kunark",
        "2024-10-10|[Yelinak] Welcome to Seeds of Destruction",
        "2024-10-10|[Mischief] Welcome to Call of the Forsaken!",
        "2024-08-15|[Teek & Tormax] Welcome to The Scars of Velious!",
        "2024-08-15|[Aradune & Rizlona] Welcome to the Broken Mirror!",
        "2024-07-18|[Yelinak] Welcome to the Secrets of Faydwer!",
        "2024-07-18|[Mischief] Welcome to the Rain of Fear!",
        "2024-06-27|[Mangler] Welcome to Terror of Luclin!",
        "2024-06-20|[Oakwynd] Welcome to Omens of War & Dragons of Norrath!",
        "2024-06-06|[Vaniki] Welcome to Torment of Velious and Claws of Veeshan!",
        "2024-05-23|[Yelinak] Welcome to The Buried Sea!",
        "2024-05-23|[Rizlona] & [Aradune] Welcome to The Darkened Sea!",
        "2024-05-02|[Mangler] Welcome to Claws of Veeshan!",
        "2024-04-25|[Oakwynd] Welcome to Gates of Discord!",
        "2024-04-25|[Mischief & Thornblade] Welcome to Veil of Alaris!",
        "2024-03-28|[Oakwynd] Welcome to Lost Dungeons of Norrath",
        "2024-03-28|[Aradune] & [Rizlona] WElcome to Call of the Forsaken!",
        "2024-03-14|[Vaniki] Welcome to Ring of Scale & The Burning Lands",
        "2024-02-29|[Yelinak] Welcome to The Serpent's Spine!",
        "2024-02-08|[Mangler] Welcome to Torment of Velious",
        "2024-02-01|[Mischief] & [Thornblade] Welcome to House of Thule!",
        "2023-12-07|[Mischief & Thornblade] Welcome to Underfoot!",
        "2023-11-09|[Yelinak] Welcome to Depths of Darkhollow!",
        "2023-11-09|[Oakwynd] Welcome to Shadows of Luclin!",
        "2023-10-12|[Aradune] & [Rizlona] Welcome to Veil of Alaris!",
        "2023-09-28|[Vaniki] Welcome to Rain of Fear and Call of the Forsaken!",
        "2023-09-21|[Mangler] Welcome to Ring of Scale!",
        "2023-09-14|[Thornblade and Mischief] Welcome to Seeds of Destruction!",
        "2023-09-14|[Yelinak] Welcome to Dragons of Norrath!",
        "2023-08-03|[Vaniki] Welcome to Veil of Alaris!",
        "2023-07-27|[Mangler] Welcome to Empires of Kunark!",
        "2023-07-20|[Aradune & Rizlona] Welcome to the House of Thule!",
        "2023-07-20|[Oakwynd] Welcome to Ruins of Kunark!",
        "2023-07-17|[Ragefire] Welcome to Empires of Kunark!",
        "2023-06-22|[Mischief & Thornblade] Welcome to the Secrets of Faydwer!",
        "2023-06-22|[Yelinak] Welcome to Omens of War!",
        "2023-06-08|[Vaniki] Welcome to House of Thule and Level 80!",
        "2023-05-25|[Aradune and Rizlona] Welcome to Underfoot!",
        "2023-04-27|[Coirnav] Welcome to Claws of Veeshan!",
        "2023-04-27|[Mischief and Thornblade] Welcome to The Buried Sea!",
        "2023-04-27|[Yelinak] Welcome to Gates of Discord!",
        "2023-03-30|[Yelinak] Welcome to Lost Dungeons of Norrath!",
        "2023-03-16|[Vaniki] Welcome to Seeds of Destruction and Underfoot!",
        "2023-03-09|[Coirnav] Welcome to Torment of Velious!",
        "2023-03-09|[Mangler] Welcome to The Darkened Sea!",
        "2023-03-02|[Aradune and Rizlona] Welcome to Seeds of Destruction!",
        "2023-02-27|[Ragefire] The Broken Mirror is unlocked!",
        "2023-02-02|[Mischief] and [Thornblade] Welcome to the Serpent's Spine!",
        "2023-01-19|[Vaniki] Welcome to Secrets of Faydwer!",
        "2022-12-08|[Mischief and Thornblade] Welcome to Prophecy of Ro!",
        "2022-12-08|[Aradune and Rizlona] Welcome to Secrets of Faydwer!",
        "2022-11-10|[Yelinak] Welcome to The Shadows of Luclin!",
        "2022-10-27|[Vaniki] Welcome to The Serpent's Spine and The Buried Sea!",
        "2022-10-20|[Mangler] Welcome to Rain of Fear!",
        "2022-10-20|[Coirnav] Welcome to Ring of Scale",
        "2022-10-13|[Mischief and Thornblade] Welcome to Depths of Darkhollow!",
        "2022-10-13|[Aradune and Rizlona] Welcome to The Buried Sea!",
        "2022-08-24|[Coirnav] Empires of Kunark unlocked!",
        "2022-07-27|[Mangler] Welcome to Veil of Alaris!",
        "2022-06-20|[Ragefire] Welcome to Call of the Forsaken!",
        "2022-06-01|[Aradune and Rizlona] Welcome to Prophecy of Ro",
        "2022-06-01|[Mischief and Thornblade] Welcome to Omens of War!",
        "2022-05-04|[Mangler] Welcome to House of Thule!",
        "2022-04-06|[Coirnav] Welcome to The Darkened Sea!",
        "2022-03-30|[Aradune and Rizlona] Welcome to Depths of Darkhollow!",
        "2022-03-30|[Mischief and Thornblade] Welcome to Gates of Discord!",
        "2022-03-09|[Mangler] Welcome to Underfoot!",
        "2022-03-02|[Mischief and Thornblade] Welcome to Lost Dungeons of Norrath!",
        "2022-02-09|[Coirnav] Welcome to Call of the Forsaken!",
        "2022-02-02|[Aradune and Rizlona] Welcome to Dragons of Norrath!",
        "2022-01-31|[Ragefire] Welcome to Rain of Fear!",
        "2021-12-15|[Mangler] Welcome to Seeds of Destruction!",
        "2021-12-08|[Mischief and Thornblade] Welcome to Planes of Power and Legacy of Ykesha!",
        "2021-12-01|[Miragul] Welcome to Claws of Veeshan!",
        "2021-11-17|[Coirnav] Welcome to Rain of Fear!",
        "2021-11-10|[Aradune and Rizlona] Welcome to Omens of War!",
        "2021-10-13|[Mischief and Thornblade] Welcome to Shadows of Luclin!",
        "2021-09-22|[Mangler] Welcome to Secrets of Faydwer!",
        "2021-09-15|[Aradune and Rizlona] Welcome to Gates of Discord!",
        "2021-09-08|[Miragul] Welcome to Torment of Velious",
        "2021-08-18|[Mischief and Thornblade] Welcome to The Scars of Velious!",
        "2021-07-21|[Aradune and Rizlona] Lost Dungeons of Norrath Unlocked",
    };
}
