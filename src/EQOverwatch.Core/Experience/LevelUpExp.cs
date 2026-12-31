namespace EQOverwatch.Core.Experience;

/// <summary>
/// The experience line of a kill that gains a level. EQ writes "Welcome to level 51!" first and then the whole kill as a percent of the new
/// level, though most of it filled up the old one. This turns it back into a percent of the old level, and says how much of it was left over.
/// </summary>
public static class LevelUpExp
{
    /// <summary>The last level whose size the level-ups in real logs confirm.</summary>
    public const int LastKnown = 60;

    /// <summary>How far into the level the Priest of Discord puts a character that changes to a lower one.</summary>
    public const double PriestProgress = 25;

    /// <summary>The level-up's experience line comes in the same second; live lines can be read a little apart.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    /// <summary>All experience up to the end of a level: its cube, times a factor that grows with the level (checked against 600 level-ups).</summary>
    private static double Total(int level) => Math.Pow(level, 3) * level switch
    {
        <= 29 => 1.0,
        <= 34 => 1.1,
        <= 39 => 1.2,
        <= 44 => 1.3,
        <= 50 => 1.4,
        51 => 1.5,
        52 => 1.6,
        53 => 1.7,
        54 => 1.9,
        55 => 2.1,
        56 => 2.3,
        57 => 2.5,
        58 => 2.7,
        _ => 3.0,
    };

    /// <summary>The size of the level before <paramref name="newLevel"/> against its own (0.43 at 51), or null when not known.</summary>
    public static double? Ratio(int newLevel) =>
        newLevel is < 2 or > LastKnown ? null : (Total(newLevel - 1) - Total(newLevel - 2)) / (Total(newLevel) - Total(newLevel - 1));

    /// <summary>What the kill was worth at the level it was made at, or null when the levels' sizes are not known.</summary>
    public static double? AtOldLevel(double shown, int newLevel) => shown / Ratio(newLevel);

    /// <summary>
    /// How far into the new level the kill left the character. <paramref name="before"/> is the progress into the old level before the kill;
    /// without it, half of the kill is the closest guess.
    /// </summary>
    public static double Progress(double? before, double shown, int newLevel)
    {
        if (before is not { } had || shown <= 0)
        {
            return Math.Max(0, shown) / 2;
        }

        double worth = AtOldLevel(shown, newLevel) ?? shown;
        return shown * Math.Clamp((had + worth - 100) / worth, 0, 1);
    }
}
