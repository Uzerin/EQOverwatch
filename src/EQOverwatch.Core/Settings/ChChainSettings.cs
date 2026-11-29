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
        LateThresholdSeconds = double.IsFinite(LateThresholdSeconds)
            ? Math.Clamp(LateThresholdSeconds, MinLateThresholdSeconds, MaxLateThresholdSeconds)
            : DefaultLateThresholdSeconds,
    };
}
