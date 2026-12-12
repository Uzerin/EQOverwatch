namespace EQOverwatch.Core.Drops;

/// <summary>
/// The EverQuest live and TLP servers by their log names (eqlog_&lt;Character&gt;_&lt;server&gt;.txt). Only these share and pool drops:
/// Test, Beta and other games' servers (such as EverQuest Legends) keep their drops to themselves. The drops service has the same list.
/// </summary>
public static class DropServers
{
    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        "agnarr", "antonius", "aradune", "bertox", "bristle", "cazic", "drinal", "erollisi", "fangbreaker", "firiona", "frostreaver",
        "lethar", "luclin", "mischief", "oakwynd", "povar", "rathe", "teek", "tormax", "tunare", "vaniki", "vox", "xegony", "yelinak", "zek",
    };

    /// <summary>Every live and TLP server (log names).</summary>
    public static IReadOnlyCollection<string> All => Shared;

    /// <summary>True when drops on <paramref name="server"/> (a log name) may be shared and pooled.</summary>
    public static bool CanShare(string? server) => server is not null && Shared.Contains(server.Trim());
}
