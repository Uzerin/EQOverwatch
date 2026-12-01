using System.Globalization;

namespace EQOverwatch.Core.Tlp;

/// <summary>How a server's log name ("frostreaver") is shown: "Frostreaver".</summary>
public static class ServerNames
{
    /// <summary>The Drop Table's entry for every server with normal loot.</summary>
    public const string AllOthers = "others";

    /// <summary>"frostreaver" → "Frostreaver"; "others" → "All others"; a label that is already worded ("All servers") is kept.</summary>
    public static string Display(string? server)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            return string.Empty;
        }

        string name = server.Trim();
        if (name.Equals(AllOthers, StringComparison.OrdinalIgnoreCase))
        {
            return "All others";
        }

        if (name.Contains(' ') || name.Any(char.IsUpper))
        {
            return name;
        }

        return TlpServers.Find(name)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
    }
}
