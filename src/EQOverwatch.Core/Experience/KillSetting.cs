using System.Text.RegularExpressions;
using EQOverwatch.Core.Maps;

namespace EQOverwatch.Core.Experience;

/// <summary>What decides a kill's experience besides the character's level: the mob's level and kind, the zone and the group's size.</summary>
/// <param name="Group">Players in the group (mercenaries left out): 1 alone, -1 in a raid, 0 when it isn't certain.</param>
public readonly record struct KillLike(int MobLevel, bool Weak, string Zone, int Group);

/// <summary>Saved form of where a character is and who is grouped with it.</summary>
public sealed class KillSettingEntry
{
    public string Key { get; set; } = string.Empty;
    public string Zone { get; set; } = string.Empty;
    public bool Certain { get; set; }
    public List<string> Members { get; set; } = new();
    public List<string> Mercenaries { get; set; } = new();
    public DateTime Seen { get; set; }
}

/// <summary>
/// The zone one log's character is in and how many players are in its group, from the log. Joining a group that already exists lists nobody,
/// so its size is not certain; a group you started is. Mercenaries join in the same second as their owner (or you), or use mercenary
/// abilities, and are not counted. Not thread-safe on its own.
/// </summary>
public sealed partial class KillSetting
{
    private readonly HashSet<string> _members = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mercenaries = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastJoin;

    public string Zone { get; private set; } = string.Empty;

    /// <summary>True once the group's members are all known.</summary>
    public bool Certain { get; private set; }

    /// <summary>True once a zone or group line has been read.</summary>
    public bool Touched { get; private set; }

    /// <summary>The players in the group, you included; 0 when it isn't certain.</summary>
    public int Players => Certain ? 1 + _members.Count(m => !_mercenaries.Contains(m)) : 0;

    [GeneratedRegex(@"^(?<name>[A-Z][A-Za-z`'-]+) has (?<what>joined|left) the group\.$", RegexOptions.CultureInvariant)]
    private static partial Regex MemberLine();

    [GeneratedRegex(@"^(?<name>[A-Z][A-Za-z`'-]+) activates Mercenary ", RegexOptions.CultureInvariant)]
    private static partial Regex MercenaryLine();

    /// <summary>A quick check whether <see cref="OnLine"/> would do anything with a line.</summary>
    public static bool Wants(ReadOnlySpan<char> message) =>
        message.EndsWith(" group.", StringComparison.Ordinal)
        || message.StartsWith("You have entered ", StringComparison.Ordinal)
        || message.StartsWith("Welcome to EverQuest!", StringComparison.Ordinal)
        || message.StartsWith("Your group has been disbanded", StringComparison.Ordinal)
        || (message.StartsWith("You remove ", StringComparison.Ordinal) && message.EndsWith(" from the party.", StringComparison.Ordinal))
        || (message.Length < 100 && message.Contains(" activates Mercenary ", StringComparison.Ordinal));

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
                Zone = zone;
                Touched = true;
            }

            return;
        }

        string text = message.ToString();
        if (MercenaryLine().Match(text) is { Success: true } mercenary)
        {
            _mercenaries.Add(mercenary.Groups["name"].Value);
            return;
        }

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

            if ((time - _lastJoin).Duration() < TimeSpan.FromSeconds(1))
            {
                _mercenaries.Add(name); // with its owner, or with you
            }

            _lastJoin = time;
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
        Key = key, Zone = Zone, Certain = Certain, Members = _members.Order(StringComparer.OrdinalIgnoreCase).ToList(),
        Mercenaries = _mercenaries.Order(StringComparer.OrdinalIgnoreCase).ToList(), Seen = seen,
    };

    /// <summary>Goes on from a saved state; the group only when it was seen recently, as it may have changed since.</summary>
    public static KillSetting From(KillSettingEntry saved, bool recent)
    {
        var setting = new KillSetting { Zone = saved.Zone ?? string.Empty, Certain = recent && saved.Certain };
        setting._mercenaries.UnionWith(saved.Mercenaries ?? new List<string>());
        if (recent)
        {
            setting._members.UnionWith(saved.Members ?? new List<string>());
        }

        return setting;
    }
}
