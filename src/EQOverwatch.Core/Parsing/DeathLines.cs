namespace EQOverwatch.Core.Parsing;

/// <summary>Which "... slain by ..." lines are a mob dying.</summary>
public static class DeathLines
{
    /// <summary>
    /// The March 11, 2026 game update: from then on a player "has been slain by" and a mob or pet "was slain by". Before it, both "had been".
    /// </summary>
    public static readonly DateTime PlayerWordingUtc = new(2026, 3, 11, 14, 0, 0, DateTimeKind.Utc);

    private static readonly long PlayerWordingUnix = new DateTimeOffset(PlayerWordingUtc).ToUnixTimeSeconds();

    /// <summary>True for an emote (":~ Soandso waves", or ":Soandso waves" before October 21, 2026): a player can type anything in one.</summary>
    public static bool IsEmote(ReadOnlySpan<char> message) => message.Length > 0 && message[0] == ':';

    /// <summary>
    /// True for "Soandso has been slain by a fire giant!" since players got their own wording. Only one-word names: players have no other
    /// kind, and a server that kept the old wording still has its mobs.
    /// </summary>
    public static bool IsPlayerDeath(ReadOnlySpan<char> message, DateTime utc) => utc >= PlayerWordingUtc && HasPlayerWording(message);

    /// <summary>The same, with the time in Unix seconds.</summary>
    public static bool IsPlayerDeath(ReadOnlySpan<char> message, long unix) => unix >= PlayerWordingUnix && HasPlayerWording(message);

    /// <summary>True for a line that says "slain" but is no mob dying: an emote, or a player's death.</summary>
    public static bool IsNoKill(ReadOnlySpan<char> message, DateTime utc) => IsEmote(message) || IsPlayerDeath(message, utc);

    private static bool HasPlayerWording(ReadOnlySpan<char> message)
    {
        int at = message.IndexOf(" has been slain by ", StringComparison.Ordinal);
        return at > 0 && !message[..at].Contains(' ');
    }
}
