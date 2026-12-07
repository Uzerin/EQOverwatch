using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core;
using EQOverwatch.Core.Discovery;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// The Characters tab and the Settings tab's folder, history, CH chain and cooldown sections.
public sealed partial class MainViewModel
{
    // ───────────────────────────── identity ─────────────────────────────

    /// <summary>"EQ Overwatch".</summary>
    public string AppName => AppInfo.Name;

    /// <summary>"v1.12.1", read from this assembly's version.</summary>
    public string AppVersion { get; } = AppInfo.FormatVersion(typeof(MainViewModel).Assembly);

    /// <summary>"EQ Overwatch v1.12.1": the window title, and the footer of the Discord picture.</summary>
    public string WindowTitle => $"{AppName} {AppVersion}";

    // ───────────────────────── EverQuest folder ─────────────────────────

    private const string NoFolderText = "No EverQuest folder chosen yet. Set it to find your characters and your spell file.";

    /// <summary>The game folder (the one with <c>Logs</c> and <c>spells_us.txt</c> in it).</summary>
    [ObservableProperty]
    private string _eqFolderPath = string.Empty;

    [ObservableProperty]
    private string _eqFolderStatus = NoFolderText;

    partial void OnEqFolderPathChanged(string value)
    {
        _maps?.RefreshPackButton();
        if (!_restoring)
        {
            RequestSave();
        }
    }

    [RelayCommand]
    private async Task SetEqFolderAsync()
    {
        string? picked = _dialogs.PickEqFolder();
        if (picked is not null)
        {
            await ApplyEqFolderAsync(picked);
        }
    }

    [RelayCommand]
    private async Task RefreshEqFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(EqFolderPath))
        {
            EqFolderStatus = NoFolderText;
            return;
        }

        await ApplyEqFolderAsync(EqFolderPath);
    }

    /// <summary>
    /// Makes <paramref name="path"/> the EverQuest folder (a path ending in <c>Logs</c> is replaced by its parent), lists the character
    /// logs in it on the Characters tab and loads <c>spells_us.txt</c> from it. Completes when the spell file has been read.
    /// </summary>
    public async Task ApplyEqFolderAsync(string? path)
    {
        string folder = EqDirectoryScanner.Normalize(path);
        if (folder.Length == 0)
        {
            EqFolderStatus = "Choose the folder that contains EverQuest's Logs folder.";
            return;
        }

        if (!Directory.Exists(folder))
        {
            EqFolderStatus = $"The folder {folder} does not exist.";
            return;
        }

        EqFolderPath = folder;
        int found = EqDirectoryScanner.Discover(folder).Count;
        int added = DiscoverCharacters();
        string characters = DescribeCharacterLogs(folder, found, added);

        string spells;
        if (EqDirectoryScanner.HasSpellsFile(folder))
        {
            SpellsFilePath = EqDirectoryScanner.GetSpellsFilePath(folder);
            RequestSave();
            await ReloadSpellsAsync();
            spells = "spells_us.txt loaded.";
        }
        else
        {
            spells = "spells_us.txt was not found in that folder; use \"Choose spell file…\" if it lives elsewhere.";
        }

        EqFolderStatus = $"{characters} {spells}";
        StatusMessage = $"EverQuest folder: {folder}";
    }

    private static string DescribeCharacterLogs(string folder, int found, int added) => found == 0
        ? $"No eqlog_<Character>_<Server>.txt files in {EqDirectoryScanner.GetLogsFolder(folder)} (turn logging on in EverQuest with /log)."
        : $"{found} character log(s) found ({added} new).";

    /// <summary>
    /// Fills in the folder status line when the app opens with a saved folder, so it does not say "No EverQuest folder chosen yet"
    /// until Refresh is pressed. The characters were already scanned (<paramref name="added"/> are new since the last run) and the
    /// spell file is loaded by the normal start-up path.
    /// </summary>
    private void DescribeEqFolderAtStartup(int added)
    {
        string folder = EqDirectoryScanner.Normalize(EqFolderPath);
        if (folder.Length == 0)
        {
            return;
        }

        if (!Directory.Exists(folder))
        {
            EqFolderStatus = $"The folder {folder} does not exist.";
            return;
        }

        string characters = DescribeCharacterLogs(folder, EqDirectoryScanner.Discover(folder).Count, added);
        string spells = EqDirectoryScanner.HasSpellsFile(folder)
            ? "spells_us.txt found."
            : "spells_us.txt was not found in that folder; use \"Choose spell file…\" if it lives elsewhere.";
        EqFolderStatus = $"{characters} {spells}";
    }

    /// <summary>
    /// Adds a character for every <c>eqlog_*.txt</c> in the folder's Logs folder that is not watched yet. They start with triggers off,
    /// so a box full of alts does not all get tailed: tick "Enable Triggers" for the ones being played. Returns how many were added.
    /// </summary>
    private int DiscoverCharacters()
    {
        int added = 0;
        foreach (DiscoveredLog discovered in EqDirectoryScanner.Discover(EqFolderPath))
        {
            if (Logs.Any(l => string.Equals(
                    l.FilePath, discovered.FilePath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            {
                continue;
            }

            Logs.Add(new WatchedLogConfig(discovered.FilePath) { IsTriggerEnabled = false });
            added++;
        }

        return added;
    }

    // ──────────────────── characters grid (server, then character) ────────────────────

    /// <summary>The watched characters ordered by server (A-Z) and then character (A-Z): what the Characters grid shows.</summary>
    [ObservableProperty]
    private ObservableCollection<WatchedLogConfig> _sortedCharacters = new();

    private volatile Dictionary<string, string> _serverByCharacter = new(StringComparer.OrdinalIgnoreCase);

    private void RebuildSortedCharacters()
    {
        // The loot tracker asks for a character's server from the pipeline thread, so it reads a copy rather than the live list.
        var servers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (WatchedLogConfig log in Logs)
        {
            servers[log.CharacterName] = log.ServerName;
        }

        _serverByCharacter = servers;

        string? serverFilter = ToolsServerFilter;
        RefreshAccountColumns(DateTime.UtcNow);
        List<WatchedLogConfig> ordered = Logs
            .Where(l => serverFilter is null || l.ServerName.Equals(serverFilter, StringComparison.OrdinalIgnoreCase))
            .Where(l => ShowRetired || !l.IsRetired)
            .ToList();
        ordered.Sort((a, b) =>
        {
            int server = string.Compare(a.ServerName, b.ServerName, StringComparison.OrdinalIgnoreCase);
            if (server != 0)
            {
                return EqDirectoryScanner.Compare(a.ServerName, a.CharacterName, b.ServerName, b.CharacterName);
            }

            // By account (characters with none last), then by character.
            bool aNone = a.AccountText == "—", bNone = b.AccountText == "—";
            int account = aNone != bNone ? (aNone ? 1 : -1) : string.Compare(a.AccountText, b.AccountText, StringComparison.OrdinalIgnoreCase);
            return account != 0 ? account : EqDirectoryScanner.Compare(a.ServerName, a.CharacterName, b.ServerName, b.CharacterName);
        });
        SortedCharacters = new ObservableCollection<WatchedLogConfig>(ordered);
        RefreshCharacterInfo();
    }

    /// <summary>
    /// Level and class for every watched and additional character, read from the roster on that character's own server (what /who
    /// and level-ups in that server's logs taught it).
    /// </summary>
    private void RefreshCharacterInfo()
    {
        foreach (WatchedLogConfig log in Logs)
        {
            log.Level = _pipeline.Roster.GetLevel(log.CharacterName, log.ServerName);
            log.ClassName = _pipeline.Roster.GetClass(log.CharacterName, log.ServerName);
            log.DataText = DescribeCharacterData(log);
        }

        foreach (CharacterInfoRow row in AdditionalCharacterRows)
        {
            row.Level = _pipeline.Roster.GetLevel(row.Name, row.Server);
            row.ClassName = _pipeline.Roster.GetClass(row.Name, row.Server);
        }

        RefreshServerChoices();
    }

    // ──────────────── additional characters (other PCs, groupmates) ────────────────

    /// <summary>Characters whose buffs are tracked although they are not played here (one entry per row, so a name can repeat on two servers).</summary>
    public ObservableCollection<string> AdditionalCharacters { get; } = new();

    /// <summary>The same characters with their server, level and class, as the table under the Characters grid shows them.</summary>
    public ObservableCollection<CharacterInfoRow> AdditionalCharacterRows { get; } = new();

    /// <summary>The servers an additional character can be on: the servers of the watched logs, plus any already used in the list.</summary>
    public ObservableCollection<string> ServerChoices { get; } = new();

    [ObservableProperty]
    private string _newAdditionalCharacter = string.Empty;

    /// <summary>The server a newly added character is on.</summary>
    [ObservableProperty]
    private string _newAdditionalCharacterServer = string.Empty;

    [ObservableProperty]
    private string _additionalCharacterStatus = string.Empty;

    /// <summary>The server most watched logs are on (A-Z on a tie), or empty without logs: where data saved without a server goes.</summary>
    private string DefaultServer() =>
        Logs.Where(l => l.ServerName.Length > 0)
            .GroupBy(l => l.ServerName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().ServerName)
            .FirstOrDefault() ?? string.Empty;

    private void RefreshServerChoices()
    {
        List<string> servers = Logs.Select(l => l.ServerName)
            .Concat(AdditionalCharacterRows.Select(r => r.Server))
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Changed item by item (never cleared), so the drop-downs in the list keep showing their server while it changes.
        for (int i = ServerChoices.Count - 1; i >= 0; i--)
        {
            if (!servers.Contains(ServerChoices[i], StringComparer.Ordinal))
            {
                ServerChoices.RemoveAt(i);
            }
        }

        for (int i = 0; i < servers.Count; i++)
        {
            if (i >= ServerChoices.Count || !string.Equals(ServerChoices[i], servers[i], StringComparison.Ordinal))
            {
                int existing = ServerChoices.IndexOf(servers[i]);
                if (existing >= 0)
                {
                    ServerChoices.Move(existing, i);
                }
                else
                {
                    ServerChoices.Insert(i, servers[i]);
                }
            }
        }

        if (!ServerChoices.Contains(NewAdditionalCharacterServer, StringComparer.OrdinalIgnoreCase))
        {
            NewAdditionalCharacterServer = ServerChoices.Count == 1 ? ServerChoices[0] : DefaultServer();
        }
    }

    /// <summary>
    /// Files roster entries saved before servers were kept: under the server of the watched log with that name, otherwise the server
    /// most watched logs are on. Then restores the additional characters (older settings have names only: each goes on the server it
    /// was last seen on, otherwise that same default server).
    /// </summary>
    private void RestoreAdditionalCharacters(AppSettings settings)
    {
        string fallback = DefaultServer();
        if (fallback.Length > 0)
        {
            _pipeline.Roster.AssignLegacyServers(name =>
                Logs.Where(l => l.CharacterName.Equals(name, StringComparison.Ordinal) && l.ServerName.Length > 0)
                    .Select(l => l.ServerName)
                    .OrderBy(s => s.Equals(fallback, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault() ?? fallback);
        }

        AdditionalCharacterRows.Clear();
        AdditionalCharacters.Clear();
        List<AdditionalCharacterSetting> saved = settings.AdditionalCharacterServers ?? new List<AdditionalCharacterSetting>();
        if (saved.Count > 0)
        {
            foreach (AdditionalCharacterSetting entry in saved)
            {
                AddRow(entry.Name, entry.Server ?? string.Empty).IsOog = entry.Oog;
            }
        }
        else
        {
            foreach (string name in settings.AdditionalMonitoredCharacters ?? new List<string>())
            {
                string seen = _pipeline.Roster.GetLatestServer(name);
                AddRow(name, seen.Length > 0 ? seen : fallback);
            }
        }

        _pipeline.SetAdditionalMonitoredCharacters(AdditionalCharacterRows.Select(r => (r.Name, r.Server)));
        PushOog();
        RefreshCharacterInfo();
    }

    /// <summary>Tells the buff tracker which extra characters are OOG friends rather than your own.</summary>
    private void PushOog() => _pipeline.Buffs.SetOogTargets(AdditionalCharacterRows.Where(r => r.IsOog).Select(r => (r.Name, r.Server)));

    private void OnAdditionalTreatChanged(CharacterInfoRow row)
    {
        PushOog();
        RequestSave();
    }

    private CharacterInfoRow AddRow(string name, string server)
    {
        var row = new CharacterInfoRow(name, server, OnAdditionalServerChanging, OnAdditionalServerChanged, OnAdditionalTreatChanged);
        AdditionalCharacterRows.Add(row);
        AdditionalCharacters.Add(name);
        return row;
    }

    private static string ServerText(string server) => server.Length > 0 ? server : "any server";

    [RelayCommand]
    private void AddAdditionalCharacter()
    {
        string typed = NewAdditionalCharacter?.Trim() ?? string.Empty;
        if (typed.Length == 0)
        {
            AdditionalCharacterStatus = "Type the character's name first.";
            return;
        }

        if (typed.Any(c => !char.IsLetter(c)))
        {
            AdditionalCharacterStatus = "EverQuest character names contain letters only.";
            return;
        }

        string name = char.ToUpperInvariant(typed[0]) + typed[1..].ToLowerInvariant();
        string server = NewAdditionalCharacterServer?.Trim() ?? string.Empty;
        if (AdditionalCharacterRows.Any(r => r.Is(name, server)))
        {
            AdditionalCharacterStatus = $"{name} ({ServerText(server)}) is already in the list.";
            return;
        }

        AddRow(name, server);
        NewAdditionalCharacter = string.Empty;
        AdditionalCharacterStatus = server.Length > 0 ? $"Now tracking buffs on {name} ({EQOverwatch.Core.Tlp.ServerNames.Display(server)})." : $"Now tracking buffs on {name}.";
        ApplyMonitoredCharacters();
    }

    /// <summary>Removes a row (the Remove button passes the row; a name removes that name's first row).</summary>
    [RelayCommand]
    private void RemoveAdditionalCharacter(object? target)
    {
        CharacterInfoRow? row = target switch
        {
            CharacterInfoRow r => r,
            string name => AdditionalCharacterRows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };

        if (row is null || !AdditionalCharacterRows.Remove(row))
        {
            return;
        }

        int index = AdditionalCharacters.IndexOf(row.Name);
        if (index >= 0)
        {
            AdditionalCharacters.RemoveAt(index);
        }

        AdditionalCharacterStatus = $"No longer tracking {row.Name}.";
        ApplyMonitoredCharacters();
    }

    /// <summary>A row's server was changed in the list: refused when the same name is already listed on that server.</summary>
    private bool OnAdditionalServerChanging(CharacterInfoRow row, string server)
    {
        if (AdditionalCharacterRows.Any(r => !ReferenceEquals(r, row) && r.Is(row.Name, server)))
        {
            AdditionalCharacterStatus = $"{row.Name} ({ServerText(server)}) is already in the list.";
            return false;
        }

        AdditionalCharacterStatus = $"{row.Name} is now tracked on {ServerText(server)}.";
        return true;
    }

    /// <summary>A row's server changed: its level and class now come from that server.</summary>
    private void OnAdditionalServerChanged(CharacterInfoRow row) => ApplyMonitoredCharacters();

    /// <summary>Registers the extra characters with the DPS trackers and the buff tracker, then saves.</summary>
    private void ApplyMonitoredCharacters()
    {
        _pipeline.SetAdditionalMonitoredCharacters(AdditionalCharacterRows.Select(r => (r.Name, r.Server)));
        PushOog();
        RefreshCharacterInfo();
        RequestSave();
    }

    // ─────────────────────── CH chain (Characters + Settings) ───────────────────────

    public IReadOnlyList<ChainPositionOption> ChainPositionOptions => ChainPositionOption.All;

    /// <summary>Raid-say prefix; each {N} is the cleric's position, e.g. "{N}-{N}-{N}" gives "3-3-3".</summary>
    [ObservableProperty]
    private string _chainPositionTagFormat = ChChainSettings.DefaultPositionTagFormat;

    /// <summary>What a cleric says after the tag to tell the next one to cast, e.g. "CAST NOW".</summary>
    [ObservableProperty]
    private string _chainCueKeyword = ChChainSettings.DefaultCueKeyword;

    /// <summary>Seconds after a cue the assigned cleric may take to start casting before the alarm sounds.</summary>
    [ObservableProperty]
    private double _chainLateThresholdSeconds = ChChainSettings.DefaultLateThresholdSeconds;

    [ObservableProperty]
    private string _chainTagError = string.Empty;

    [ObservableProperty]
    private string _chainSummary = NoChainText;

    private const string NoChainText = "No character holds a chain position. Pick one in the CH Chain Position column.";

    /// <summary>How the first cleric is called in raid ("1-1-1", "111", "A-A-A", "AAA"); the other calls follow from it.</summary>
    [ObservableProperty]
    private string _chainFirstCall = ChChainSettings.FirstCall(ChChainSettings.DefaultPositionTagFormat);

    /// <summary>"Your position is 3, so the alarm listens for: 333 CAST NOW (1st 111 · 2nd 222 · 3rd 333 · 4th 444)".</summary>
    [ObservableProperty]
    private string _chainListensFor = string.Empty;

    /// <summary>A raid line to try against the settings.</summary>
    [ObservableProperty]
    private string _chainTestLine = string.Empty;

    [ObservableProperty]
    private string _chainTestResult = string.Empty;

    [ObservableProperty]
    private bool _chainTestMatches;

    private bool _syncingChainCall;

    partial void OnChainFirstCallChanged(string value)
    {
        if (_syncingChainCall)
        {
            return;
        }

        if (ChChainSettings.FormatFromFirstCall(value) is { } format)
        {
            _syncingChainCall = true;
            ChainPositionTagFormat = format;
            _syncingChainCall = false;
        }
        else
        {
            ChainTagError = "Type the first cleric's call with a 1 or an A in it, for example 1-1-1, 111, A-A-A or AAA.";
        }
    }

    partial void OnChainTestLineChanged(string value) => UpdateChainCheck();

    /// <summary>The live check under the settings: what your position is listened for, and whether the test line would cue you.</summary>
    private void UpdateChainCheck()
    {
        string format = ChChainSettings.IsValidTagFormat(ChainPositionTagFormat) ? ChainPositionTagFormat : ChChainSettings.DefaultPositionTagFormat;
        int mine = Logs.Where(l => l.ChChainPosition > 0).Select(l => l.ChChainPosition).DefaultIfEmpty(0).First();
        string examples = string.Join(" · ", Enumerable.Range(1, 4).Select(n => $"{Ordinal(n)} {ChChainSettings.TagFor(format, n)}"));
        string cue = string.IsNullOrWhiteSpace(ChainCueKeyword) ? ChChainSettings.DefaultCueKeyword : ChainCueKeyword.Trim();
        string where = _chainChannels.Count == 0 ? "Raid" : ChainChannelsText();
        ChainListensFor = mine > 0
            ? $"Your position is {mine}, so the alarm listens for: {ChChainSettings.TagFor(format, mine)} {cue}, or your name with {cue}, in {where}.   ({examples})"
            : $"Pick your position on the Characters tab. Calls: {examples}, each followed by {cue}, in {where}.";

        if (string.IsNullOrWhiteSpace(ChainTestLine))
        {
            ChainTestResult = string.Empty;
            ChainTestMatches = false;
            return;
        }

        int? cued = Core.Services.ChChainService.CuedPosition(BuildChainSettings(), ChainTestLine);
        if (cued is null
            && Core.Services.ChChainService.CuedName(
                BuildChainSettings(), ChainTestLine, Logs.Where(l => l.ChChainPosition > 0).Select(l => l.CharacterName)) is { } named)
        {
            ChainTestMatches = true;
            ChainTestResult = $"✓ That calls {named} by name: this would set off {named}'s alarm.";
            return;
        }

        ChainTestMatches = cued is not null && (mine == 0 || cued == mine);
        ChainTestResult = cued is null
            ? $"✗ No call with the cue words in {where} in that line."
            : mine == 0 ? $"✓ That calls position {cued}."
            : cued == mine ? "✓ This would set off your alarm."
            : $"✗ That calls position {cued}, not yours ({mine}).";

        static string Ordinal(int n) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{n}th" };
    }

    partial void OnChainPositionTagFormatChanged(string value)
    {
        ChainTagError = ChChainSettings.IsValidTagFormat(value)
            ? string.Empty
            : "Type the first cleric's call with a 1 or an A in it, for example 1-1-1, 111, A-A-A or AAA.";
        if (!_syncingChainCall && ChChainSettings.IsValidTagFormat(value))
        {
            _syncingChainCall = true;
            ChainFirstCall = ChChainSettings.FirstCall(value);
            _syncingChainCall = false;
        }

        UpdateChainCheck();
        OnChainSettingChanged();
    }

    partial void OnChainCueKeywordChanged(string value)
    {
        UpdateChainCheck();
        OnChainSettingChanged();
    }

    partial void OnChainLateThresholdSecondsChanged(double value)
    {
        double clamped = double.IsFinite(value)
            ? Math.Clamp(value, ChChainSettings.MinLateThresholdSeconds, ChChainSettings.MaxLateThresholdSeconds)
            : ChChainSettings.DefaultLateThresholdSeconds;
        if (clamped != value)
        {
            ChainLateThresholdSeconds = clamped;
            return;
        }

        OnChainSettingChanged();
    }

    private void OnChainSettingChanged()
    {
        if (_restoring)
        {
            return;
        }

        PushChainSettings();
        RequestSave();
    }

    private ChChainSettings BuildChainSettings() => new()
    {
        PositionTagFormat = ChainPositionTagFormat,
        CueKeyword = ChainCueKeyword,
        LateThresholdSeconds = ChainLateThresholdSeconds,
        Channels = _chainChannels.Count > 0 ? _chainChannels.ToList() : new List<string> { "raid" },
        KnownChannels = _pipeline.ChatChannels.Known.ToList(),
    };

    private void PushChainSettings() => _pipeline.ChChain.Configure(BuildChainSettings());

    /// <summary>Tells the chain service which character holds which position, and refreshes the summary line.</summary>
    private void SyncChainPositions()
    {
        _pipeline.ChChain.SetPositions(
            Logs.Where(l => l.ChChainPosition > 0).Select(l => new KeyValuePair<string, int>(l.CharacterName, l.ChChainPosition)));
        UpdateChainSummary();
    }

    private void UpdateChainSummary()
    {
        UpdateChainCheck();
        List<WatchedLogConfig> assigned = Logs.Where(l => l.ChChainPosition > 0).OrderBy(l => l.ChChainPosition).ToList();
        if (assigned.Count == 0)
        {
            ChainSummary = NoChainText;
            return;
        }

        string who = string.Join(", ", assigned.Select(l => $"#{l.ChChainPosition} {l.CharacterName}"));
        ChainSummary = $"Chain: {who}.";
    }

    // ───────────────────────── class cooldowns ─────────────────────────

    /// <summary>The built-in cooldowns (Divine Aura spell and its two AAs), listed on the Raid Triggers tab.</summary>
    public IReadOnlyList<CooldownRuleInfo> CooldownRules => CooldownTrackerService.BuiltInRules;

    [ObservableProperty]
    private bool _isCooldownTrackerEnabled = true;

    /// <summary>Completes when the start-up catch-up and live start (<see cref="StartSessionAsync"/>) have finished.</summary>
    public Task SessionStartTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opening the app mid-fight: reads every character's log (the last <see cref="HistoricalDaysLimit"/> days) into the live DPS
    /// meter as if the app had been open all along, then starts live monitoring (which then runs for as long as the app is open).
    /// The first time, it then offers to read every log's whole history into Mob History.
    /// Called once by the application after the window exists; failures are reported in <see cref="ImportStatus"/>.
    /// </summary>
    public Task StartSessionAsync() => SessionStartTask = RunStartSessionAsync();

    private async Task RunStartSessionAsync()
    {
        try
        {
            await HousekeepLogsAsync(); // before the logs are watched, while EverQuest is closed
            ReadJoinedChannels();
            IReadOnlyList<string> paths = ExistingLogPaths();
            if (paths.Count > 0)
            {
                await CatchUpLiveDpsAsync(paths);
            }

            if (!_pipeline.IsLiveRunning)
            {
                _pipeline.StartLive();
                StatusMessage = Logs.Count == 0
                    ? "Live monitoring started, but no log files are being watched yet."
                    : $"Live monitoring {Logs.Count} log file(s).";
            }

        }
        catch (Exception ex)
        {
            StatusMessage = $"Start-up: {ex.Message}";
        }

        UpdateLiveStatus();
        _lastLiveVersion = -1;
        Refresh();

        if (_buffBarsVersion != EQOverwatch.Core.AppInfo.Version)
        {
            await ReloadBuffBarsAsync(); // bars kept from the version before an update come back with this version's labels
        }
        OfferAllLogsLoad();

        // the rest of the window, behind live play (started last, so it never overlaps the start-up itself)
        if (ReloadOnStart && ExistingLogPaths().Count > 0)
        {
            StartReloadAll(fightsUntil: _liveFrom);
        }
        else
        {
            _startupLoadDone = true;
        }
    }

    /// <summary>Read the rest of the Historical Days to Load in the background after start-up (tests switch it off).</summary>
    public bool ReloadOnStart { get; set; } = true;

    partial void OnIsCooldownTrackerEnabledChanged(bool value)
    {
        _pipeline.Cooldowns.IsEnabled = value;
        if (!_restoring)
        {
            RequestSave();
        }
    }

    // ───────────────────────── history auto-import ─────────────────────────

    public IReadOnlyList<HistoricalDaysOption> HistoricalDaysOptions => HistoricalDaysOption.All;

    /// <summary>Days of history loaded from every log (0 = all history). Seven by default.</summary>
    [ObservableProperty]
    private int _historicalDaysLimit = AppSettings.DefaultHistoricalDaysLimit;

    /// <summary>Completes when the most recently started automatic import has finished (also on failure or cancellation).</summary>
    public Task AutoImportTask { get; private set; } = Task.CompletedTask;

    private int _autoImportSequence;

    partial void OnHistoricalDaysLimitChanged(int value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        StartReloadAll(fightsUntil: _liveFrom);
    }

    /// <summary>Reload All Logs: reads every character's log again for the Historical Days to Load.</summary>
    [RelayCommand]
    private void ReloadHistory() => StartReloadAll(fightsUntil: _liveFrom);

    /// <summary>Starts loading every log's recent history (the Historical Days to Load) in the background.</summary>
    private void QueueAutoImport() => AutoImportTask = LoadAllLogsAsync(HistoricalDaysLimit);
}

/// <summary>One line of the "additional characters" table. Its server can be changed in the list.</summary>
public sealed class CharacterInfoRow : ObservableObject
{
    private readonly Func<CharacterInfoRow, string, bool>? _serverChanging;
    private readonly Action<CharacterInfoRow>? _serverChanged;
    private readonly Action<CharacterInfoRow>? _treatChanged;
    private string _server;
    private bool _isOog;
    private int _level;
    private string _className = string.Empty;

    public CharacterInfoRow(
        string name, string server, Func<CharacterInfoRow, string, bool>? serverChanging = null, Action<CharacterInfoRow>? serverChanged = null,
        Action<CharacterInfoRow>? treatChanged = null)
    {
        _treatChanged = treatChanged;
        Name = name;
        _server = server ?? string.Empty;
        _serverChanging = serverChanging;
        _serverChanged = serverChanged;
    }

    public string Name { get; }

    /// <summary>The "Treat as" choices: a character of yours, or a friend outside your group (OOG).</summary>
    public static IReadOnlyList<string> TreatAsChoices { get; } = new[] { "My Characters", "OOG" };

    /// <summary>True for an OOG friend: buffs on them are timed only for spells with OOG ticked.</summary>
    public bool IsOog
    {
        get => _isOog;
        set
        {
            if (SetProperty(ref _isOog, value))
            {
                OnPropertyChanged(nameof(TreatAs));
                _treatChanged?.Invoke(this);
            }
        }
    }

    public string TreatAs
    {
        get => IsOog ? TreatAsChoices[1] : TreatAsChoices[0];
        set => IsOog = string.Equals(value, TreatAsChoices[1], StringComparison.Ordinal);
    }

    /// <summary>The server the character is on (empty for any server). A change the list refuses leaves it as it was.</summary>
    public string Server
    {
        get => _server;
        set
        {
            value = value?.Trim() ?? string.Empty;
            if (string.Equals(value, _server, StringComparison.Ordinal))
            {
                return;
            }

            if (_serverChanging is not null && !_serverChanging(this, value))
            {
                // Puts the old server back in the list's drop-down. The drop-down ignores a change notice raised while it is still
                // writing its own choice, so the notice is sent once it has finished.
                if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
                {
                    dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(Server)));
                }
                else
                {
                    OnPropertyChanged(nameof(Server));
                }

                return;
            }

            SetProperty(ref _server, value);
            _serverChanged?.Invoke(this);
        }
    }

    public int Level
    {
        get => _level;
        set
        {
            if (SetProperty(ref _level, value))
            {
                OnPropertyChanged(nameof(LevelText));
            }
        }
    }

    public string ClassName
    {
        get => _className;
        set
        {
            if (SetProperty(ref _className, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ClassText));
            }
        }
    }

    public string LevelText => Level > 0 ? Level.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—";

    public string ClassText => ClassName.Length > 0 ? ClassName : "—";

    /// <summary>True for the same name (any capitals) on the same server (any capitals).</summary>
    public bool Is(string name, string server) =>
        string.Equals(Name, name, StringComparison.OrdinalIgnoreCase) && string.Equals(Server, server ?? string.Empty, StringComparison.OrdinalIgnoreCase);
}
