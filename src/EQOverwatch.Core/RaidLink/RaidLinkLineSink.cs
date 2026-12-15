using System.Collections.Concurrent;

namespace EQOverwatch.Core.RaidLink;

/// <summary>A log line the Raid Link cares about: a raid join or leave, a camp, a login, or a key said in any chat channel.</summary>
public readonly record struct RaidLinkLine(string Character, string Message, DateTime Utc, string? Key, string Speaker);

/// <summary>Picks the Raid Link's lines out of every log (on the pipeline's thread) for the app's tick to read.</summary>
public sealed class RaidLinkLineSink : Pipeline.ITriggerLineSink
{
    private const int MaxQueued = 2000;

    public ConcurrentQueue<RaidLinkLine> Lines { get; } = new();

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (characterName.Length == 0 || message.Length == 0 || Lines.Count >= MaxQueued)
        {
            return;
        }

        if (RaidLinkKey.Find(message) is { } key)
        {
            int space = message.IndexOf(' ');
            string speaker = space > 0 ? message[..space].ToString() : string.Empty;
            Lines.Enqueue(new RaidLinkLine(characterName, message.ToString(), receivedUtc, key, speaker == "You" ? characterName : speaker));
            return;
        }

        if (message.SequenceEqual("You have joined the raid.") || Discord.RaidLootLines.IsRaidLeft(message)
            || message.SequenceEqual("You abandon your preparations to camp.") || message.StartsWith("Welcome to EverQuest!", StringComparison.Ordinal)
            || (message.StartsWith("It will take you about ", StringComparison.Ordinal) && message.EndsWith("to prepare your camp.", StringComparison.Ordinal)))
        {
            Lines.Enqueue(new RaidLinkLine(characterName, message.ToString(), receivedUtc, null, string.Empty));
        }
    }
}
