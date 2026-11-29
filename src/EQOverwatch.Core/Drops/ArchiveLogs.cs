using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Drops;

/// <summary>
/// Archived EverQuest logs kept in an "Archive" folder next to the live logs ("2024-09Sep-23Mon-[11]eqlog_Stack_teek.txt",
/// "eqlog_Ream_oakwynd-20231212_81116188-1.txt", "-20231224_72981797archive_eqlog_Ream_mischief.txt"). They are read once for drops
/// only (never watched live); the character and server come from the eqlog_&lt;Character&gt;_&lt;server&gt; part of the name.
/// </summary>
public static partial class ArchiveLogs
{
    public const string FolderName = "Archive";

    [GeneratedRegex(@"eqlog_(?<c>[A-Za-z]+)_(?<s>[A-Za-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamePart();

    /// <summary>The character and server of an archived log's file name, or null when the name has no eqlog_ part.</summary>
    public static (string Character, string Server)? Parse(string fileName)
    {
        Match m = NamePart().Match(fileName);
        return m.Success ? (m.Groups["c"].Value, m.Groups["s"].Value.ToLowerInvariant()) : null;
    }

    /// <summary>
    /// Every non-empty archived log in the Archive folder of each of <paramref name="logFolders"/> whose drops may be shared (EverQuest
    /// live and TLP servers only), oldest name first.
    /// </summary>
    public static IReadOnlyList<(string Path, string Character, string Server)> Find(IEnumerable<string> logFolders)
    {
        var found = new List<(string, string, string)>();
        foreach (string folder in logFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string archive = Path.Combine(folder, FolderName);
            if (!Directory.Exists(archive))
            {
                continue;
            }

            try
            {
                foreach (string path in Directory.EnumerateFiles(archive, "*.txt", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if (Parse(Path.GetFileName(path)) is { } who && DropServers.CanShare(who.Server) && new FileInfo(path).Length > 0)
                    {
                        found.Add((path, who.Character, who.Server));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // an unreadable folder is skipped
            }
        }

        return found;
    }
}
