using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Drops;

/// <summary>How a server's drops join the drop table every server but the random loot ones shares.</summary>
public enum LootKind
{
    /// <summary>Test, Beta and other games' servers: never shared.</summary>
    Unsupported,

    /// <summary>No loot bonus of any kind: its kills and drops make the normal rates.</summary>
    Normal,

    /// <summary>Every drop is doubled (Vaniki): it counts toward the normal rates with each drop as half.</summary>
    Doubled,

    /// <summary>A loot bonus, Resource Hunter or personal loot: the same items, but its rates are only its own.</summary>
    Bonus,

    /// <summary>Random loot: its table is its own, nothing is shared either way.</summary>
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

    private static readonly HashSet<string> DoubledLoot = new(StringComparer.OrdinalIgnoreCase) { "vaniki" };

    /// <summary>How drops on <paramref name="server"/> (a log name) work. The drops service has the same groups.</summary>
    public static LootKind Kind(string? server)
    {
        if (!CanShare(server))
        {
            return LootKind.Unsupported;
        }

        string name = server!.Trim();
        return RandomLoot.Contains(name) ? LootKind.Random
            : DoubledLoot.Contains(name) ? LootKind.Doubled
            : TlpServers.Find(name)?.PlainLoot ?? true ? LootKind.Normal : LootKind.Bonus;
    }

    /// <summary>Every live and TLP server (log names).</summary>
    public static IReadOnlyCollection<string> All => Shared;

    /// <summary>True when drops on <paramref name="server"/> (a log name) may be shared and pooled.</summary>
    public static bool CanShare(string? server) => server is not null && Shared.Contains(server.Trim());
}
