using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;

namespace EQOverwatch.Core.Experience;

/// <summary>What decides a kill's experience besides the character's level: the mob's level and kind, the zone and the group's size.</summary>
/// <param name="Group">Characters in the group, mercenaries included: 1 alone, 5 for 5 or 6 (their experience is the same), -1 in a raid, 0 when it isn't certain.</param>
public readonly record struct KillLike(int MobLevel, bool Weak, string Zone, int Group);

/// <summary>Saved form of where a character is and who is grouped with it.</summary>
public sealed class KillSettingEntry
{
    public string Key { get; set; } = string.Empty;
    public string Zone { get; set; } = string.Empty;
    public bool Certain { get; set; }
    public List<string> Members { get; set; } = new();
    public DateTime Seen { get; set; }
}

/// <summary>
/// The zone one log's character is in and how many are in its group, from the log. Joining a group that already exists lists nobody,
/// so its size is not certain; a group you started is. Mercenaries share the experience like players, so they count. Not thread-safe on
/// its own.
/// </summary>
public sealed partial class KillSetting
{
    private readonly HashSet<string> _members = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastJoin;

    public string Zone { get; private set; } = string.Empty;

    /// <summary>True once the group's members are all known.</summary>
    public bool Certain { get; private set; }

    /// <summary>True once a zone or group line has been read.</summary>
    public bool Touched { get; private set; }

    /// <summary>The players and mercenaries in the group, you included; 0 when it isn't certain.</summary>
    public int Size => Certain ? 1 + _members.Count : 0;

    /// <summary>The size a party kill was shared by: 0 when it isn't certain, or when nobody else is known to be in the group.
    /// With enough known members it is a full group, whoever else is in it.</summary>
    public int PartySize => Size >= 2 ? Size : _members.Count + 1 is >= GroupShare.Full and <= MostMembers ? _members.Count + 1 : 0;

    private const int MostMembers = 6;

    /// <summary>One of your characters got the experience of the same kill: it is in this group, whoever joined first.</summary>
    public void SeenWith(string name)
    {
        if (!Certain)
        {
            _members.Add(name);
        }
    }

    /// <summary>True when <paramref name="name"/> is in this group (and it isn't their own log).</summary>
    public bool Has(string name) => _members.Contains(name);

    [GeneratedRegex(@"^(?<name>[A-Z][A-Za-z`'-]+) has (?<what>joined|left) the group\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MemberLine();

    /// <summary>A quick check whether <see cref="OnLine"/> would do anything with a line.</summary>
    public static bool Wants(ReadOnlySpan<char> message) =>
        message.EndsWith(" group.", StringComparison.Ordinal)
        || message.StartsWith("You have entered ", StringComparison.Ordinal)
        || message.StartsWith("Welcome to EverQuest!", StringComparison.Ordinal)
        || message.StartsWith("Your group has been disbanded", StringComparison.Ordinal)
        || (message.StartsWith("You remove ", StringComparison.Ordinal) && message.EndsWith(" from the party.", StringComparison.Ordinal));

    public void OnLine(ReadOnlySpan<char> message, DateTime time)
    {
        if (!Wants(message))
        {
            return;
        }

        if (message.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            if (ZoneTracker.ParseZone(message) is { Length: > 0 } zone)
            {
                Zone = ZoneNames.ForKill(zone); // empty for a zone nothing is fought in
                Touched = true;
            }

            return;
        }

        string text = message.ToString();
        if (text.StartsWith("You remove ", StringComparison.Ordinal))
        {
            _members.Remove(text["You remove ".Length..^" from the party.".Length]);
            return;
        }

        if (MemberLine().Match(text) is { Success: true } member)
        {
            string name = member.Groups["name"].Value;
            Touched = true;
            if (member.Groups["what"].Value == "left")
            {
                _members.Remove(name);
                return;
            }

            _members.Add(name);
            return;
        }

        switch (text)
        {
            case "You have joined the group.":
                Start(certain: false);
                _lastJoin = time;
                break;
            case "You are now the leader of your group." when !Certain && _members.Count == 0 && (time - _lastJoin).Duration() < TimeSpan.FromSeconds(1.5):
                Certain = true; // leading it from the moment of joining: you started it
                break;
            case "You have been removed from the group.":
            case "You have left the group.":
                Start(certain: true);
                break;
            default:
                if (text.StartsWith("Welcome to EverQuest!", StringComparison.Ordinal))
                {
                    Start(certain: false);
                }
                else if (text.StartsWith("Your group has been disbanded", StringComparison.Ordinal))
                {
                    Start(certain: true);
                }

                break;
        }
    }

    private void Start(bool certain)
    {
        _members.Clear();
        Certain = certain;
        Touched = true;
    }

    public KillSettingEntry Save(string key, DateTime seen) => new()
    {
        Key = key, Zone = Zone, Certain = Certain, Members = _members.Order(StringComparer.OrdinalIgnoreCase).ToList(), Seen = seen,
    };

    /// <summary>Goes on from a saved state; the group only when it was seen recently, as it may have changed since.</summary>
    public static KillSetting From(KillSettingEntry saved, bool recent)
    {
        var setting = new KillSetting { Zone = ZoneNames.ForKill(saved.Zone), Certain = recent && saved.Certain };
        if (recent)
        {
            setting._members.UnionWith(saved.Members ?? new List<string>());
        }

        return setting;
    }

    /// <summary>The group at <paramref name="end"/> bytes into a log, from the 32 MB before it.</summary>
    public static KillSetting FromLog(string path, long end, long maxBytes = 32L * 1024 * 1024)
    {
        var setting = new KillSetting();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long stop = Math.Min(end, stream.Length);
        long position = Math.Max(0, stop - maxBytes);
        stream.Position = position;
        using var reader = new StreamReader(stream, System.Text.Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
        if (position > 0)
        {
            position += (reader.ReadLine()?.Length ?? 0) + 2; // part of a line
        }

        while (position < stop && reader.ReadLine() is { } line)
        {
            position += line.Length + 2;
            if (line.Length > Parsing.LogLineFormat.MessageOffset && Wants(line.AsSpan(Parsing.LogLineFormat.MessageOffset))
                && Parsing.LogLineFormat.TryParseTimestamp(line, out DateTime time))
            {
                setting.OnLine(line.AsSpan(Parsing.LogLineFormat.MessageOffset), time);
            }
        }

        return setting;
    }
}
