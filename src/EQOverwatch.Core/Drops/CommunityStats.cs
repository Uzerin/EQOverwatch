using System.Globalization;
using System.Text.Json;

namespace EQOverwatch.Core.Drops;

/// <summary>One server's (or "others", the pooled normal-loot servers') community counts.</summary>
public sealed record CommunityServer(string Server, int PlayersToday, int PlayersEver, long Kills, long Drops, int Items, long LevelingHours)
{
    /// <summary>Task completions shared (0 from a service before 1.25.4).</summary>
    public long Tasks { get; init; }
}

/// <summary>One week of the Community growth chart: kills that week and players all time by its end.</summary>
public sealed record CommunityWeek(string Start, long Kills, int Players)
{
    /// <summary>A week's first day as 12/21/26 ("2026-12-21" from the service).</summary>
    public static string ShortDay(string day) =>
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d.ToString("M/d/yy", CultureInfo.InvariantCulture) : day;
}

/// <summary>EQ Overwatch community counts from the sharing service (no names or ids).</summary>
public sealed record CommunityStats(
    int PlayersToday, int PlayersWeek, int PlayersEver, string Since, long Kills, long Drops, int Items, long LevelingHours,
    long Downloads, int Releases, string Latest, string LatestDate, IReadOnlyList<CommunityServer> Servers)
{
    /// <summary>Task completions shared (0 from a service before 1.25.4).</summary>
    public long Tasks { get; init; }

    /// <summary>Installer and zip downloads of the latest version (null from a service before 1.33.1).</summary>
    public int? LatestDownloads { get; init; }

    /// <summary>Platinum everyone looted, in copper.</summary>
    public long Copper { get; init; }

    /// <summary>Raid boss kills shared for Server First, all time and in the last 7 days.</summary>
    public int RaidKills { get; init; }

    public int RaidKillsWeek { get; init; }

    /// <summary>This week (since Monday at midnight Pacific): kills, raid bosses and new players.</summary>
    public long WeekKills { get; init; }

    public int WeekRaids { get; init; }

    public int WeekNewPlayers { get; init; }

    /// <summary>Players first seen in the last 30 days.</summary>
    public int NewPlayers30 { get; init; }

    /// <summary>The service's answer as it came, for the phone view's Community tab (drawn by the shared Phone/PhoneCommunity.js).</summary>
    public string Raw { get; init; } = "{}";

    /// <summary>Kills by hour of the week in UTC: 168 counts, Sunday 0:00 first (empty from an older service).</summary>
    public IReadOnlyList<long> HeatUtc { get; init; } = Array.Empty<long>();

    /// <summary>Weeks since the first install, oldest first.</summary>
    public IReadOnlyList<CommunityWeek> Growth { get; init; } = Array.Empty<CommunityWeek>();

    /// <summary>
    /// The heat map in local time: 7 rows (Monday first) of 24 hours, moved by <paramref name="offset"/> (local minus UTC, whole hours).
    /// </summary>
    public long[,] HeatLocal(TimeSpan offset)
    {
        var grid = new long[7, 24];
        if (HeatUtc.Count != 168)
        {
            return grid;
        }

        int shift = (int)Math.Round(offset.TotalHours);
        for (int utc = 0; utc < 168; utc++)
        {
            int local = ((utc + shift) % 168 + 168) % 168; // hour of the week, Sunday 0:00 first
            int dayOfWeek = local / 24;                     // 0 = Sunday
            int row = (dayOfWeek + 6) % 7;                  // Monday first
            grid[row, local % 24] += HeatUtc[utc];
        }

        return grid;
    }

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
                        (int)Num(row, "i"), Num(row, "h")) { Tasks = Num(row, "t") });
                }
            }
        }

        var heat = new List<long>();
        if (root.TryGetProperty("heat", out JsonElement h) && h.ValueKind == JsonValueKind.Array)
        {
            heat.AddRange(h.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out long n) ? n : 0));
        }

        var growth = new List<CommunityWeek>();
        if (root.TryGetProperty("growth", out JsonElement g) && g.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement w in g.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.Object))
            {
                growth.Add(new CommunityWeek(Text(w, "w"), Num(w, "k"), (int)Num(w, "p")));
            }
        }

        return new CommunityStats((int)Num(root, "today"), (int)Num(root, "week"), (int)Num(root, "ever"), Text(root, "since"),
            Num(root, "k"), Num(root, "d"), (int)Num(root, "i"), Num(root, "h"), Num(root, "downloads"), (int)Num(root, "releases"),
            Text(root, "latest"), Text(root, "latestDate"), servers)
        {
            Tasks = Num(root, "t"),
            LatestDownloads = root.TryGetProperty("latestDownloads", out _) ? (int)Num(root, "latestDownloads") : null,
            Copper = Num(root, "copper"),
            RaidKills = (int)Num(root, "raids"),
            RaidKillsWeek = (int)Num(root, "raidsWeek"),
            WeekKills = Num(root, "weekKills"),
            WeekRaids = (int)Num(root, "weekRaids"),
            WeekNewPlayers = (int)Num(root, "weekNew"),
            NewPlayers30 = (int)Num(root, "new30"),
            Raw = json,
            HeatUtc = heat.Count == 168 ? heat : Array.Empty<long>(),
            Growth = growth,
        };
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
