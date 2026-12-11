using System.Text.Json;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Spells;

/// <summary>
/// Spell scrolls a Research (tradeskill) combine made or was tried for, per server, with the first time: "You have fashioned the items
/// together to create something new: Spell: Color Skew." and "You lacked the skills to fashion Spell: X." (a failed try still shows the
/// recipe exists). Kept in research.json. Thread-safe.
/// </summary>
public sealed partial class SpellResearchStore : ITriggerLineSink
{
    [GeneratedRegex(@"^You have fashioned the items together to create [^:]+: (?<item>(?:Spell|Song): .+?)\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex MadeRegex();

    [GeneratedRegex(@"^You lacked the skills to fashion (?<item>(?:Spell|Song): .+?)\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex FailedRegex();

    private readonly object _gate = new();
    private readonly Dictionary<(string Server, string Item), DateTime> _first = new();
    private string? _path;
    private bool _dirty;

    public SpellResearchStore(string? path = null)
    {
        if (path is not null)
        {
            SetStoragePath(path);
        }
    }

    /// <summary>Every research sighting: the scroll, its server and the first time (UTC).</summary>
    public IReadOnlyList<SpellSighting> Sightings()
    {
        lock (_gate)
        {
            return _first.Select(p => new SpellSighting(p.Key.Server, p.Key.Item, SpellSource.Research, p.Value)).ToList();
        }
    }

    /// <summary>The scroll a Research line names ("Spell: Color Skew"), or null.</summary>
    public static string? ScrollOf(ReadOnlySpan<char> message)
    {
        if (!message.StartsWith("You have fashioned", StringComparison.Ordinal) && !message.StartsWith("You lacked the skills", StringComparison.Ordinal))
        {
            return null;
        }

        string text = message.ToString();
        Match m = MadeRegex().Match(text);
        if (!m.Success)
        {
            m = FailedRegex().Match(text);
        }

        return m.Success ? m.Groups["item"].Value.Trim() : null;
    }

    /// <summary>Notes a Research line on a server at a time (UTC). True when it was new or earlier than known.</summary>
    public bool Note(string server, ReadOnlySpan<char> message, DateTime utc)
    {
        if (server.Length == 0 || ScrollOf(message) is not { } item)
        {
            return false;
        }

        var key = (server.ToLowerInvariant(), item);
        lock (_gate)
        {
            if (_first.TryGetValue(key, out DateTime had) && had <= utc)
            {
                return false;
            }

            _first[key] = utc;
            _dirty = true;
            return true;
        }
    }

    void ITriggerLineSink.OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
    }

    void ITriggerLineSink.OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        Note(serverName, message, receivedUtc);

    public void SetStoragePath(string path)
    {
        lock (_gate)
        {
            _path = path;
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(path)) is { } saved)
                {
                    foreach (Saved s in saved.Where(s => s.Server.Length > 0 && s.Item.Length > 0))
                    {
                        var key = (s.Server.ToLowerInvariant(), s.Item);
                        DateTime at = DateTime.SpecifyKind(s.First, DateTimeKind.Utc);
                        if (!_first.TryGetValue(key, out DateTime had) || at < had)
                        {
                            _first[key] = at;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // starts empty; the logs are read again
            }
        }
    }

    public void Flush()
    {
        string? path;
        List<Saved> saved;
        lock (_gate)
        {
            if (!_dirty || _path is null)
            {
                return;
            }

            path = _path;
            saved = _first.Select(p => new Saved { Server = p.Key.Server, Item = p.Key.Item, First = p.Value }).OrderBy(s => s.Item, StringComparer.Ordinal).ToList();
            _dirty = false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _dirty = true;
            }
        }
    }

    private sealed class Saved
    {
        public string Server { get; set; } = string.Empty;
        public string Item { get; set; } = string.Empty;
        public DateTime First { get; set; }
    }
}
