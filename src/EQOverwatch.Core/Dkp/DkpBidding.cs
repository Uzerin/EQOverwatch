using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Dkp;

/// <summary>A chat line bidding cares about: a code that opens bidding, or something one of your characters said (Channel: a <see cref="LootChannels"/> value or a chat channel's name; At: when it was read).</summary>
public readonly record struct DkpChatLine(string Character, string Server, string Code, string Said, string Channel, DateTime At = default);

/// <summary>Where a raid leader links the loot. Anything else is the name of a chat channel, as in "You tell Officerloot:4, '...'".</summary>
public static class LootChannels
{
    public const string Raid = "raid", Guild = "guild", Group = "group", Say = "say";

    /// <summary>The start of your own line in each of them.</summary>
    internal static readonly (string Start, string Channel)[] Own =
    {
        ("You tell your raid, '", Raid), ("You say to your guild, '", Guild), ("You tell your party, '", Group), ("You say, '", Say),
    };

    /// <summary>The name of a chat channel as typed: "/join officerloot:pass" and "Officerloot:4" are both "officerloot".</summary>
    public static string CleanName(string typed)
    {
        string name = typed.Trim();
        name = name.StartsWith("/join ", StringComparison.OrdinalIgnoreCase) ? name[6..].Trim() : name;
        int end = name.IndexOfAny(new[] { ':', ' ', ',' });
        return end >= 0 ? name[..end] : name;
    }
}

/// <summary>Picks those lines out of every log (on the pipeline's thread) for the app's tick to read.</summary>
public sealed partial class DkpChatSink : Pipeline.ITriggerLineSink
{
    private const int MaxQueued = 500;

    [GeneratedRegex(@"\bBidding is open ([2-9A-HJKMNP-TV-Z]{5})\b", RegexOptions.CultureInvariant)]
    private static partial Regex CodeRegex();

    public ConcurrentQueue<DkpChatLine> Lines { get; } = new();

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) => OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (message.Length < 12 || message[^1] != '\'' || Lines.Count >= MaxQueued)
        {
            return;
        }

        if (message.Contains("Bidding is open ", StringComparison.Ordinal))
        {
            Match code = CodeRegex().Match(message.ToString());
            if (code.Success)
            {
                Lines.Enqueue(new DkpChatLine(characterName, serverName, code.Groups[1].Value, string.Empty, string.Empty));
            }

            return;
        }

        if (OwnChannel(message) is { } channel)
        {
            int from = message.IndexOf('\'') + 1;
            if (from < message.Length - 1)
            {
                Lines.Enqueue(new DkpChatLine(characterName, serverName, string.Empty, message[from..^1].ToString(), channel, receivedUtc));
            }
        }
    }

    /// <summary>Where one of your own lines was said, or null for anything else.</summary>
    private static string? OwnChannel(ReadOnlySpan<char> message)
    {
        if (!message.StartsWith("You ", StringComparison.Ordinal))
        {
            return null;
        }

        foreach ((string start, string channel) in LootChannels.Own)
        {
            if (message.StartsWith(start, StringComparison.Ordinal))
            {
                return channel;
            }
        }

        const string Tell = "You tell ";
        int colon = message.IndexOf(':'), quote = message.IndexOf('\'');
        return message.StartsWith(Tell, StringComparison.Ordinal) && colon > Tell.Length && colon < quote && message[Tell.Length..colon].IndexOf(' ') < 0
            ? message[Tell.Length..colon].ToString() : null;
    }
}

public sealed record DkpWin([property: JsonPropertyName("n")] string Name, [property: JsonPropertyName("d")] double Dkp);

/// <summary>Your bid on an item. TooHigh: you have less DKP than that now, so it can't win. DeletedBy: the officer who took it out after the time was up.</summary>
public sealed record DkpOwnBid([property: JsonPropertyName("n")] string Name, [property: JsonPropertyName("d")] double Dkp, [property: JsonPropertyName("low")] bool TooHigh, [property: JsonPropertyName("gone")] string? DeletedBy = null);

/// <summary>An item up for bids. State: open (also once the time is up, until it is awarded), done or cancelled. Bids and the winners before the award are only told to raid leaders.</summary>
public sealed record DkpAuction(
    [property: JsonPropertyName("i")] long Id,
    [property: JsonPropertyName("n")] string Item,
    [property: JsonPropertyName("c")] int Copies,
    [property: JsonPropertyName("e")] long Ends,
    [property: JsonPropertyName("m")] double Minimum,
    [property: JsonPropertyName("s")] string State,
    [property: JsonPropertyName("b")] int Bids,
    [property: JsonPropertyName("mine")] DkpOwnBid? Mine,
    [property: JsonPropertyName("w")] IReadOnlyList<DkpWin> Winners);

/// <summary>The items up for bids, the service's clock, and what your characters have to spend.</summary>
public sealed record DkpBiddingState(
    [property: JsonPropertyName("now")] long Now,
    [property: JsonPropertyName("secs")] int Seconds,
    [property: JsonPropertyName("least")] double Minimum,
    [property: JsonPropertyName("dkp")] IReadOnlyDictionary<string, double> Dkp,
    [property: JsonPropertyName("items")] IReadOnlyList<DkpAuction> Items);
