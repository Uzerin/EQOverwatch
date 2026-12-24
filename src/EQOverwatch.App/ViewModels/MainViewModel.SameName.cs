using EQOverwatch.Core.Models;

namespace EQOverwatch.App.ViewModels;

// Character names repeat across servers (Ream on Frostreaver and on Vaniki), so a character is found by name and server.
public sealed partial class MainViewModel
{
    /// <summary>
    /// The watched log of a character: on the given server, or with no server the one played most recently (names can be on several
    /// servers). Null when none matches.
    /// </summary>
    private WatchedLogConfig? LogNamed(string name, string? server = null) =>
        Logs.Where(l => l.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(server) || l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(l => _pipeline.Activity.LastLineOn(l.CharacterName, l.ServerName))
            .FirstOrDefault();

    /// <summary>
    /// How characters are named in a list: "Stackprime", or "Stackprime (Vaniki)" while every server is shown and the name is on more
    /// than one.
    /// </summary>
    private sealed class CharacterLabels(IReadOnlySet<string> onSeveral)
    {
        public string Of(string name, string? server) =>
            !string.IsNullOrEmpty(server) && onSeveral.Contains(name) ? $"{name} ({Core.Tlp.ServerNames.Display(server)})" : name;
    }

    private CharacterLabels LabelsFor(IEnumerable<(string Name, string Server)> listed) => new(
        ToolsServerFilter is not null
            ? new HashSet<string>()
            : Logs.Select(l => (Name: l.CharacterName, Server: l.ServerName ?? string.Empty)).Concat(listed)
                .Where(c => c.Server.Length > 0)
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(c => c.Server).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>The lists by character that show the server picked at the top: tells, sessions, hours played, dings and Log Search.</summary>
    private void RebuildCharacterLists()
    {
        RebuildTells();
        RebuildSessions();
        RebuildPlaytime();
        if (LogSearchCharacters.Count > 1)
        {
            RefreshLogSearchCharacters();
        }
    }
}
