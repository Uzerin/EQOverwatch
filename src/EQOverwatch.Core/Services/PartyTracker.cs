using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Services;

/// <summary>One log owner's group and raid as the log showed them (saved between runs).</summary>
public sealed class PartyState
{
    public string Owner { get; set; } = string.Empty;
    public bool InGroup { get; set; }
    public List<string> Group { get; set; } = new();
    public bool InRaid { get; set; }
    public List<string> Raid { get; set; } = new();

    /// <summary>When the owner joined the raid (log clock), or null when not seen: a raid roster dump counts only if taken after it.</summary>
    public DateTime? RaidJoined { get; set; }

    /// <summary>The last raid line (chat, joins, leaves, raid experience) in the owner's log.</summary>
    public DateTime RaidSeen { get; set; }
}

/// <summary>
/// Who is in each of your characters' groups and raids, learnt from the log: "X has joined the group.", "X joined the raid.", "X has left
/// the raid.", "You have been removed from the group.", "Your raid was disbanded.", group and raid chat, and new leaders. Joining a group
/// or raid that already exists lists nobody, so the people already in it are added as they talk, join, leave or lead; a raid roster dump
/// (/outputfile raid) taken after you joined adds the whole raid. Outside a raid, the group is also filled in from the player who invited
/// you, group loot and role lines, and from players who fight two or more of the group's mobs or heal someone in the group. Thread-safe.
/// </summary>
public sealed partial class PartyTracker
{
    /// <summary>How long a raid roster dump counts for.</summary>
    public static readonly TimeSpan RosterLifetime = TimeSpan.FromHours(12);

    /// <summary>A raid with no raid line for this long is treated as over (leaving a raid by logging off shows no line).</summary>
    public static readonly TimeSpan RaidIdle = TimeSpan.FromHours(6);

    /// <summary>A mob name with no hit for this long starts a new fight.</summary>
    public static readonly TimeSpan FightGap = TimeSpan.FromSeconds(30);

    /// <summary>Two fights shared with the group count only when they are this close together.</summary>
    public static readonly TimeSpan ShareWindow = TimeSpan.FromMinutes(15);

    private readonly Dictionary<string, Fight> _fights = new(StringComparer.OrdinalIgnoreCase);
    private int _nextFight;

    private sealed class Fight
    {
        public int Id;
        public DateTime Last;
        public readonly HashSet<string> Hitters = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Party> _byOwner = new(StringComparer.OrdinalIgnoreCase);
    private List<(DateTime Taken, HashSet<string> Names)> _rosters = new();
    private bool _known;

    private sealed class Party
    {
        public bool InGroup;
        public readonly HashSet<string> Group = new(StringComparer.OrdinalIgnoreCase);
        public bool InRaid;
        public readonly HashSet<string> Raid = new(StringComparer.OrdinalIgnoreCase);
        public DateTime? RaidJoined;
        public DateTime RaidSeen;
        public string? Inviter;
        public readonly Dictionary<string, List<(int Fight, DateTime At)>> Shared = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Raised (on the caller's thread) when a group or raid changed.</summary>
    public event Action? Changed;

    /// <summary>True once any group or raid line has been seen (or a saved state loaded): before that nobody is known to be left out.</summary>
    public bool IsKnown
    {
        get
        {
            lock (_gate)
            {
                return _known;
            }
        }
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z`'-]+) (?:has joined the (?<kind>group)|joined the (?<kind>raid)|has joined the (?<kind>raid))\.$", RegexOptions.CultureInvariant)]
    private static partial Regex JoinedRegex();

    [GeneratedRegex(@"(?<name>[A-Za-z`'-]+) has left the (?<kind>group|raid)\.", RegexOptions.CultureInvariant)]
    private static partial Regex LeftRegex();

    [GeneratedRegex(@"^(?<name>[A-Za-z`'-]+) (?:is now the leader of your (?<kind>group|raid)|tells the (?<kind>group|raid), +')", RegexOptions.CultureInvariant)]
    private static partial Regex MemberRegex();

    [GeneratedRegex(@"^You remove (?<name>[A-Za-z`'-]+) from the party\.$", RegexOptions.CultureInvariant)]
    private static partial Regex RemovedRegex();

    [GeneratedRegex(@"^(?:(?<name>[A-Za-z`'-]+) invites you to join a group\.|You notify (?<name>[A-Za-z`'-]+) that you agree to join the group\.)$", RegexOptions.CultureInvariant)]
    private static partial Regex InviteRegex();

    [GeneratedRegex(@"^(?:--(?<name>[A-Za-z`'-]+) has looted .+--|The master looter, (?<name>[A-Za-z`'-]+), looted .+|(?<name>[A-Za-z`'-]+) is now group (?:Main Assist|Main Tank|Puller|Mark NPC|Master Looter)\b.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupClueRegex();

    /// <summary>Reads one line of <paramref name="owner"/>'s log (the message after the timestamp) at log time <paramref name="logTime"/>.</summary>
    public void Observe(string owner, ReadOnlySpan<char> message, DateTime logTime)
    {
        if (string.IsNullOrEmpty(owner) || message.Length < 10 || !LooksLikeParty(message))
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            changed = ObserveLocked(owner, message.ToString(), logTime);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool LooksLikeParty(ReadOnlySpan<char> m) =>
        m.Contains(" group", StringComparison.Ordinal) || m.Contains(" raid", StringComparison.Ordinal) || m.Contains(" party", StringComparison.Ordinal)
        || m.StartsWith("--", StringComparison.Ordinal) || m.StartsWith("The master looter, ", StringComparison.Ordinal);

    private bool ObserveLocked(string owner, string m, DateTime logTime)
    {
        Party p = Get(owner);
        if (m.Contains(" raid", StringComparison.Ordinal) && logTime > p.RaidSeen)
        {
            p.RaidSeen = logTime;
        }

        switch (m)
        {
            case "You have joined the group.":
                p.Group.Clear();
                p.Shared.Clear();
                if (p.Inviter is { } inviter)
                {
                    p.Group.Add(inviter); // the player who invited you is in the group you joined
                    p.Inviter = null;
                }

                return SetGroup(p, true) | true;
            case "You have been removed from the group.":
            case "Your group has been disbanded.":
                if (InRaidNow(p, logTime))
                {
                    p.Raid.UnionWith(p.Group); // moved to another group of the raid: the old group is still in the raid
                }

                p.Group.Clear();
                p.Shared.Clear();
                return SetGroup(p, false) | true;
            case "You have joined the raid.":
                p.Raid.Clear();
                p.RaidJoined = logTime;
                SetRaid(p, true);
                return true;
            case "You were removed from the raid.":
            case "You have left the raid.":
            case "Your raid was disbanded.":
                p.Raid.Clear();
                p.RaidJoined = null;
                SetRaid(p, false);
                return true;
            case "You are now the leader of your group.":
                return SetGroup(p, true);
            case "You are now the leader of your raid.":
                return SetRaid(p, true);
        }

        if (m.StartsWith("You tell your party, '", StringComparison.Ordinal))
        {
            return SetGroup(p, true);
        }

        if (m.StartsWith("You tell your raid, '", StringComparison.Ordinal))
        {
            return SetRaid(p, true);
        }

        if (InviteRegex().Match(m) is { Success: true } invite)
        {
            p.Inviter = invite.Groups["name"].Value;
            return false;
        }

        if (GroupClueRegex().Match(m) is { Success: true } clue)
        {
            string name = clue.Groups["name"].Value;
            if (!p.InGroup || InRaidNow(p, logTime) || name is "You" or "you" || name.Equals(owner, StringComparison.OrdinalIgnoreCase))
            {
                return false; // solo or in a raid: these lines say nothing about the group
            }

            return p.Group.Add(name);
        }

        if (JoinedRegex().Match(m) is { Success: true } joined)
        {
            return Add(p, joined.Groups["kind"].Value, joined.Groups["name"].Value, logTime);
        }

        if (MemberRegex().Match(m) is { Success: true } member)
        {
            return Add(p, member.Groups["kind"].Value, member.Groups["name"].Value, logTime);
        }

        if (RemovedRegex().Match(m) is { Success: true } removed)
        {
            _known = true;
            return p.Group.Remove(removed.Groups["name"].Value);
        }

        // "A has left the raid." (the client sometimes runs several together: "A has left the raid.B has left the raid.")
        bool any = false;
        foreach (Match left in LeftRegex().Matches(m))
        {
            _known = true;
            string name = left.Groups["name"].Value;
            if (left.Groups["kind"].Value == "raid")
            {
                any |= p.Raid.Remove(name);
            }
            else
            {
                // Moved out of your group inside a raid: still in the raid until "has left the raid."
                any |= p.Group.Remove(name);
                if (InRaidNow(p, logTime))
                {
                    any |= p.Raid.Add(name);
                }
            }
        }

        return any;
    }

    private bool Add(Party p, string kind, string name, DateTime logTime)
    {
        bool changed = kind == "group" ? SetGroup(p, true) : SetRaid(p, true);
        if (kind == "group" && InRaidNow(p, logTime))
        {
            changed |= p.Raid.Add(name); // your group inside a raid is part of the raid
        }

        return (kind == "group" ? p.Group : p.Raid).Add(name) | changed;
    }

    private static bool InRaidNow(Party p, DateTime logTime) => p.InRaid && logTime - p.RaidSeen <= RaidIdle;

    private bool SetGroup(Party p, bool value)
    {
        _known = true;
        bool changed = p.InGroup != value;
        p.InGroup = value;
        return changed;
    }

    private bool SetRaid(Party p, bool value)
    {
        _known = true;
        bool changed = p.InRaid != value;
        p.InRaid = value;
        return changed;
    }

    private Party Get(string owner)
    {
        if (!_byOwner.TryGetValue(owner, out Party? p))
        {
            p = new Party();
            _byOwner[owner] = p;
        }

        return p;
    }

    /// <summary>
    /// A player (a pet's owner, not the pet) hit or swung at <paramref name="mob"/>. Outside a raid, a player who fought two different
    /// fights alongside a group within <see cref="ShareWindow"/> joins that group; one shared fight is only an assist.
    /// </summary>
    public void ObserveAttack(string attacker, string mob, DateTime logTime)
    {
        if (string.IsNullOrEmpty(attacker) || string.IsNullOrEmpty(mob))
        {
            return;
        }

        bool changed = false;
        lock (_gate)
        {
            if (!_fights.TryGetValue(mob, out Fight? fight) || logTime - fight.Last > FightGap || logTime < fight.Last - FightGap)
            {
                if (_fights.Count > 2000)
                {
                    foreach (string old in _fights.Where(f => logTime - f.Value.Last > FightGap).Select(f => f.Key).ToList())
                    {
                        _fights.Remove(old);
                    }
                }

                fight = new Fight { Id = ++_nextFight };
                _fights[mob] = fight;
            }

            if (logTime > fight.Last)
            {
                fight.Last = logTime;
            }

            if (!fight.Hitters.Add(attacker))
            {
                return;
            }

            foreach ((string owner, Party p) in _byOwner)
            {
                if (!p.InGroup || InRaidNow(p, logTime))
                {
                    continue;
                }

                bool Inside(string n) => n.Equals(owner, StringComparison.OrdinalIgnoreCase) || p.Group.Contains(n);
                if (Inside(attacker))
                {
                    foreach (string other in fight.Hitters.Where(h => !Inside(h)).ToList())
                    {
                        changed |= Share(p, other, fight.Id, logTime);
                    }
                }
                else if (fight.Hitters.Any(Inside))
                {
                    changed |= Share(p, attacker, fight.Id, logTime);
                }
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool Share(Party p, string name, int fight, DateTime logTime)
    {
        if (!p.Shared.TryGetValue(name, out List<(int Fight, DateTime At)>? list))
        {
            list = new List<(int Fight, DateTime At)>();
            p.Shared[name] = list;
        }

        list.RemoveAll(s => logTime - s.At > ShareWindow);
        if (!list.Any(s => s.Fight == fight))
        {
            list.Add((fight, logTime));
        }

        if (list.Count < 2)
        {
            return false;
        }

        p.Shared.Remove(name);
        return p.Group.Add(name);
    }

    /// <summary>A player healed <paramref name="target"/>: outside a raid, healing someone in a group puts the healer in that group.</summary>
    public void ObserveHeal(string healer, string target, DateTime logTime)
    {
        if (string.IsNullOrEmpty(healer) || string.IsNullOrEmpty(target) || healer.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool changed = false;
        lock (_gate)
        {
            foreach ((string owner, Party p) in _byOwner)
            {
                if (p.InGroup && !InRaidNow(p, logTime) && !healer.Equals(owner, StringComparison.OrdinalIgnoreCase)
                    && (target.Equals(owner, StringComparison.OrdinalIgnoreCase) || p.Group.Contains(target)))
                {
                    changed |= p.Group.Add(healer);
                }
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>True when <paramref name="name"/> is in any of the owners' groups or raids at log time <paramref name="logTime"/>.</summary>
    public bool IsMember(string name, DateTime logTime)
    {
        lock (_gate)
        {
            foreach (Party p in _byOwner.Values)
            {
                bool inRaid = InRaidNow(p, logTime);
                if ((p.InGroup && p.Group.Contains(name)) || (inRaid && p.Raid.Contains(name)))
                {
                    return true;
                }

                if (inRaid && _rosters.Count > 0)
                {
                    foreach ((DateTime taken, HashSet<string> names) in _rosters)
                    {
                        if (taken <= logTime && logTime - taken <= RosterLifetime && (p.RaidJoined is null || taken >= p.RaidJoined.Value.AddMinutes(-1))
                            && names.Contains(name))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
    }

    /// <summary>Whether <paramref name="name"/> is in any of the owners' groups, and in any of their raids, at log time <paramref name="logTime"/>.</summary>
    public (bool Group, bool Raid) Membership(string name, DateTime logTime)
    {
        bool group = false, raid = false;
        lock (_gate)
        {
            foreach (Party p in _byOwner.Values)
            {
                group |= p.InGroup && p.Group.Contains(name);
                if (InRaidNow(p, logTime))
                {
                    raid |= p.Raid.Contains(name)
                            || _rosters.Any(r => r.Taken <= logTime && logTime - r.Taken <= RosterLifetime
                                                 && (p.RaidJoined is null || r.Taken >= p.RaidJoined.Value.AddMinutes(-1)) && r.Names.Contains(name));
                }
            }
        }

        return (group, raid);
    }

    /// <summary>The raid roster dumps (/outputfile raid): when each was taken (local time, like the log clock) and who was in it.</summary>
    public void SetRosters(IEnumerable<(DateTime Taken, IEnumerable<string> Names)> rosters)
    {
        ArgumentNullException.ThrowIfNull(rosters);
        var list = rosters.Select(r => (r.Taken, new HashSet<string>(r.Names, StringComparer.OrdinalIgnoreCase))).ToList();
        lock (_gate)
        {
            _rosters = list;
        }
    }

    public IReadOnlyList<PartyState> Save()
    {
        lock (_gate)
        {
            return _byOwner.Select(kv => new PartyState
            {
                Owner = kv.Key,
                InGroup = kv.Value.InGroup,
                Group = kv.Value.Group.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                InRaid = kv.Value.InRaid,
                Raid = kv.Value.Raid.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                RaidJoined = kv.Value.RaidJoined,
                RaidSeen = kv.Value.RaidSeen,
            }).ToList();
        }
    }

    public void Load(IEnumerable<PartyState>? states)
    {
        lock (_gate)
        {
            _byOwner.Clear();
            foreach (PartyState s in states ?? Enumerable.Empty<PartyState>())
            {
                if (string.IsNullOrWhiteSpace(s.Owner))
                {
                    continue;
                }

                Party p = Get(s.Owner);
                p.InGroup = s.InGroup;
                p.InRaid = s.InRaid;
                p.RaidJoined = s.RaidJoined;
                p.RaidSeen = s.RaidSeen;
                p.Group.UnionWith(s.Group ?? new());
                p.Raid.UnionWith(s.Raid ?? new());
                _known = true;
            }
        }
    }
}
