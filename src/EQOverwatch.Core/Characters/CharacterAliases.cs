using System.Collections.Concurrent;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Characters;

/// <summary>
/// "Same As" links from the Characters tab: a log under another name (an archived copy given a new name, say) that is really another
/// character on the same server. History read from such a log counts for that character.
/// </summary>
public static class CharacterAliases
{
    private static readonly ConcurrentDictionary<string, string> Links = new(StringComparer.OrdinalIgnoreCase);

    private static string Key(string character, string server) => character + "|" + server;

    /// <summary>Replaces every link: each entry is a character and server and the character it is the same as.</summary>
    public static void Set(IEnumerable<(string Character, string Server, string SameAs)> links)
    {
        Links.Clear();
        foreach ((string character, string server, string sameAs) in links)
        {
            if (sameAs.Length > 0 && !sameAs.Equals(character, StringComparison.OrdinalIgnoreCase))
            {
                Links[Key(character, server)] = sameAs;
            }
        }
    }

    /// <summary>The character <paramref name="character"/> is the same as (following links), or itself.</summary>
    public static string Resolve(string character, string server)
    {
        string name = character;
        for (int hops = 0; hops < 8 && Links.TryGetValue(Key(name, server), out string? next); hops++)
        {
            name = next;
        }

        return name;
    }

    /// <summary>The character a log's lines belong to: the name in its file name, or the character it is linked to.</summary>
    public static string ForLog(string path) =>
        LogFileName.TryParse(path, out string character, out string server) ? Resolve(character, server) : LogFileName.GetCharacterName(path);
}
