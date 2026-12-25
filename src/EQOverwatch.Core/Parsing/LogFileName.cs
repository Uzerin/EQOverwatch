using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Parsing;

/// <summary>Extracts character and server from <c>eqlog_&lt;Character&gt;_&lt;Server&gt;.txt</c>.</summary>
public static partial class LogFileName
{
    // Character names never contain '_', so the first underscore after the prefix ends the name.
    [GeneratedRegex(@"^eqlog_(?<character>[^_]+)_(?<server>.+)\.txt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileNameRegex();

    // What Windows and browsers add to the name of a second copy of a file.
    [GeneratedRegex(@"( - Copy)?( ?\(\d+\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyMark();

    /// <summary>True for the "server" in a copied log's name ("oakwynd (1)", "oakwynd - Copy").</summary>
    public static bool IsCopyOfServer(string? server) => server is { Length: > 0 } && CopyMark().Match(server).Length > 0;

    /// <summary>True for a copied log ("eqlog_Ream_oakwynd (1).txt"): it holds the same lines as the real one and is not read.</summary>
    public static bool IsCopy(string pathOrFileName)
    {
        Match match = FileNameRegex().Match(Path.GetFileName(pathOrFileName));
        return match.Success && IsCopyOfServer(match.Groups["server"].Value);
    }

    /// <summary>True for a copied log with the real one next to it.</summary>
    public static bool IsCopyBesideOriginal(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return IsCopy(path) && File.Exists(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, CopyMark().Replace(name, string.Empty, 1) + Path.GetExtension(path)));
    }

    /// <summary>False for a copied log (<see cref="IsCopy"/>) and for names that aren't a character's log.</summary>
    public static bool TryParse(string pathOrFileName, out string character, out string server)
    {
        character = string.Empty;
        server = string.Empty;

        string fileName = Path.GetFileName(pathOrFileName);
        Match match = FileNameRegex().Match(fileName);
        if (!match.Success || IsCopyOfServer(match.Groups["server"].Value))
        {
            return false;
        }

        character = match.Groups["character"].Value;
        server = match.Groups["server"].Value;
        return true;
    }

    /// <summary>False for what a copied log leaves in place of a server ("oakwynd (1)"), which the sharing service refuses.</summary>
    public static bool IsServerName(string? server) =>
        server is { Length: >= 2 and <= 32 } && server.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>Character name from the file name, or the bare file name when it doesn't follow the EQ convention.</summary>
    public static string GetCharacterName(string pathOrFileName) =>
        TryParse(pathOrFileName, out string character, out _)
            ? character
            : Path.GetFileNameWithoutExtension(pathOrFileName);
}
