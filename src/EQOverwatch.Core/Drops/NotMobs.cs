using System.Security.Cryptography;
using System.Text;
using EQOverwatch.Core.Maps;

namespace EQOverwatch.Core.Drops;

/// <summary>
/// Players and pets that show up as "killed mobs" in the shared drop table (a player or pet dying). A name counts when a /who, guild
/// roster or raid dump showed it as a player; or, for a one-word name that is no known spawn and never dropped anything, when it was
/// seen as a pet or dealing damage to a mob (charmed mobs do that too, which is why those need the extra checks).
/// </summary>
public static class NotMobs
{
    private static readonly Lazy<HashSet<string>> Spawns = new(() =>
        SpawnLocations.Zones.SelectMany(z => z.Mobs).Select(m => Clean(m.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>The names in <paramref name="mobs"/> that are players or pets.</summary>
    public static IReadOnlyList<string> Find(IEnumerable<(string Mob, bool HasDrops)> mobs, Func<string, bool> isPlayer,
        Func<string, bool> isPetOrAttacker, Func<string, bool>? isSpawn = null)
    {
        isSpawn ??= name => Spawns.Value.Contains(Clean(name));
        var found = new List<string>();
        foreach ((string mob, bool hasDrops) in mobs)
        {
            string name = mob.Trim();
            if (name.Length < 3 || hasDrops || name.Contains(' ') || !name.All(char.IsLetter))
            {
                continue; // players and pets have one-word names and never drop loot
            }

            if (isPlayer(name) || (isPetOrAttacker(name) && !isSpawn(name)))
            {
                found.Add(name);
            }
        }

        return found;
    }

    /// <summary>What the service is told: SHA-256 of the lower-case name, so names themselves are not sent.</summary>
    public static string Hash(string name) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant()))).ToLowerInvariant();

    private static string Clean(string name) => name.Replace('_', ' ').Trim();
}
