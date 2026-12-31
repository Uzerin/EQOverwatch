using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Roster;

public enum RosterObservationKind
{
    /// <summary>A /who line: a player, usually with a class.</summary>
    Player,

    /// <summary>A pet's answer to /pet leader.</summary>
    Pet,
}

/// <param name="Name">The player (for <see cref="RosterObservationKind.Player"/>) or the pet.</param>
/// <param name="Class">The class name, or empty when the line did not carry one.</param>
/// <param name="Owner">The pet's owner (pets only).</param>
/// <param name="Level">The player's level from a /who line, or 0 when the line did not show one.</param>
public readonly record struct RosterObservation(RosterObservationKind Kind, string Name, string Class, string Owner, int Level = 0);

/// <summary>
/// Recognises the two log lines that tell the app who is a real player and which pet belongs to whom:
/// <list type="bullet">
/// <item><description>/who: <c>[65 Archmage (Magician)] Oodles (Gnome) &lt;Guild&gt; ZONE: nro</c> or <c>[ANONYMOUS] Oodles</c>.</description></item>
/// <item><description>/pet leader: <c>Gabnik says, 'My leader is Oodles.'</c></description></item>
/// </list>
/// Cheap ordinal checks run first, so ordinary chat and combat lines never reach a regex.
/// </summary>
public static partial class RosterLineParser
{
    public static bool TryParse(ReadOnlySpan<char> message, out RosterObservation observation)
    {
        observation = default;
        if (message.Length < 12)
        {
            return false;
        }

        if (message[0] == '[')
        {
            if (message.IndexOf("] ", StringComparison.Ordinal) < 0
                || !(char.IsDigit(message[1]) || message[1..].StartsWith("ANON", StringComparison.Ordinal)))
            {
                return false;
            }

            Match who = WhoRegex().Match(message.ToString());
            if (!who.Success)
            {
                return false;
            }

            string name = who.Groups["name"].Value;
            if (!Services.PlayerNameHeuristic.CouldBePlayer(name))
            {
                return false;
            }

            int level = who.Groups["level"].Success
                && int.TryParse(who.Groups["level"].ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed)
                ? parsed
                : 0;
            observation = new RosterObservation(RosterObservationKind.Player, name, ClassOf(who.Groups["detail"].Value), string.Empty, level);
            return true;
        }

        if (message[^1] == '\'' && (message.IndexOf("My leader is ", StringComparison.Ordinal) > 0
                                    || message.IndexOf("I belong to ", StringComparison.Ordinal) > 0))
        {
            Match pet = PetLeaderRegex().Match(message.ToString());
            if (!pet.Success)
            {
                return false;
            }

            string owner = pet.Groups["owner"].Value;
            string petName = pet.Groups["pet"].Value.Trim();
            if (petName.Length == 0 || string.Equals(petName, owner, StringComparison.Ordinal)
                || !Services.PlayerNameHeuristic.CouldBePlayer(owner))
            {
                return false;
            }

            observation = new RosterObservation(RosterObservationKind.Pet, petName, string.Empty, owner);
            return true;
        }

        return false;
    }

    /// <summary>"You have gained a level! Welcome to level 126!" (the log owner levelled up).</summary>
    public static bool TryParseLevelUp(ReadOnlySpan<char> message, out int level) =>
        TryParseLevels(message, "You have gained ", "! Welcome to level ", out _, out level);

    /// <summary>"You LOST a level! You are now level 55!" (after a death) or "You LOST 41 levels! You are now level 40!" (at the Priest of
    /// Discord).</summary>
    public static bool TryParseLevelLoss(ReadOnlySpan<char> message, out int level) => TryParseLevelLoss(message, out _, out level);

    /// <param name="lost">How many levels were lost.</param>
    public static bool TryParseLevelLoss(ReadOnlySpan<char> message, out int lost, out int level) =>
        TryParseLevels(message, "You LOST ", "! You are now level ", out lost, out level);

    /// <summary>"[start]a level[middle]55!" or "[start]41 levels[middle]40!".</summary>
    private static bool TryParseLevels(ReadOnlySpan<char> message, string start, string middle, out int count, out int level)
    {
        count = level = 0;
        if (message.Length < start.Length + middle.Length || message[^1] != '!' || !message.StartsWith(start, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> rest = message[start.Length..^1];
        int at = rest.IndexOf(middle, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
        ReadOnlySpan<char> howMany = rest[..at];
        count = howMany.SequenceEqual("a level") ? 1
            : howMany.EndsWith(" levels", StringComparison.Ordinal) && int.TryParse(howMany[..^7], System.Globalization.NumberStyles.None, invariant, out int several) ? several : 0;
        return count > 0 && int.TryParse(rest[(at + middle.Length)..], System.Globalization.NumberStyles.None, invariant, out level)
            && level is >= 1 and <= PlayerRoster.MaxLevel;
    }

    /// <summary>"Archmage (Magician)" gives Magician; a bare "Warrior" gives Warrior; a title alone gives nothing.</summary>
    private static string ClassOf(string detail)
    {
        detail = detail.Trim();
        if (detail.Length == 0)
        {
            return string.Empty;
        }

        int open = detail.LastIndexOf('(');
        int close = detail.LastIndexOf(')');
        string candidate = open >= 0 && close > open ? detail[(open + 1)..close] : detail;
        return EqClass.TryNormalize(candidate, out string className) ? className : string.Empty;
    }

    [GeneratedRegex(
        @"^\[(?:(?<level>\d{1,3})(?: (?<detail>[^\]]*))?|ANON(?:YMOUS)?)\] (?<name>[A-Za-z]{3,15})(?=[ (<]|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex WhoRegex();

    [GeneratedRegex(
        @"^(?<pet>[^\s'][^']{0,38}?) says,? '(?:My leader is|I belong to) (?<owner>[A-Za-z]{3,15})\.?'$",
        RegexOptions.CultureInvariant)]
    private static partial Regex PetLeaderRegex();
}
