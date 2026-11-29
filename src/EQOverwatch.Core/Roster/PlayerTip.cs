namespace EQOverwatch.Core.Roster;

/// <summary>The tooltip on a player's name in the fight and loot tables: "Quillwick · 65 Magician · &lt;Quiet Lantern&gt;".</summary>
public static class PlayerTip
{
    /// <summary>The tip for <paramref name="name"/> (the first word of the cell), or null when nothing is known about the player.</summary>
    public static string? Text(PlayerRoster roster, GuildBook guilds, string? name)
    {
        string player = (name ?? string.Empty).Trim();
        int space = player.IndexOfAny(new[] { ' ', '(' });
        if (space > 0)
        {
            player = player[..space];
        }

        if (player.Length < 2 || !player.All(char.IsLetter))
        {
            return null;
        }

        string server = roster.GetLatestServer(player);
        string cls = roster.GetClass(player, server);
        int level = roster.GetLevel(player, server);
        string guild = guilds.Get(player, server);
        if (cls.Length == 0 && level == 0 && guild.Length == 0)
        {
            return null;
        }

        var parts = new List<string> { player };
        string who = string.Join(" ", new[] { level > 0 ? level.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty, cls }
            .Where(s => s.Length > 0));
        if (who.Length > 0)
        {
            parts.Add(who);
        }

        if (guild.Length > 0)
        {
            parts.Add("<" + guild + ">");
        }

        return string.Join(" · ", parts);
    }
}
