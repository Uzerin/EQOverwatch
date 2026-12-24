using System.Globalization;

namespace EQOverwatch.Core.Parsing;

/// <summary>What /consider says about a mob besides its level.</summary>
[Flags]
public enum MobTraits
{
    None = 0,

    /// <summary>"a rare creature".</summary>
    Rare = 1,

    /// <summary>It would take considerable effort, a large force or an army to defeat.</summary>
    Raid = 2,

    /// <summary>It looks relatively weak.</summary>
    Weak = 4,
}

/// <summary>
/// Reads the result of <c>/consider</c> on a server that adds the target's level, such as
/// <c>A Praetorian Pius scowls at you, ready to attack -- looks like he would wipe the floor with you! (Lvl: 62)</c>.
/// The name is the text before the consider phrase, which depends on how the mob feels about you.
/// </summary>
public static class ConLineParser
{
    private const string LevelMarker = "(Lvl: ";
    private const string RareMark = " - a rare creature -";

    // The standard consider phrases, in the order they appear in the game (ally down to "ready to attack").
    private static readonly string[] Phrases =
    {
        " regards you as an ally",
        " looks upon you warmly",
        " kindly considers you",
        " judges you amiably",
        " regards you indifferently",
        " looks your way apprehensively",
        " glowers at you dubiously",
        " glares at you threateningly",
        " scowls at you",
    };

    /// <summary>
    /// True for a consider line that carries a level. <paramref name="mob"/> is the name with a leading "A ", "An " or "The "
    /// lowercased, the way fights are named; <paramref name="level"/> is the number after "Lvl:".
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> message, out string mob, out int level) => TryParse(message, out mob, out level, out _);

    /// <summary>The same; <paramref name="rare"/> is true for "Embra - a rare creature - scowls at you ..." (the name is just "Embra").</summary>
    public static bool TryParse(ReadOnlySpan<char> message, out string mob, out int level, out bool rare)
    {
        rare = false;
        mob = string.Empty;
        level = 0;

        // Cheap checks first: this runs on every line that is not a combat event.
        if (message.Length < 20 || message[^1] != ')')
        {
            return false;
        }

        int marker = message.LastIndexOf(LevelMarker.AsSpan(), StringComparison.Ordinal);
        if (marker <= 0)
        {
            return false;
        }

        // The level may be followed by tags such as " (Encounter Lock: Stackprime)".
        ReadOnlySpan<char> afterMarker = message[(marker + LevelMarker.Length)..];
        int close = afterMarker.IndexOf(')');
        ReadOnlySpan<char> tags = afterMarker[(close + 1)..].Trim();
        if (close <= 0 || (tags.Length > 0 && (tags[0] != '(' || tags[^1] != ')')))
        {
            return false;
        }

        ReadOnlySpan<char> number = afterMarker[..close];
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out level) || level <= 0 || level > 255)
        {
            level = 0;
            return false;
        }

        if (message[..marker].IndexOf(" -- ".AsSpan(), StringComparison.Ordinal) < 0)
        {
            level = 0;
            return false;
        }

        int cut = -1;
        foreach (string phrase in Phrases)
        {
            int at = message.IndexOf(phrase.AsSpan(), StringComparison.Ordinal);
            if (at > 0 && (cut < 0 || at < cut))
            {
                cut = at;
            }
        }

        if (cut <= 0)
        {
            level = 0;
            return false;
        }

        string name = WithoutRareMark(message[..cut].ToString(), out rare);
        if (name.Length == 0 || name.Equals("You", StringComparison.OrdinalIgnoreCase))
        {
            level = 0;
            return false;
        }

        mob = LowerArticle(name);
        return true;
    }

    /// <summary>"Embra - a rare creature -" becomes "Embra"; other names are only trimmed.</summary>
    public static string WithoutRareMark(string name, out bool rare)
    {
        name = name.Trim();
        rare = name.EndsWith(RareMark, StringComparison.OrdinalIgnoreCase);
        return rare ? name[..^RareMark.Length].TrimEnd() : name;
    }

    /// <summary>
    /// The line right after a /consider that says how strong the mob is for its level: <see cref="MobTraits.Weak"/> ("This creature
    /// looks relatively weak."), <see cref="MobTraits.Raid"/> ("This creature would take an army to defeat!", also a small army, a large
    /// force or considerable effort), or <see cref="MobTraits.None"/> for any other line.
    /// </summary>
    public static MobTraits Strength(ReadOnlySpan<char> message)
    {
        if (!message.StartsWith("This creature ", StringComparison.Ordinal))
        {
            return MobTraits.None;
        }

        if (message.SequenceEqual("This creature looks relatively weak."))
        {
            return MobTraits.Weak;
        }

        return message.StartsWith("This creature would take ", StringComparison.Ordinal) && message.EndsWith(" to defeat!", StringComparison.Ordinal)
            ? MobTraits.Raid : MobTraits.None;
    }

    /// <summary>"A Praetorian Pius" becomes "a Praetorian Pius"; names without a leading article are unchanged.</summary>
    public static string LowerArticle(string name)
    {
        foreach (string article in new[] { "A ", "An ", "The " })
        {
            if (name.StartsWith(article, StringComparison.Ordinal))
            {
                return char.ToLowerInvariant(name[0]) + name[1..];
            }
        }

        return name;
    }
}
