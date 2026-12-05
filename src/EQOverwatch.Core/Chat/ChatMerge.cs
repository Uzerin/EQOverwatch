namespace EQOverwatch.Core.Chat;

/// <summary>One chat message, once, with every one of your characters whose log saw it.</summary>
public sealed record MergedChatLine(ChatLine Line, IReadOnlyList<string> SeenBy, bool IsYou)
{
    /// <summary>"Stackprime", "Stackprime, Ream" or "Stackprime, Ream +4".</summary>
    public string SeenText => SeenBy.Count <= 2 ? string.Join(", ", SeenBy) : $"{SeenBy[0]}, {SeenBy[1]} +{SeenBy.Count - 2}";
}

/// <summary>
/// Several characters logged in at once each log the same group, raid, guild or channel line. This keeps one row per message: same channel,
/// speaker and text within <see cref="Window"/>. Tells stay one per character (each went to that character).
/// </summary>
public static class ChatMerge
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    /// <summary>The lines newest first, merged.</summary>
    public static IReadOnlyList<MergedChatLine> NewestFirst(IReadOnlyList<ChatLine> all)
    {
        var rows = new List<(ChatLine Line, List<string> Seen, bool You)>();
        var open = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = all.Count - 1; i >= 0; i--)
        {
            ChatLine line = all[i];
            if (line.Channel == ChatChannel.Tell)
            {
                rows.Add((line, new List<string> { line.Character }, line.IsYou));
                continue;
            }

            string key = string.Join('\u0001', (int)line.Channel, ChannelKey(line), line.Speaker.ToLowerInvariant(), line.Text);
            if (open.TryGetValue(key, out int at) && (rows[at].Line.Utc - line.Utc).Duration() <= Window)
            {
                (ChatLine first, List<string> seen, bool you) = rows[at];
                if (!seen.Contains(line.Character, StringComparer.OrdinalIgnoreCase))
                {
                    seen.Add(line.Character);
                }

                rows[at] = (first, seen, you || line.IsYou);
                continue;
            }

            open[key] = rows.Count;
            rows.Add((line, new List<string> { line.Character }, line.IsYou));
        }

        return rows.Select(r => new MergedChatLine(r.Line, r.Seen, r.You)).ToList();
    }

    /// <summary>A joined channel's name without the number each character has it under ("General:1" and "General:3" match).</summary>
    private static string ChannelKey(ChatLine line)
    {
        string name = line.ChannelName;
        int colon = name.IndexOf(':');
        return (colon >= 0 ? name[..colon] : name).ToLowerInvariant();
    }
}
