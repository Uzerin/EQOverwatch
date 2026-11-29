using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.Core.Services;

/// <summary>
/// The chat channels your characters have joined, from the "Channels: 1=general9(295), 2=chchain(12)" line EverQuest writes at log-in and
/// on /list, live or from the end of each log. Thread-safe.
/// </summary>
public sealed class ChatChannelBook : ITriggerLineSink
{
    /// <summary>How much of the end of a log is looked through for the last "Channels:" line.</summary>
    public const int TailBytes = 4 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly SortedSet<string> _known = new(StringComparer.Ordinal);

    /// <summary>Raised when a channel not known before was seen.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Known
    {
        get
        {
            lock (_gate)
            {
                return _known.ToList();
            }
        }
    }

    /// <summary>Adds channels (keys as <see cref="ChChainSettings.ChannelKey"/>). True when one was new.</summary>
    public bool Add(IEnumerable<string> channels)
    {
        bool added = false;
        lock (_gate)
        {
            foreach (string channel in channels)
            {
                string key = ChChainSettings.ChannelKey(channel);
                if (key.Length > 0)
                {
                    added |= _known.Add(key);
                }
            }
        }

        if (added)
        {
            Changed?.Invoke();
        }

        return added;
    }

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (message.StartsWith("Channels: ", StringComparison.Ordinal))
        {
            Add(ChChainSettings.ChannelsInListLine(message.ToString()));
        }
    }

    /// <summary>The channels in the "Channels:" lines near the end of a log.</summary>
    public static IReadOnlyList<string> FromLogTail(string path)
    {
        var found = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Position = Math.Max(0, stream.Length - TailBytes);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            while (reader.ReadLine() is { } line)
            {
                int at = line.IndexOf("] Channels: ", StringComparison.Ordinal);
                if (at > 0)
                {
                    found.AddRange(ChChainSettings.ChannelsInListLine(line[(at + 2)..]));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a log that can't be read adds nothing
        }

        return found;
    }
}
