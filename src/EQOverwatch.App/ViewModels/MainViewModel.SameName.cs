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
}
