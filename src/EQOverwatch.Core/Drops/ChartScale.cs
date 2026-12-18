using System.Globalization;

namespace EQOverwatch.Core.Drops;

/// <summary>Round axis tops and short axis labels for the growth charts.</summary>
public static class ChartScale
{
    /// <summary>The smallest of 1, 2, 2.5, 5 times a power of ten at or above the value (5,300 → 10,000; 880 → 1,000; 0 → 1).</summary>
    public static double NiceTop(double value)
    {
        if (value <= 1)
        {
            return 1;
        }

        double power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (double step in new[] { 1, 2, 2.5, 5, 10 })
        {
            if (step * power >= value - 1e-9)
            {
                return step * power;
            }
        }

        return 10 * power;
    }

    /// <summary>"950", "1.5k", "12.5k", "2M": an axis label.</summary>
    public static string Compact(double value, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return value >= 1_000_000 ? (value / 1_000_000).ToString("0.#", culture) + "M"
            : value >= 1_000 ? (value / 1_000).ToString("0.#", culture) + "k"
            : value.ToString("0.#", culture);
    }
}
