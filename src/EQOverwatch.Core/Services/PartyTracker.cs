using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Services;

/// <summary>One log owner's group and raid as the log showed them (saved between runs).</summary>
public sealed class PartyState
{
    public string Owner { get; set; } = string.Empty;

    /// <summary>The server of the owner's log; empty when saved before servers were kept.</summary>
    public string Server { get; set; } = string.Empty;
    public bool InGroup { get; set; }
    public List<string> Group { get; set; } = new();
    public bool InRaid { get; set; }
    public List<string> Raid { get; set; } = new();

    /// <summary>When the owner joined the raid (log clock), or null when not seen: a raid roster dump counts only if taken after it.</summary>
    public DateTime? RaidJoined { get; set; }

    /// <summary>The last raid line (chat, joins, leaves, raid experience) in the owner's log.</summary>
    public DateTime RaidSeen { get; set; }

    /// <summary>In a restricted raid instance (the Agent of Change sent you in): everyone seen counts as the raid.</summary>
    public bool Instance { get; set; }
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

    /// <summary>The Agent of Change's answer has to follow your "Ready" this soon, and the zone entry the answer this soon.</summary>
    public static readonly TimeSpan AgentWindow = TimeSpan.FromSeconds(60);

    /// <summary>The camp countdown's last line; a line this long after it (with no "abandon") means you camped out.</summary>
    private static readonly TimeSpan CampDone = TimeSpan.FromSeconds(6);

    private const string AgentLine = "Agent of Change says, 'Your life is in your own hands.'";

    private readonly Dictionary<string, Fight> _fights = new(StringComparer.OrdinalIgnoreCase);
    private int _camping;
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
        public required string Owner;
        public required string Server;
        public bool InGroup;
        public readonly HashSet<string> Group = new(StringComparer.OrdinalIgnoreCase);
        public bool InRaid;
        public readonly HashSet<string> Raid = new(StringComparer.OrdinalIgnoreCase);
        public DateTime? RaidJoined;
        public DateTime RaidSeen;
        public string? Inviter;
        public readonly Dictionary<string, List<(int Fight, DateTime At)>> Shared = new(StringComparer.OrdinalIgnoreCase);
        public bool Instance;
        public DateTime? ReadyAt;
        public DateTime? AgentAt;
        public DateTime? CampAt;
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

    /// <summary>Lines that show a player is there: say, group, raid and shout chat, loot rolls and looting.</summary>
    [GeneratedRegex(@"^(?:(?<name>[A-Z][A-Za-z`'-]*) (?:says|shouts|tells the group|tells the raid), +'|(?<name>[A-Z][A-Za-z`'-]*) rolled a \d+ on .+\.$|(?<name>[A-Z][A-Za-z`'-]*) won the (?:need|greed) roll on |--(?<name>[A-Z][A-Za-z`'-]*) has looted .+--$)", RegexOptions.CultureInvariant)]
    private static partial Regex SeenRegex();

    [GeneratedRegex(@"^You say, '(?i:ready)'$", RegexOptions.CultureInvariant)]
    private static partial Regex ReadyRegex();

    /// <summary>Reads one line of <paramref name="owner"/>'s log (the message after the timestamp) at log time <paramref name="logTime"/>.</summary>
    public void Observe(string owner, ReadOnlySpan<char> message, DateTime logTime, string server = "")
    {
        if (string.IsNullOrEmpty(owner))
        {
            return;
        }

        if (Volatile.Read(ref _camping) > 0 && CampedOut(owner, server, message, logTime))
        {
            Changed?.Invoke();
        }

        if (message.Length < 10 || !LooksLikeParty(message))
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            changed = ObservePartyLocked(owner, server, message.ToString(), logTime);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool LooksLikeParty(ReadOnlySpan<char> m) =>
        m.Contains(" group", StringComparison.Ordinal) || m.Contains(" raid", StringComparison.Ordinal) || m.Contains(" party", StringComparison.Ordinal)
        || m.StartsWith("--", StringComparison.Ordinal) || m.StartsWith("The master looter, ", StringComparison.Ordinal)
        || m.Contains(" says, '", StringComparison.Ordinal) || m.Contains(" shouts, '", StringComparison.Ordinal) || m.StartsWith("You say, '", StringComparison.Ordinal)
        || m.Contains(" rolled a ", StringComparison.Ordinal) || m.Contains(" won the ", StringComparison.Ordinal)
        || m.StartsWith("You have entered ", StringComparison.Ordinal) || m.Contains(" to camp", StringComparison.Ordinal)
        || m.Contains("prepare your camp", StringComparison.Ordinal);

    /// <summary>The first line after a finished camp countdown (or a new login) ends a restricted instance's raid.</summary>
    private bool CampedOut(string owner, string server, ReadOnlySpan<char> message, DateTime logTime)
    {
        lock (_gate)
        {
            if (!_byOwner.TryGetValue(Key(owner, server), out Party? p) || p.CampAt is not { } campAt)
            {
                return false;
            }

            if (message.StartsWith("You abandon your preparations to camp", StringComparison.Ordinal) || message.StartsWith("It will take", StringComparison.Ordinal))
            {
                return false; // still counting down, or stopped: handled with the party lines
            }

            if (logTime - campAt < CampDone)
            {
                return false;
            }

            p.CampAt = null;
            _camping = Math.Max(0, _camping - 1);
            if (!p.Instance)
            {
                return false;
            }

            EndRaid(p);
            return true;
        }
    }

    private void EndRaid(Party p)
    {
        p.Raid.Clear();
        p.RaidJoined = null;
        p.Instance = false;
        SetRaid(p, false);
    }

    /// <summary>In a restricted instance: a player (or pet) seen there joins the raid.</summary>
    private bool SeenLocked(string name, string server, DateTime logTime)
    {
        if (name.Length == 0 || name.Equals("you", StringComparison.OrdinalIgnoreCase) || name.Equals("yourself", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool changed = false;
        foreach (Party p in On(server))
        {
            if (!p.Instance || name.Equals(p.Owner, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (logTime > p.RaidSeen)
            {
                p.RaidSeen = logTime;
            }

            changed |= p.Raid.Add(name);
        }

        return changed;
    }

    /// <summary>A player or pet who took damage from a mob, or was healed: in a restricted instance they are part of the raid.</summary>
    public void ObserveSeen(string name, DateTime logTime, string server = "")
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            changed = SeenLocked(name, server, logTime);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The Agent of Change sending you into a restricted instance: your "Ready", his answer, then the zone.</summary>
    private bool ObserveInstanceLocked(Party p, string m, DateTime logTime)
    {
        if (ReadyRegex().IsMatch(m))
        {
            p.ReadyAt = logTime;
            return false;
        }

        if (m == AgentLine)
        {
            if (p.ReadyAt is { } ready && logTime - ready <= AgentWindow && logTime >= ready)
            {
                p.AgentAt = logTime;
            }

            p.ReadyAt = null;
            return false;
        }

        if (m.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            bool sent = p.AgentAt is { } agent && logTime - agent <= AgentWindow && logTime >= agent;
            p.AgentAt = null;
            p.ReadyAt = null;
            if (!sent)
            {
                return false; // zoning doesn't end the raid
            }

            if (!p.InRaid)
            {
                p.Raid.Clear();
                p.RaidJoined = logTime;
            }

            p.Instance = true;
            p.RaidSeen = logTime;
            SetRaid(p, true);
            return true;
        }

        if (m.StartsWith("It will take about 5 more seconds to prepare your camp", StringComparison.Ordinal))
        {
            if (p.CampAt is null)
            {
                _camping++;
            }

            p.CampAt = logTime;
            return false;
        }

        if (m.StartsWith("You abandon your preparations to camp", StringComparison.Ordinal) && p.CampAt is not null)
        {
            p.CampAt = null;
            _camping = Math.Max(0, _camping - 1);
        }

        return false;
    }

    private bool ObservePartyLocked(string owner, string server, string m, DateTime logTime)
    {
        Party p = Get(owner, server);
        if (m.Contains(" raid", StringComparison.Ordinal) && logTime > p.RaidSeen)
        {
            p.RaidSeen = logTime;
        }

        bool instanceChanged = ObserveInstanceLocked(p, m, logTime);
        if (SeenRegex().Match(m) is { Success: true } seen)
        {
            instanceChanged |= SeenLocked(seen.Groups["name"].Value, server, logTime);
        }

        return ObserveLinesLocked(owner, p, m, logTime) | instanceChanged;
    }

    private bool ObserveLinesLocked(string owner, Party p, string m, DateTime logTime)
    {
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
                EndRaid(p);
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

    private static string Key(string owner, string server) => owner + "|" + server;

    /// <summary>The parties of logs on <paramref name="server"/> (a server that isn't known, on either side, matches every one).</summary>
    private IEnumerable<Party> On(string server) =>
        _byOwner.Values.Where(p => server.Length == 0 || p.Server.Length == 0 || p.Server.Equals(server, StringComparison.OrdinalIgnoreCase));

    private Party Get(string owner, string server)
    {
        if (!_byOwner.TryGetValue(Key(owner, server), out Party? p))
        {
            p = new Party { Owner = owner, Server = server };
            if (_byOwner.Remove(Key(owner, string.Empty), out Party? old))
            {
                Restore(p, State(old)); // saved before servers were kept: it belongs to the first log of that name to go on
            }

            _byOwner[Key(owner, server)] = p;
        }

        return p;
    }

    /// <summary>
    /// A player (a pet's owner, not the pet) hit or swung at <paramref name="mob"/>. Outside a raid, a player who fought two different
    /// fights alongside a group within <see cref="ShareWindow"/> joins that group; one shared fight is only an assist.
    /// </summary>
    public void ObserveAttack(string attacker, string mob, DateTime logTime, string server = "")
    {
        if (string.IsNullOrEmpty(attacker) || string.IsNullOrEmpty(mob))
        {
            return;
        }

        bool changed = false;
        lock (_gate)
        {
            if (!_fights.TryGetValue(Key(mob, server), out Fight? fight) || logTime - fight.Last > FightGap || logTime < fight.Last - FightGap)
            {
                if (_fights.Count > 2000)
                {
                    foreach (string old in _fights.Where(f => logTime - f.Value.Last > FightGap).Select(f => f.Key).ToList())
                    {
                        _fights.Remove(old);
                    }
                }

                fight = new Fight { Id = ++_nextFight };
                _fights[Key(mob, server)] = fight;
            }

            if (logTime > fight.Last)
            {
                fight.Last = logTime;
            }

            changed |= SeenLocked(attacker, server, logTime);
            bool newHitter = fight.Hitters.Add(attacker);
            foreach (Party p in On(server))
            {
                if (!newHitter || !p.InGroup || InRaidNow(p, logTime))
                {
                    continue;
                }

                bool Inside(string n) => n.Equals(p.Owner, StringComparison.OrdinalIgnoreCase) || p.Group.Contains(n);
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
    public void ObserveHeal(string healer, string target, DateTime logTime, string server = "")
    {
        if (string.IsNullOrEmpty(healer) || string.IsNullOrEmpty(target) || healer.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool changed = false;
        lock (_gate)
        {
            changed |= SeenLocked(healer, server, logTime);
            foreach (Party p in On(server))
            {
                if (p.InGroup && !InRaidNow(p, logTime) && !healer.Equals(p.Owner, StringComparison.OrdinalIgnoreCase)
                    && (target.Equals(p.Owner, StringComparison.OrdinalIgnoreCase) || p.Group.Contains(target)))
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
    public bool IsMember(string name, DateTime logTime, string server = "")
    {
        lock (_gate)
        {
            foreach (Party p in On(server))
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
    public (bool Group, bool Raid) Membership(string name, DateTime logTime, string server = "")
    {
        bool group = false, raid = false;
        lock (_gate)
        {
            foreach (Party p in On(server))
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
            return _byOwner.Values.Select(State).ToList();
        }
    }

    private static PartyState State(Party p) => new()
    {
        Owner = p.Owner,
        Server = p.Server,
        InGroup = p.InGroup,
        Group = p.Group.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
        InRaid = p.InRaid,
        Raid = p.Raid.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
        RaidJoined = p.RaidJoined,
        RaidSeen = p.RaidSeen,
        Instance = p.Instance,
    };

    private static void Restore(Party p, PartyState s)
    {
        p.InGroup = s.InGroup;
        p.InRaid = s.InRaid;
        p.RaidJoined = s.RaidJoined;
        p.RaidSeen = s.RaidSeen;
        p.Instance = s.Instance && s.InRaid;
        p.Group.UnionWith(s.Group ?? new());
        p.Raid.UnionWith(s.Raid ?? new());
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

                string server = s.Server ?? string.Empty;
                var p = new Party { Owner = s.Owner, Server = server };
                Restore(p, s);
                _byOwner[Key(s.Owner, server)] = p;
                _known = true;
            }
        }
    }
}
