using System.IO;
using System.Windows.Threading;
using EQOverwatch.Core;
using EQOverwatch.Core.Discovery;

namespace EQOverwatch.App.ViewModels;

// The Maps tab: custom labels on the in-game maps.
public sealed partial class MainViewModel
{
    private MapsViewModel? _maps;

    /// <summary>The Maps tab.</summary>
    public MapsViewModel Maps => _maps ??= CreateMaps();

    private MapsViewModel CreateMaps()
    {
        var maps = new MapsViewModel(
        () => EqDirectoryScanner.Normalize(EqFolderPath),
        _pipeline.Zones,
        () => Logs,
        _dialogs,
        action =>
        {
            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            {
                dispatcher.BeginInvoke(action, DispatcherPriority.Background);
            }
            else
            {
                action();
            }
        });
        maps.ConfigurePack(() => IsInCombat, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.SettingsFolderName));
        if (_dataDirectory is { } data)
        {
            maps.SetVerifiedPath(Path.Combine(data, "verifiedspawns.json"));
            maps.SetNamedPath(Path.Combine(data, "namedspawns.json"));
        }

        maps.PlayerLevel = () => LastPlayedLog() is { } log ? _pipeline.Roster.GetLevel(log.CharacterName, log.ServerName) : 0;
        return maps;
    }

    private void InitializeMaps() => Maps.Initialize(LastPlayedLog());

    private void RefreshMaps() => Maps.Refresh(MapCharacter());

    /// <summary>
    /// The character the map follows: the one that logged in last, while it is in the game, so boxed characters in different zones don't
    /// take turns moving the map; else the one played last.
    /// </summary>
    public Core.Models.WatchedLogConfig? MapCharacter() =>
        _pipeline.Activity.Logins.Last is { } login
        && _pipeline.Activity.InGameOn(login.Server, DateTime.UtcNow).Contains(login.Character, StringComparer.OrdinalIgnoreCase)
        && Logs.FirstOrDefault(l => login.Character.Equals(l.CharacterName, StringComparison.OrdinalIgnoreCase)
                                    && login.Server.Equals(l.ServerName, StringComparison.OrdinalIgnoreCase)) is { } log
            ? log : LastPlayedLog();
}
