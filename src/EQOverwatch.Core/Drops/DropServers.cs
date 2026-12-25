using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Drops;

/// <summary>How a server's drops join the drop table every server but the random loot ones shares.</summary>
public enum LootKind
{
    /// <summary>Test, Beta and other games' servers: never shared.</summary>
    Unsupported,

    /// <summary>Drops as often as usual: these servers together are Normal Loot Servers.</summary>
    Normal,

    /// <summary>Double or personal loot, or Resource Hunter: the same items, but its rates are only its own.</summary>
    Bonus,

    /// <summary>Random loot: these servers together are Random Loot Servers, and share nothing with the others.</summary>
    Random,
}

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

    private static readonly HashSet<string> RandomLoot = new(StringComparer.OrdinalIgnoreCase) { "frostreaver", "mischief", "teek" };

    // Its rules have a small loot bonus, but as many of its kills drop each item as on servers with none.
    private static readonly HashSet<string> NormalRates = new(StringComparer.OrdinalIgnoreCase) { "oakwynd" };

    /// <summary>How drops on <paramref name="server"/> (a log name) work. The drops service has the same groups.</summary>
    public static LootKind Kind(string? server)
    {
        if (!CanShare(server))
        {
            return LootKind.Unsupported;
        }

        string name = server!.Trim();
        return RandomLoot.Contains(name) ? LootKind.Random
            : NormalRates.Contains(name) ? LootKind.Normal
            : TlpServers.Find(name)?.PlainLoot ?? true ? LootKind.Normal : LootKind.Bonus;
    }

    /// <summary>Every live and TLP server (log names).</summary>
    public static IReadOnlyCollection<string> All => Shared;

    /// <summary>True when drops on <paramref name="server"/> (a log name) may be shared and pooled.</summary>
    public static bool CanShare(string? server) => server is not null && Shared.Contains(server.Trim());
}
