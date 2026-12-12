using System.Globalization;
using System.Text.Json;

namespace EQOverwatch.Core.Drops;

/// <summary>One server's (or "others", the pooled normal-loot servers') community counts.</summary>
public sealed record CommunityServer(string Server, int PlayersToday, int PlayersEver, long Kills, long Drops, int Items, long LevelingHours);

/// <summary>EQ Overwatch community counts from the sharing service (no names or ids).</summary>
public sealed record CommunityStats(
    int PlayersToday, int PlayersWeek, int PlayersEver, string Since, long Kills, long Drops, int Items, long LevelingHours,
    long Downloads, int Releases, string Latest, string LatestDate, IReadOnlyList<CommunityServer> Servers)
{
    /// <summary>Reads the service's <c>v1/community</c> answer.</summary>
    public static CommunityStats Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        var servers = new List<CommunityServer>();
        if (root.TryGetProperty("servers", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement row in list.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object && Text(row, "s") is { Length: > 0 } server)
                {
                    servers.Add(new CommunityServer(server, (int)Num(row, "today"), (int)Num(row, "ever"), Num(row, "k"), Num(row, "d"),
                        (int)Num(row, "i"), Num(row, "h")));
                }
            }
        }

        return new CommunityStats((int)Num(root, "today"), (int)Num(root, "week"), (int)Num(root, "ever"), Text(root, "since"),
            Num(root, "k"), Num(root, "d"), (int)Num(root, "i"), Num(root, "h"), Num(root, "downloads"), (int)Num(root, "releases"),
            Text(root, "latest"), Text(root, "latestDate"), servers);
    }

    /// <summary>A "yyyy-MM-dd" day as "Oct 3, 2026", or the text as it is.</summary>
    public static string Day(string day) =>
        DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
            ? d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
            : day;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
