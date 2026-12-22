namespace EQOverwatch.Core.Firsts;

/// <summary>The names a mob goes by for the raid boss lists: "The Fabled Trakanon" counts as Trakanon does.</summary>
public static class RaidBossNames
{
    private const string Fabled = "The Fabled ";

    /// <summary>Fabled mobs whose normal version is named in another way.</summary>
    private static readonly Dictionary<string, string> Special = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Warlord, Rallos Zek"] = "Rallos Zek the Warlord",
        ["Cazic Thule"] = "Cazic-Thule",
        ["Terris Thule"] = "Terris-Thule",
    };

    public static bool IsFabled(string mob) => mob.AsSpan().Trim().StartsWith(Fabled, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The mob's own name first; for a Fabled mob, then the names its normal version can have (with or without a comma, "The", "a" or
    /// "an": "The Fabled Fennin Ro, The Tyrant of Fire" is "Fennin Ro the Tyrant of Fire").
    /// </summary>
    public static IReadOnlyList<string> Of(string mob)
    {
        string name = mob.Trim();
        if (!IsFabled(name) || name[Fabled.Length..].Trim() is not { Length: > 0 } normal)
        {
            return [name];
        }

        var names = new List<string> { name, normal };
        if (Special.TryGetValue(normal, out string? special))
        {
            names.Add(special);
        }

        if (normal.Contains(',', StringComparison.Ordinal))
        {
            names.Add(normal.Replace(",", string.Empty, StringComparison.Ordinal));
        }

        names.Add("The " + normal);
        names.Add("a " + normal);
        names.Add("an " + normal);
        return names;
    }
}
