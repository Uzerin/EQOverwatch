namespace EQOverwatch.App.ViewModels;

// Things that used to need a button: files read when their tab opens, and new characters found while the app runs.
public sealed partial class MainViewModel
{
    /// <summary>How often the Logs folder is checked for characters made while the app runs.</summary>
    public static readonly TimeSpan NewCharactersEvery = TimeSpan.FromMinutes(60);

    private DateTime _nextNewCharactersCheck = DateTime.MinValue;

    /// <summary>When a tab is opened: Items &amp; Scrolls reads new /outputfile files, Maps reads map files changed outside the app.</summary>
    private void OnTabShown()
    {
        if (_restoring)
        {
            return;
        }

        if (SelectedMainTab == LootTab && SelectedLootTab == ItemsAndScrollsTab)
        {
            RefreshCharacterTools();
        }
        else if (SelectedMainTab == LootTab && SelectedLootTab == DropTableTab)
        {
            ShowNewestDrops();
        }
        else if (SelectedMainTab == MapsMainTab && _maps is not null)
        {
            _maps.ReloadIfChanged();
        }
    }

    /// <summary>Every hour: characters whose log appeared since, and the drop history of any log not read yet.</summary>
    public void CheckForNewCharacters(DateTime nowUtc)
    {
        if (nowUtc < _nextNewCharactersCheck)
        {
            return;
        }

        bool first = _nextNewCharactersCheck == DateTime.MinValue;
        _nextNewCharactersCheck = nowUtc + NewCharactersEvery;
        if (first || string.IsNullOrWhiteSpace(EqFolderPath))
        {
            return; // start-up already looked
        }

        if (DiscoverCharacters() > 0)
        {
            ReadUnreadDropLogs();
        }
    }

    /// <summary>Reads the whole history of every watched log the Drop Table has not read yet (each log once).</summary>
    private void ReadUnreadDropLogs()
    {
        if (_dataDirectory is null)
        {
            return;
        }

        List<(string, string, string)> unread = WatchedLogsForDrops().Where(l => !_pipeline.Drops.IsScanned(l.Character, l.Server)).ToList();
        List<(string, string, string)> archives = UnreadArchives();
        if (unread.Count + archives.Count > 0)
        {
            _ = ScanDropsAsync(unread, archives);
        }
    }
}
