using System.Globalization;
using System.Text.Json;

namespace EQOverwatch.Core.GameNotes;

/// <summary>One EverQuest server on the official status feed: its group (Live, Test, Beta), status (low/medium/high, locked, down) and how old the reading is.</summary>
public sealed record ServerStatus(string Name, string Group, string Status, int AgeSeconds)
{
    /// <summary>The address of Daybreak's public status feed for EverQuest.</summary>
    public const string FeedUrl = "https://census.daybreakgames.com/json/status/eq";

    /// <summary>Up (any population, or locked): only "down" (and an unknown word) is not.</summary>
    public bool IsUp => Status is "low" or "medium" or "high" or "locked";

    public string StatusText => Status switch
    {
        "low" or "medium" or "high" => "Up",
        "locked" => "Locked",
        "down" => "Down",
        "" => "Unknown",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Status),
    };

    public string Population => Status is "low" or "medium" or "high" ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Status) : "—";

    /// <summary>The name as letters only, lower case, without "(EU)" or "(RP)": "Cazic-Thule" is "cazicthule".</summary>
    public string Key => KeyOf(Name);

    /// <summary>
    /// True when one of the log server names is this server: logs use short names ("bertox", "cazic", "rathe", "antonius"), so a log
    /// name matches the start or end of the server's own.
    /// </summary>
    public bool IsOneOf(IEnumerable<string> logServers) => logServers.Select(KeyOf).Any(k => k.Length >= 3 && (Key == k
        || (k.Length >= 4 && (Key.StartsWith(k, StringComparison.Ordinal) || Key.EndsWith(k, StringComparison.Ordinal)))));

    public static string KeyOf(string name)
    {
        int paren = name.IndexOf('(', StringComparison.Ordinal);
        string s = paren > 0 ? name[..paren] : name;
        return new string(s.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());
    }

    /// <summary>Reads the feed's JSON: {"eq":{"Live":{"Agnarr":{"status":"low","ageSeconds":58,…},…},…}}. Live first, then the rest; names A–Z.</summary>
    public static IReadOnlyList<ServerStatus> Parse(string json)
    {
        var list = new List<ServerStatus>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("eq", out JsonElement eq) || eq.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The server status feed had no EverQuest servers.");
        }

        foreach (JsonProperty group in eq.EnumerateObject().Where(g => g.Value.ValueKind == JsonValueKind.Object))
        {
            foreach (JsonProperty server in group.Value.EnumerateObject().Where(s => s.Value.ValueKind == JsonValueKind.Object))
            {
                string status = server.Value.TryGetProperty("status", out JsonElement st) && st.ValueKind == JsonValueKind.String
                    ? (st.GetString() ?? string.Empty).Trim().ToLowerInvariant()
                    : string.Empty;
                int age = server.Value.TryGetProperty("ageSeconds", out JsonElement a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out int s) ? s : 0;
                list.Add(new ServerStatus(server.Name.Trim(), group.Name.Trim(), status, age));
            }
        }

        if (list.Count == 0)
        {
            throw new InvalidDataException("The server status feed had no EverQuest servers.");
        }

        return list.OrderBy(s => s.Group == "Live" ? 0 : 1).ThenBy(s => s.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The servers of <paramref name="mine"/> (log server names such as "frostreaver") that went down or came back up between two readings.
    /// Nothing on the first reading.
    /// </summary>
    public static IReadOnlyList<(ServerStatus Server, bool CameUp)> Changes(IReadOnlyList<ServerStatus>? before, IReadOnlyList<ServerStatus> now,
        IEnumerable<string> mine)
    {
        if (before is null || before.Count == 0)
        {
            return Array.Empty<(ServerStatus, bool)>();
        }

        string[] logs = mine.ToArray();
        var was = before.GroupBy(s => s.Group + "|" + s.Name).ToDictionary(g => g.Key, g => g.First());
        var list = new List<(ServerStatus, bool)>();
        foreach (ServerStatus s in now.Where(s => s.IsOneOf(logs)))
        {
            if (was.TryGetValue(s.Group + "|" + s.Name, out ServerStatus? old) && old.IsUp != s.IsUp && s.Status.Length > 0 && old.Status.Length > 0)
            {
                list.Add((s, s.IsUp));
            }
        }

        return list;
    }
}
