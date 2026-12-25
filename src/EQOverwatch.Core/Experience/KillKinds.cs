using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Experience;

/// <summary>
/// Whether a killed mob was one of the "relatively weak" ones, from the last /consider of it on any of your characters. A weak mob gives
/// half the experience of a normal one at the same level, and one name (a gray wolf) can be both. Not thread-safe on its own.
/// </summary>
public sealed class KillKinds
{
    /// <summary>A /consider older than this says nothing about the next kill of that name.</summary>
    public static readonly TimeSpan ConLasts = TimeSpan.FromMinutes(5);

    /// <summary>Your characters' logs write the same kill within this long of each other.</summary>
    public static readonly TimeSpan SameKill = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, (string Mob, DateTime Time)> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(bool Weak, DateTime Time)>> _cons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenWeak = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<KillSeen> _kills = new();

    private sealed record KillSeen(string Mob, DateTime Time, bool? Weak)
    {
        public HashSet<string> Logs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Told { get; set; }
    }

    /// <summary>Reads a log line: a /consider, or the line after one ("This creature looks relatively weak.", or anything else).</summary>
    public void OnLine(string log, string server, ReadOnlySpan<char> message, DateTime time)
    {
        if (_open.Count > 0 && _open.Remove(log, out (string Mob, DateTime Time) con))
        {
            bool weak = ConLineParser.Strength(message) == MobTraits.Weak;
            if (weak)
            {
                _seenWeak.Add(con.Mob);
            }

            if (!_cons.TryGetValue(con.Mob, out List<(bool, DateTime)>? cons))
            {
                _cons[con.Mob] = cons = new List<(bool, DateTime)>();
            }

            cons.Add((weak, con.Time));
        }

        if (ConLineParser.TryParse(message, out string mob, out _))
        {
            _open[log] = (server + "|" + mob, time);
        }
    }

    /// <summary>True once a line called this mob weak.</summary>
    public bool SeenWeak(string server, string mob) => _seenWeak.Contains(server + "|" + mob);

    /// <summary>
    /// A kill in one character's log: weak, normal, or null when no recent /consider tells (or they disagree). The same kill in another
    /// character's log gets the same answer; <paramref name="told"/> is true when this kill has already been told about.
    /// </summary>
    public bool? Kill(string log, string server, string mob, DateTime time, out Action markTold, out bool told)
    {
        string name = server + "|" + mob;
        _kills.RemoveAll(k => (time - k.Time).Duration() > SameKill);
        KillSeen? kill = _kills.FirstOrDefault(k => k.Mob.Equals(name, StringComparison.OrdinalIgnoreCase) && !k.Logs.Contains(log));
        if (kill is null)
        {
            bool? weak = null;
            if (_cons.Remove(name, out List<(bool Weak, DateTime Time)>? cons))
            {
                List<bool> kinds = cons.Where(c => time - c.Time <= ConLasts).Select(c => c.Weak).Distinct().ToList();
                weak = kinds.Count == 1 ? kinds[0] : null;
            }

            _kills.Add(kill = new KillSeen(name, time, weak));
        }

        kill.Logs.Add(log);
        told = kill.Told;
        KillSeen seen = kill;
        markTold = () => seen.Told = true;
        return kill.Weak;
    }
}
