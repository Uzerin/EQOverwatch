namespace EQOverwatch.Core.Settings;

/// <summary>Reads settings from EverQuest's own <c>eqclient.ini</c> (never writes it).</summary>
public static class EqClientIni
{
    /// <summary>
    /// The game's log write interval in seconds (<c>LogInterval=</c>, set in game with <c>/loginterval</c>), or null when the folder or the
    /// line is missing (the game then waits one second between writes).
    /// </summary>
    public static int? LogInterval(string? eqFolder)
    {
        if (string.IsNullOrWhiteSpace(eqFolder))
        {
            return null;
        }

        string path = Path.Combine(eqFolder, "eqclient.ini");
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return ParseLogInterval(File.ReadLines(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The value of the last <c>LogInterval=</c> line, or null without one.</summary>
    public static int? ParseLogInterval(IEnumerable<string> lines)
    {
        int? value = null;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("LogInterval=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line["LogInterval=".Length..].Trim(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int seconds))
            {
                value = seconds;
            }
        }

        return value;
    }
}
