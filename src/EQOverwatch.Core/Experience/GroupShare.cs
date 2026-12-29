namespace EQOverwatch.Core.Experience;

/// <summary>
/// How a kill's experience is shared in a group, mercenaries included. Measured on 2026-12-28 with the same three characters and mobs of
/// the same levels: a level 77 mob gave 0.537% alone, 0.424% each for 2, 0.258% for 4 and 0.206% for 5 and for 6; a level 76 mob gave
/// 0.496% alone and 0.317% each for 3.
/// </summary>
public static class GroupShare
{
    /// <summary>A group this large or larger shares alike: the sixth member costs nothing.</summary>
    public const int Full = 5;

    /// <summary>What a kill in a full group is multiplied by to get its experience alone.</summary>
    public const double FullFactor = 0.537 / 0.206;

    /// <summary>What a kill's experience in a group of <paramref name="size"/> (you and mercenaries included) is multiplied by to get
    /// what it gives alone. A size that isn't known (0 or less) counts as a full group.</summary>
    public static double ToAlone(int size) => size switch
    {
        1 => 1,
        2 => 0.537 / 0.424,
        3 => 0.496 / 0.317,
        4 => 0.537 / 0.258,
        _ => FullFactor,
    };
}
