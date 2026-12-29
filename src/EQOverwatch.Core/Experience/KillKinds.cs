using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Experience;

/// <summary>
/// A killed mob's level and whether it was one of the "relatively weak" ones, from the last /consider of it on any of your characters. A
/// weak mob gives half the experience of a normal one at the same level, and one name (a gray wolf) can be both. Not thread-safe on its own.
/// </summary>
public sealed class KillKinds
{
    /// <summary>A /consider older than this says nothing about the next kill of that name.</summary>
    public static readonly TimeSpan ConLasts = TimeSpan.FromMinutes(5);

    /// <summary>Your characters' logs write the same kill within this long of each other.</summary>
    public static readonly TimeSpan SameKill = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, (string Mob, int Level, bool Rare, DateTime Time)> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(bool Weak, bool Special, int Level, DateTime Time)>> _cons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<KillSeen> _kills = new();
    private KillSeen? _last;

    private sealed record KillSeen(string Mob, DateTime Time, (int Level, bool Weak)? Kind)
    {
        /// <summary>Rare or a raid mob: worth more than a normal mob of its level.</summary>
        public bool Special { get; init; }

        /// <summary>The character levels this kill was counted at.</summary>
        public HashSet<int> Levels { get; } = new();

        public HashSet<string> Logs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Told { get; set; }
    }

    /// <summary>Reads a log line: a /consider, or the line after one ("This creature looks relatively weak.", or anything else).</summary>
    public void OnLine(string log, string server, ReadOnlySpan<char> message, DateTime time)
    {
        if (_open.Count > 0 && _open.Remove(log, out (string Mob, int Level, bool Rare, DateTime Time) con))
        {
            MobTraits strength = ConLineParser.Strength(message);
            if (!_cons.TryGetValue(con.Mob, out List<(bool, bool, int, DateTime)>? cons))
            {
                _cons[con.Mob] = cons = new List<(bool, bool, int, DateTime)>();
            }

            cons.Add((strength == MobTraits.Weak, con.Rare || strength == MobTraits.Raid, con.Level, con.Time));
        }

        if (ConLineParser.TryParse(message, out string mob, out int level, out bool rare))
        {
            _open[log] = (server + "|" + mob, level, rare, time);
        }
    }

    /// <summary>
    /// A kill in one character's log: the mob's level and whether it was weak, or null when no recent /consider tells (or they disagree). The same kill in another
    /// character's log gets the same answer; <paramref name="told"/> is true when this kill has already been told about.
    /// </summary>
    public (int Level, bool Weak)? Kill(string log, string server, string mob, DateTime time, out Action markTold, out bool told)
    {
        string name = server + "|" + mob;
        _kills.RemoveAll(k => (time - k.Time).Duration() > SameKill);
        KillSeen? kill = _kills.FirstOrDefault(k => k.Mob.Equals(name, StringComparison.OrdinalIgnoreCase) && !k.Logs.Contains(log));
        if (kill is null)
        {
            (int, bool)? kind = null;
            bool special = false;
            if (_cons.Remove(name, out List<(bool Weak, bool Special, int Level, DateTime Time)>? cons))
            {
                // A kill can be told about a moment later, when the next mob of that name was already conned: that con is the next kill's.
                List<(bool Weak, bool Special, int Level, DateTime Time)> next = cons.Where(c => c.Time > time).ToList();
                if (next.Count > 0)
                {
                    _cons[name] = next;
                    cons = cons.Where(c => c.Time <= time).ToList();
                }

                List<(int, bool)> kinds = cons.Where(c => time - c.Time <= ConLasts).Select(c => (c.Level, c.Weak)).Distinct().ToList();
                kind = kinds.Count == 1 ? kinds[0] : null;
                special = cons.Any(c => c.Special);
            }

            _kills.Add(kill = new KillSeen(name, time, kind) { Special = special });
        }

        _last = kill;
        kill.Logs.Add(log);
        told = kill.Told;
        KillSeen seen = kill;
        markTold = () => seen.Told = true;
        return kill.Kind;
    }

    /// <summary>
    /// True for a kill <see cref="Kill"/> just looked at when it says what a normal mob of its level gives (not a weak, rare or raid mob),
    /// once per character level however many of your characters logged it.
    /// </summary>
    public bool CountOnce(string server, string mob, DateTime time, int characterLevel)
    {
        string name = server + "|" + mob;
        return _last is { Kind: (_, false), Special: false } kill && kill.Mob.Equals(name, StringComparison.OrdinalIgnoreCase)
            && (time - kill.Time).Duration() <= SameKill && kill.Levels.Add(characterLevel);
    }
}
