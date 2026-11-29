using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.Settings;

/// <summary>How the Complete Heal chain is announced and cued in raid chat.</summary>
public sealed class ChChainSettings
{
    /// <summary>The token in <see cref="PositionTagFormat"/> that stands for the cleric's position number.</summary>
    public const string PositionToken = "{N}";

    /// <summary>The token that stands for the cleric's position as a letter: A for the first, B for the second, …</summary>
    public const string LetterToken = "{L}";

    public const string DefaultPositionTagFormat = "{N}-{N}-{N}";
    public const string DefaultCueKeyword = "CAST NOW";
    public const int DefaultTotalClerics = 4;
    public const double DefaultLateThresholdSeconds = 1.0;
    public const double MinLateThresholdSeconds = 0.1;
    public const double MaxLateThresholdSeconds = 9.0;
    public const int MinTotalClerics = 1;
    public const int MaxTotalClerics = WatchedLogConfig.MaxChChainPosition;

    /// <summary>Raid-say prefix, e.g. "{N}-{N}-{N}" gives "3-3-3". Every {N} is the same number.</summary>
    public string PositionTagFormat { get; set; } = DefaultPositionTagFormat;

    /// <summary>The words that follow a position tag when a cleric is told to cast, e.g. "CAST NOW".</summary>
    public string CueKeyword { get; set; } = DefaultCueKeyword;

    /// <summary>The built-in chat channels a call can come in, with their labels.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> BuiltInChannels = new[]
    {
        ("raid", "Raid"), ("group", "Group"), ("guild", "Guild"), ("auction", "Auction"), ("ooc", "OOC"), ("shout", "Shout"), ("say", "Say"),
    };

    /// <summary>
    /// The chat channels calls are listened for in: built-in keys (raid, group, guild, auction, ooc, shout, say) and joined channels by
    /// name (lower case). Raid to start.
    /// </summary>
    public List<string> Channels { get; set; } = new() { "raid" };

    /// <summary>Chat channels the characters were seen in (from "Channels: 1=general, …" lines), for the settings' list.</summary>
    public List<string> KnownChannels { get; set; } = new();

    /// <summary>A channel's name as the log writes it in "Channels:" lines without the server's number ("general9" → "general").</summary>
    public static string ChannelKey(string name) => name.Trim().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').ToLowerInvariant();

    /// <summary>The joined channels named in a "Channels: 1=NewPlayers9(233), 2=general9(295)" line.</summary>
    public static IReadOnlyList<string> ChannelsInListLine(string message)
    {
        if (!message.StartsWith("Channels: ", StringComparison.Ordinal))
        {
            return Array.Empty<string>();
        }

        var names = new List<string>();
        foreach (string part in message["Channels: ".Length..].Split(','))
        {
            int eq = part.IndexOf('=');
            if (eq < 0)
            {
                continue;
            }

            string name = part[(eq + 1)..];
            int paren = name.IndexOf('(');
            if (paren >= 0)
            {
                name = name[..paren];
            }

            name = ChannelKey(name);
            if (name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>How many clerics are in the chain (1-12). Used to validate positions.</summary>
    public int TotalClerics { get; set; } = DefaultTotalClerics;

    /// <summary>How long after a cue the assigned cleric may take to start casting before the alarm sounds.</summary>
    public double LateThresholdSeconds { get; set; } = DefaultLateThresholdSeconds;

    public ChChainSettings Clone() => (ChChainSettings)MemberwiseClone();

    /// <summary>True when the format has at least one {N} and nothing that would make a chat line unmatchable (line breaks).</summary>
    public static bool IsValidTagFormat(string? format) =>
        !string.IsNullOrWhiteSpace(format)
        && (format.Contains(PositionToken, StringComparison.Ordinal) ^ format.Contains(LetterToken, StringComparison.Ordinal))
        && format.IndexOfAny(new[] { '\r', '\n', '\'' }) < 0;

    /// <summary>True when positions are called with letters (A, B, C …) rather than numbers.</summary>
    public static bool UsesLetters(string format) => format.Contains(LetterToken, StringComparison.Ordinal);

    /// <summary>The call for <paramref name="position"/>: "3-3-3" or "CCC".</summary>
    public static string TagFor(string format, int position) => UsesLetters(format)
        ? format.Replace(LetterToken, Letter(position), StringComparison.Ordinal)
        : format.Replace(PositionToken, position.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>A for 1, B for 2, … Z for 26.</summary>
    public static string Letter(int position) => ((char)('A' + Math.Clamp(position, 1, 26) - 1)).ToString();

    /// <summary>
    /// The format from how the first cleric is called, as said in raid: "1-1-1" gives {N}-{N}-{N}, "AAA" gives {L}{L}{L}, "CH 1" gives
    /// "CH {N}". Null when the call has no 1 and no lone A.
    /// </summary>
    public static string? FormatFromFirstCall(string? call)
    {
        string text = (call ?? string.Empty).Trim();
        if (text.Length == 0 || text.IndexOfAny(new[] { '\r', '\n', '\'', '{', '}' }) >= 0)
        {
            return null;
        }

        if (text.Contains('1'))
        {
            return text.Replace("1", PositionToken, StringComparison.Ordinal);
        }

        // letters: the A's that stand alone or repeat ("AAA", "A-A-A", "CH A"); a word like "CAST" has no lone A
        var sb = new System.Text.StringBuilder();
        bool any = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool isA = c is 'A' or 'a';
            bool prevLetter = i > 0 && char.IsLetter(text[i - 1]) && text[i - 1] is not ('A' or 'a');
            bool nextLetter = i + 1 < text.Length && char.IsLetter(text[i + 1]) && text[i + 1] is not ('A' or 'a');
            if (isA && !prevLetter && !nextLetter)
            {
                sb.Append(LetterToken);
                any = true;
            }
            else
            {
                sb.Append(c);
            }
        }

        return any ? sb.ToString() : null;
    }

    /// <summary>How the first cleric is called with <paramref name="format"/>: "1-1-1" or "AAA".</summary>
    public static string FirstCall(string format) => TagFor(format, 1);

    /// <summary>A copy with every value forced into its valid range (bad formats and blank cues fall back to the defaults).</summary>
    public ChChainSettings Sanitized() => new()
    {
        PositionTagFormat = IsValidTagFormat(PositionTagFormat) ? PositionTagFormat.Trim() : DefaultPositionTagFormat,
        CueKeyword = string.IsNullOrWhiteSpace(CueKeyword) || CueKeyword.Contains('\'') ? DefaultCueKeyword : CueKeyword.Trim(),
        TotalClerics = Math.Clamp(TotalClerics, MinTotalClerics, MaxTotalClerics),
        Channels = (Channels ?? new List<string>()).Select(c => c.Trim().ToLowerInvariant()).Where(c => c.Length > 0)
            .Distinct().DefaultIfEmpty("raid").ToList(),
        KnownChannels = (KnownChannels ?? new List<string>()).Select(ChannelKey).Where(c => c.Length > 0).Distinct().Order().ToList(),
        LateThresholdSeconds = double.IsFinite(LateThresholdSeconds)
            ? Math.Clamp(LateThresholdSeconds, MinLateThresholdSeconds, MaxLateThresholdSeconds)
            : DefaultLateThresholdSeconds,
    };
}
