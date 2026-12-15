namespace EQOverwatch.Core.Parsing;

/// <summary>How a taunt went.</summary>
public enum TauntOutcome
{
    None,
    Full,
    Partial,
    Failed,
}

/// <summary>
/// Reads the log's taunt results:
/// <c>Tank has captured a shard spider's attention!</c> / <c>You capture a shard spider's attention!</c> (full),
/// <c>Tank was partially successful in capturing a shard spider's attention.</c> (partial),
/// <c>Tank failed to taunt a shard spider.</c> / <c>You have failed to taunt a shard spider.</c> /
/// <c>You have failed to capture a shard spider's attention.</c> (failed). Pets taunt too (<c>Tank`s warder failed to taunt ...</c>).
/// </summary>
public static class TauntLineParser
{
    private const string Captured = " has captured ";
    private const string Partially = " was partially successful in capturing ";
    private const string FailedTaunt = " failed to taunt ";
    private const string YouCapture = "You capture ";
    private const string YouFailedTaunt = "You have failed to taunt ";
    private const string YouFailedCapture = "You have failed to capture ";
    private const string Attention = "'s attention";

    /// <summary>
    /// True for a taunt result. <paramref name="taunter"/> is "You" for the log's own character; <paramref name="mob"/> is the target as the
    /// line names it, with a leading "A ", "An " or "The " lowercased the way fights are named.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> message, out string taunter, out string mob, out TauntOutcome outcome)
    {
        taunter = string.Empty;
        mob = string.Empty;
        outcome = TauntOutcome.None;
        if (message.Length < 20)
        {
            return false;
        }

        char last = message[^1];
        if (last != '!' && last != '.')
        {
            return false;
        }

        ReadOnlySpan<char> body = message[..^1];
        if (message.StartsWith("You ", StringComparison.Ordinal))
        {
            if (last == '!' && body.StartsWith(YouCapture, StringComparison.Ordinal) && FullTarget(body[YouCapture.Length..]) is { } yours)
            {
                return Set("You", yours, TauntOutcome.Full, out taunter, out mob, out outcome);
            }

            if (last == '.' && body.StartsWith(YouFailedTaunt, StringComparison.Ordinal))
            {
                return Set("You", body[YouFailedTaunt.Length..], TauntOutcome.Failed, out taunter, out mob, out outcome);
            }

            if (last == '.' && body.StartsWith(YouFailedCapture, StringComparison.Ordinal) && body.EndsWith(Attention, StringComparison.Ordinal))
            {
                return Set("You", body[YouFailedCapture.Length..^Attention.Length], TauntOutcome.Failed, out taunter, out mob, out outcome);
            }

            return false;
        }

        int at;
        if (last == '!' && (at = body.IndexOf(Captured, StringComparison.Ordinal)) > 0 && FullTarget(body[(at + Captured.Length)..]) is { } theirs)
        {
            return Set(body[..at], theirs, TauntOutcome.Full, out taunter, out mob, out outcome);
        }

        if (last == '.' && (at = body.IndexOf(Partially, StringComparison.Ordinal)) > 0 && body.EndsWith(Attention, StringComparison.Ordinal))
        {
            return Set(body[..at], body[(at + Partially.Length)..^Attention.Length], TauntOutcome.Partial, out taunter, out mob, out outcome);
        }

        if (last == '.' && (at = body.IndexOf(FailedTaunt, StringComparison.Ordinal)) > 0)
        {
            return Set(body[..at], body[(at + FailedTaunt.Length)..], TauntOutcome.Failed, out taunter, out mob, out outcome);
        }

        return false;
    }

    /// <summary>
    /// The target of a full taunt: "a shard spider's attention" or, for an unusually good one, "a shard spider's attention with an
    /// unparalleled approach" / "... with your unparalleled reproach".
    /// </summary>
    private static string? FullTarget(ReadOnlySpan<char> rest)
    {
        if (rest.EndsWith(Attention, StringComparison.Ordinal))
        {
            return rest[..^Attention.Length].ToString();
        }

        int with = rest.IndexOf(Attention + " with ", StringComparison.Ordinal);
        return with > 0 ? rest[..with].ToString() : null;
    }

    private static bool Set(ReadOnlySpan<char> who, ReadOnlySpan<char> target, TauntOutcome kind, out string taunter, out string mob, out TauntOutcome outcome)
    {
        taunter = string.Empty;
        mob = string.Empty;
        outcome = TauntOutcome.None;
        who = who.Trim();
        target = target.Trim();

        // A name is a word or a pet ("Tank`s warder"); chat and emotes have quotes or commas, so they never match.
        if (who.Length == 0 || who.Length > 64 || target.Length == 0 || target.Length > 80
            || who.IndexOfAny(",'\":") >= 0 || target.IndexOfAny("\",:") >= 0)
        {
            return false;
        }

        taunter = who.ToString();
        mob = FightName(target);
        outcome = kind;
        return true;
    }

    private static string FightName(ReadOnlySpan<char> target)
    {
        string name = target.ToString();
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
