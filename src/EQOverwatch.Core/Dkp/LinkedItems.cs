namespace EQOverwatch.Core.Dkp;

/// <summary>
/// The items someone linked in chat. The game logs linked items as their plain names with only a space between them, so they are told apart by
/// the names Overwatch knows. Names it doesn't know stay together for the raid leader to split. Link All in the loot window puts " | " between the
/// names, four to a line: "Blackout | Ring of Testing | ".
/// </summary>
public static class LinkedItems
{
    private const int LongestName = 14; // words
    private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal) { "of", "the", "and", "in", "to", "for", "from", "a", "an", "with", "by", "on", "or", "at", "de", "la" };

    private static readonly HashSet<string> Calls = new(StringComparer.OrdinalIgnoreCase) { "Coth", "Rez", "Res", "Ress", "Heal", "Evac", "Invite", "Inv", "Assist", "Tank", "Buff", "Port", "Inc", "Incoming" };

    /// <summary>
    /// The items of a chat line in order, each once with how often it was linked; empty when the line is ordinary chat ("Coth to Ream" isn't an
    /// item: <paramref name="isPlayer"/> knows the guild's names, and neither is "HZ The City of Guk": <paramref name="isZone"/> knows the zones).
    /// </summary>
    public static IReadOnlyList<(string Name, int Copies)> Read(string text, IReadOnlySet<string> known, Func<string, bool>? isPlayer = null, Func<string, bool>? isZone = null)
    {
        if (IsLinkAll(text))
        {
            string[] names = text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Damage reports have dividers too: "1. Testraider = 12.3K@45 in 60s | 2. ...".
            bool items = names.Length > 0 && !names.Any(n => n.Contains('=') || n.Contains('@'))
                && (names.Any(known.Contains) || names.All(n => char.IsUpper(n[0]) && n[^1] is not ('.' or '!' or '?' or ',') && isPlayer?.Invoke(n) != true));
            return items ? names.GroupBy(n => n, StringComparer.Ordinal).Select(g => (g.Key, g.Count())).ToList() : Array.Empty<(string, int)>();
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 120 || words[0].Equals("HZ", StringComparison.OrdinalIgnoreCase)) // "HZ South Karana": the hot zone
        {
            return Array.Empty<(string, int)>();
        }

        // The fewest words without an item, then the fewest items: "Cloak of Flames" is one item even when "Flames" is one too.
        var best = new (int Unknown, int Items, int From)[words.Length + 1];
        for (int end = 1; end <= words.Length; end++)
        {
            best[end] = (best[end - 1].Unknown + 1, best[end - 1].Items, -1);
            for (int from = Math.Max(0, end - LongestName); from < end; from++)
            {
                (int unknown, int items) = (best[from].Unknown, best[from].Items + 1);
                if ((unknown < best[end].Unknown || (unknown == best[end].Unknown && items < best[end].Items)) && known.Contains(string.Join(' ', words, from, end - from)))
                {
                    best[end] = (unknown, items, from);
                }
            }
        }

        var found = new List<string>();
        int rest = words.Length;
        for (int end = words.Length; end > 0;)
        {
            if (best[end].From < 0)
            {
                end--;
                continue;
            }

            if (rest > end)
            {
                found.Add(string.Join(' ', words, end, rest - end));
            }

            found.Add(string.Join(' ', words, best[end].From, end - best[end].From));
            rest = end = best[end].From;
        }

        if (rest > 0)
        {
            found.Add(string.Join(' ', words, 0, rest));
        }

        found.Reverse();
        bool any = found.Any(known.Contains); // next to a known item, a zone's name is part of another item's
        return found.All(n => known.Contains(n) || (LooksLikeItem(n) && (any || isZone is null || !NamesZone(n, isZone)) && !n.Split(' ').Any(w => Calls.Contains(w) || isPlayer?.Invoke(w) == true)))
            ? found.GroupBy(n => n, StringComparer.Ordinal).Select(g => (g.Key, g.Count())).ToList()
            : Array.Empty<(string, int)>();
    }

    /// <summary>A zone's name of two words or more anywhere, or a shorter one at the end.</summary>
    private static bool NamesZone(string text, Func<string, bool> isZone)
    {
        string[] words = text.Split(' ');
        for (int from = 0; from < words.Length; from++)
        {
            for (int end = from + 1; end <= words.Length; end++)
            {
                if ((end - from > 1 || end == words.Length) && isZone(string.Join(' ', words, from, end - from)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether a line has the dividers of Link All.</summary>
    public static bool IsLinkAll(string text) => text.Contains(" | ", StringComparison.Ordinal) || text.EndsWith(" |", StringComparison.Ordinal);

    /// <summary>Two words or more, written like a name: "White Dragon Helm", not "pull now" or "Inc!".</summary>
    private static bool LooksLikeItem(string name)
    {
        string[] words = name.Split(' ');
        return words.Length >= 2 && !SmallWords.Contains(words[0]) && !SmallWords.Contains(words[^1])
            && words.All(w => SmallWords.Contains(w) || (char.IsUpper(w[0]) && w[^1] != ',') || (w[0] == '(' && w.Length > 1))
            && words.Count(w => w.Length > 1 && w.All(c => !char.IsLower(c))) * 2 < words.Length
            && name[^1] is not ('.' or '!' or '?' or ',' or ':');
    }

    /// <summary>Every way to cut a name in two, for names that ran together.</summary>
    public static IReadOnlyList<(string First, string Second)> Splits(string name)
    {
        string[] words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Enumerable.Range(1, Math.Max(0, words.Length - 1))
            .Where(i => !SmallWords.Contains(words[i]) && !SmallWords.Contains(words[i - 1]))
            .Select(i => (string.Join(' ', words, 0, i), string.Join(' ', words, i, words.Length - i))).ToList();
    }
}
