using System.Collections.ObjectModel;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

// The server boxes on the tabs (Drop Table, Drop export, Server Firsts, Server Class Ranking, Leveling, Resource Hunter) follow the Server
// box in the top bar until one is picked by hand; that one keeps its server until the app closes, logins
// included (nothing is saved).
public sealed partial class MainViewModel
{
    private readonly HashSet<string> _serverPickedByHand = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tab's server box was picked by hand (Drop, DropExport, Firsts, Ranking, Leveling, Resource): it stops following the top bar.</summary>
    public void MarkServerPickedByHand(string picker) => _serverPickedByHand.Add(picker);

    /// <summary>True when the tab's server box was picked by hand this session (for tests).</summary>
    public bool IsServerPickedByHand(string picker) => _serverPickedByHand.Contains(picker);

    /// <summary>
    /// Every tick: the tabs' server boxes not picked by hand take the top bar's server (with All servers only the ranking follows, as it
    /// has an All servers choice).
    /// </summary>
    private void FollowTopServer()
    {
        string? top = SelectedToolsServer;
        if (top is null)
        {
            return;
        }

        if (top == AllServers)
        {
            Follow("Ranking", RankingServers, top, SelectedRankingServer, v => SelectedRankingServer = v);
            return;
        }

        Follow("Drop", DropServers, DropServerKey(top), SelectedDropServer, v => SelectedDropServer = v);
        Follow("DropExport", DropExportServers, top, DropExportServer, v => DropExportServer = v);
        Follow("Firsts", FirstsServers, top, SelectedFirstsServer, v => SelectedFirstsServer = v);
        Follow("Ranking", RankingServers, top, SelectedRankingServer, v => SelectedRankingServer = v);
        Follow("Leveling", LevelingServers, top, SelectedLevelingServer, v => SelectedLevelingServer = v);
        FollowResource(top);
    }

    /// <summary>Sets one box to the top bar's server when it isn't picked by hand and has that server. True when it changed.</summary>
    private bool Follow(string picker, IEnumerable<string> choices, string server, string? current, Action<string> set)
    {
        if (_serverPickedByHand.Contains(picker))
        {
            return false;
        }

        string? match;
        try
        {
            match = choices.ToArray().FirstOrDefault(s => s.Equals(server, StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException)
        {
            return false; // the list is being rebuilt (a download finished): follow on the next tick
        }

        if (match is null || string.Equals(current, match, StringComparison.Ordinal))
        {
            return false;
        }

        set(match);
        return true;
    }

    private bool FollowResource(string top)
    {
        if (TlpServers.Find(top) is not { ResourceHunter: true } tlp)
        {
            return false;
        }

        _settingResourceServer = true;
        try
        {
            return Follow("Resource", ResourceServers, tlp.Key, SelectedResourceServer, v => SelectedResourceServer = v);
        }
        finally
        {
            _settingResourceServer = false;
        }
    }
}
