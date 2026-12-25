using System.Globalization;

namespace EQOverwatch.Core.Tlp;

/// <summary>How a server's log name ("frostreaver") is shown: "Frostreaver".</summary>
public static class ServerNames
{
    /// <summary>The Drop Table's entry for every server with normal loot.</summary>
    public const string AllOthers = "others";

    /// <summary>The Drop Table's entry for the random loot servers.</summary>
    public const string RandomLoot = "random";

    /// <summary>"frostreaver" → "Frostreaver"; "others" → "Normal Loot Servers"; a label that is already worded ("All servers") is kept.</summary>
    public static string Display(string? server)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            return string.Empty;
        }

        string name = server.Trim();
        if (name.Equals(AllOthers, StringComparison.OrdinalIgnoreCase))
        {
            return "Normal Loot Servers";
        }

        if (name.Equals(RandomLoot, StringComparison.OrdinalIgnoreCase))
        {
            return "Random Loot Servers";
        }

        if (name.Contains(' ') || name.Any(char.IsUpper))
        {
            return name;
        }

        return TlpServers.Find(name)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
    }
}
