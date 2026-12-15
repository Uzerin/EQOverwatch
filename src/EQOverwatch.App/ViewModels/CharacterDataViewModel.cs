using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Characters;

namespace EQOverwatch.App.ViewModels;

public sealed record InventoryRow(string Where, string Item, int ItemId, int Count);

public sealed record SpellRow(int Level, string Name);

/// <summary>A spell the character has not scribed, with the scroll for it when one is in the bags or banks.</summary>
/// <summary>A missing spell: its scroll on hand, and the merchants known to sell it with each one's median price (one per line).</summary>
public sealed record MissingSpellRow(int Level, string Name, string Scroll, string Vendors = "—", string Since = "", string Source = "", string SourceTip = "");

/// <summary>A key ring row; <paramref name="ItemId"/> is empty for Special keys, which come from achievements and the log.</summary>
public sealed record KeyRingRow(string Type, string Name, string ItemId);

/// <summary>An achievement on the Achievements tab.</summary>
public sealed record AchievementRowView(string Category, string Achievement, string Status, string Steps, bool IsDone);

/// <summary>A skill on the Skills tab: its value, the most it can be for the class and level, and today's skill-ups.</summary>
public sealed record SkillRowView(string Skill, int Value, string Max, string Today, string LastUp, bool IsMaxed);

/// <param name="SkillUps">Skill-ups from this recipe; <paramref name="PerSkillUp"/> is combines per skill-up ("4.5"), or a dash.</param>
public sealed record TradeskillRowView(string Recipe, int Combines, int Made, int Failed, string Success, string Last, int SkillUps = 0, string PerSkillUp = "—");

/// <summary>A part of a day on the Played tab's time-of-day bar, in pixels of a bar <see cref="PlayedRowView.BarWidth"/> wide.</summary>
public sealed record PlayedBar(double Left, double Width);

/// <summary>A day on the Played tab: the date, time played, when in the day (the bar) and each session's times.</summary>
public sealed record PlayedRowView(string Date, string Played, IReadOnlyList<PlayedBar> Bars, string Sessions)
{
    public const double BarWidth = 240;

    public static PlayedRowView From(EQOverwatch.Core.Session.PlayedDay day, CultureInfo culture) => new(
        day.Date.ToString("ddd MMM d, yyyy", culture),
        $"{(int)day.Played.TotalHours}h {day.Played.Minutes:00}m",
        day.Parts.Select(p => new PlayedBar(p.From * BarWidth, Math.Max(1.5, (p.To - p.From) * BarWidth))).ToList(),
        string.Join(", ", day.Sessions.Select(s => EQOverwatch.Core.Session.PlaySessionStore.Describe(s, culture))));
}

/// <summary>A character flag on the Flags tab: the log's words and when it came.</summary>
public sealed record FlagRowView(string Flag, string Received);

/// <summary>A row of the AAs tab: an alternate ability, its rank, points spent, when it was learned and where the row comes from.</summary>
public sealed record AaRowView(string Name, int Rank, string Points, string Learned, string Source, string Description)
{
    public bool IsYours => Source != EQOverwatch.Core.Progress.AaProgress.FromLog;
}

/// <summary>Reads and changes a persona's alternate abilities for the AAs tab.</summary>
public sealed record AaSource(
    Func<string, IReadOnlyList<AaRowView>> Rows,
    Action<string, string, int> Set,
    Action<string, string> Remove,
    Func<IReadOnlyList<string>> Names);

/// <summary>A row of the Challenges tab: a challenge of the character's server and how this character stands on it.</summary>
public sealed record ChallengeRowView(int Level, string Goal, string Reward, string Status, bool IsDone);

/// <param name="Standing">From the persona's faction file plus the log's changes since it, e.g. "1,250 (Ally)"; empty without a file.</param>
public sealed record FactionRowView(string Faction, string Session, string AllTime, string Hits, string UsualHit, string ComesFrom, string Status, string Standing = "");

/// <summary>One entry of the Persona drop-down: the class name ("Cleric", empty when not known) and what the drop-down shows.</summary>
public sealed record PersonaChoice(string Persona, string Label, bool IsCurrent);

/// <summary>
/// Where the per-persona tabs get their rows (read again each time the window refreshes): the personas, skills and faction of a
/// persona, the character's tradeskills, and a persona's Focus Effects choices.
/// </summary>
public sealed record CharacterProgressSource(
    Func<string, IReadOnlyList<SkillRowView>> Skills,
    Func<IReadOnlyList<TradeskillRowView>> Tradeskills,
    Func<string, IReadOnlyList<FactionRowView>> Factions,
    Func<IReadOnlyList<PersonaChoice>>? Personas = null,
    Func<string, FocusEffectsViewModel>? FocusFor = null,
    Func<IReadOnlyList<FlagRowView>>? Flags = null,
    Func<IReadOnlyList<string>>? KeyRingAdds = null,
    Func<IReadOnlyList<string>>? AchievementsDone = null,
    Func<string>? Account = null,
    Action<string>? SetAccount = null,
    Func<IReadOnlyList<string>>? AccountNames = null,
    Func<IReadOnlyList<EQOverwatch.Core.Leveling.LevelEvent>>? LevelHistory = null,
    Func<IReadOnlyList<ChallengeRowView>>? Challenges = null,
    AaSource? Aas = null,
    Func<bool>? IsLoggedIn = null,
    Func<EQOverwatch.Core.History.RaidDpsTrend?>? RaidDps = null,
    Func<Func<CancellationToken, IReadOnlyList<EQOverwatch.Core.Session.PlayedDay>>>? Played = null,
    EpicSource? Epic = null,
    Func<string, string>? VendorsFor = null,
    Func<string>? VendorStatus = null,
    Func<string, EQOverwatch.Core.Spells.SpellAvailability?>? SpellAvailable = null,
    Func<string>? ServerExpansion = null,
    Func<int?>? LevelCap = null,
    Func<string>? NewSpellsLine = null);

/// <summary>
/// One character's data window: inventory, spellbook, missing spells and key ring, read from the character's <c>/outputfile</c> files.
/// The filter box narrows whichever table is showing. <see cref="Refresh"/> reads the game folder again.
/// </summary>
public sealed partial class CharacterDataViewModel : ObservableObject
{
    public const int InventoryTab = 0;
    public const int SpellbookTab = 1;
    public const int MissingSpellsTab = 2;
    public const int KeyRingTab = 3;
    public const int FocusTab = 4;
    public const int SkillsTab = 5;
    public const int TradeskillsTab = 6;
    public const int FactionTab = 7;
    public const int FlagsTab = 8;
    public const int AchievementsTab = 9;
    public const int PlayedTab = 12;

    public const int GraphsTab = 13;

    /// <summary>The Class History tab (after Epic).</summary>
    public const int ClassHistoryTab = 15;

    /// <summary>The key ring type shown for keys that come from achievements and the log rather than the inventory file.</summary>
    public const string SpecialKeyType = "Special";

    /// <summary>The achievements file's category for keys.</summary>
    public const string KeysCategory = "General: Keys";

    public const string AllCategories = "All categories";

    private const string ScrollPrefix = "Spell: ";
    private const string None = "—";

    private readonly CharacterDataStore _store;
    private readonly Func<string?> _eqFolder;
    private readonly Func<string> _classLabel;
    private readonly CharacterProgressSource? _progress;
    private readonly Action? _forget;

    public CharacterDataViewModel(
        CharacterDataStore store, Func<string?> eqFolder, string characterName, string serverName, Func<string> classLabel, int tab,
        FocusEffectsViewModel? focus = null, CharacterProgressSource? progress = null, Action? forget = null)
    {
        _focus = focus;
        _progress = progress;
        _forget = forget;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _eqFolder = eqFolder ?? throw new ArgumentNullException(nameof(eqFolder));
        _classLabel = classLabel ?? throw new ArgumentNullException(nameof(classLabel));
        CharacterName = characterName;
        ServerName = serverName ?? string.Empty;
        _selectedTabIndex = tab;
        LoadPersonas();
        Rebuild();
        if (tab == PlayedTab)
        {
            LoadPlayed();
        }
    }

    public string CharacterName { get; }

    /// <summary>
    /// Adds the "Overwatch Data1" and "Overwatch Data2" socials to this character's EQ settings files and says what happened. Refused
    /// while the character is logged in, because EQ rewrites the files when it camps.
    /// </summary>
    public string AddOverwatchSocials()
    {
        if (_progress?.IsLoggedIn?.Invoke() == true)
        {
            return $"Camp {CharacterName} first: EverQuest rewrites its settings when it camps, which would undo the change.";
        }

        string folder = _eqFolder() ?? string.Empty;
        IReadOnlyList<string> files = OverwatchSocials.FilesFor(folder, CharacterName, ServerName);
        if (files.Count == 0)
        {
            return $"No settings file for {CharacterName} on {EQOverwatch.Core.Tlp.ServerNames.Display(ServerName)} was found in the EverQuest folder.";
        }

        IReadOnlyList<SocialsResult> results = OverwatchSocials.AddTo(files);
        var lines = results.Select(r => r.Outcome switch
        {
            SocialsOutcome.Added => $"{r.File}: added at {r.Slots}.",
            SocialsOutcome.AlreadyThere => $"{r.File}: already has them.",
            SocialsOutcome.NoRoom => $"{r.File}: fewer than two empty social slots, nothing changed.",
            _ => $"{r.File}: could not be changed (in use?).",
        }).ToList();
        if (results.Any(r => r.Outcome == SocialsOutcome.Added))
        {
            lines.Add(string.Empty);
            lines.Add($"In EverQuest, open Actions > Socials to find {OverwatchSocials.FirstName} and {OverwatchSocials.SecondName}.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The Class History tab's data; null only in tests.</summary>
    public ClassHistoryViewModel? ClassHistory { get; init; }

    /// <summary>The Focus Effects tab's data for the chosen persona; null only in tests.</summary>
    [ObservableProperty]
    private FocusEffectsViewModel? _focus;

    /// <summary>The character's class personas, current one marked. Empty when the logs have not named one.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PersonaChoice> PersonaChoices { get; } = new();

    public bool HasPersonas => PersonaChoices.Count > 0;

    /// <summary>The persona the Spellbook, Missing Spells, Focus Effects, Skills and Faction tabs show.</summary>
    [ObservableProperty]
    private PersonaChoice? _selectedPersona;

    private string PersonaName => SelectedPersona?.Persona ?? string.Empty;

    partial void OnSelectedPersonaChanged(PersonaChoice? value)
    {
        if (_progress?.FocusFor is { } focusFor && value is not null)
        {
            Focus = focusFor(value.Persona);
        }

        Rebuild();
    }

    /// <summary>Shows the Focus Effects tab again after the app set a focus from an identified item.</summary>
    public void RefreshFocus()
    {
        if (_progress?.FocusFor is { } focusFor && SelectedPersona is { } persona)
        {
            Focus = focusFor(persona.Persona);
        }
    }

    /// <summary>Fills the Persona drop-down, keeping the choice (or picking the current persona).</summary>
    private void LoadPersonas()
    {
        if (_progress?.Personas is null)
        {
            return;
        }

        string? keep = SelectedPersona?.Persona;
        IReadOnlyList<PersonaChoice> choices = _progress.Personas();
        PersonaChoices.Clear();
        foreach (PersonaChoice choice in choices)
        {
            PersonaChoices.Add(choice);
        }

        OnPropertyChanged(nameof(HasPersonas));
        PersonaChoice? pick = choices.FirstOrDefault(c => c.Persona == keep) ?? choices.FirstOrDefault(c => c.IsCurrent) ?? choices.FirstOrDefault();
        if (!Equals(pick, SelectedPersona))
        {
            SelectedPersona = pick;
        }
    }

    public string ServerName { get; }

    /// <summary>True when the window can name the character's account (not in tests).</summary>
    public bool HasAccounts => _progress?.SetAccount is not null;

    /// <summary>The levels the character reached, from its log (for the level history chart).</summary>
    public IReadOnlyList<EQOverwatch.Core.Leveling.LevelEvent> LevelHistory =>
        _progress?.LevelHistory?.Invoke() ?? Array.Empty<EQOverwatch.Core.Leveling.LevelEvent>();

    public bool HasLevelHistory => LevelHistory.Count >= 2;

    private EQOverwatch.Core.History.RaidDpsTrend? _raidDpsTrend;
    private bool _raidDpsRead;

    /// <summary>The character's raid boss DPS by week (null with fewer than 2 weeks of fights).</summary>
    public EQOverwatch.Core.History.RaidDpsTrend? RaidDpsTrend
    {
        get
        {
            if (!_raidDpsRead)
            {
                _raidDpsRead = true;
                _raidDpsTrend = _progress?.RaidDps?.Invoke();
            }

            return _raidDpsTrend;
        }
    }

    public bool HasRaidDpsTrend => RaidDpsTrend is not null;

    /// <summary>True when the Graphs tab has something to show.</summary>
    public bool HasGraphs => HasLevelHistory || HasRaidDpsTrend;

    /// <summary>"Last 4 weeks 780 DPS against 676 the 4 weeks before (+15%) · 53 raid boss fights".</summary>
    public string RaidDpsSummary => RaidDpsTrend?.Describe(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>The account names already used on this server, for the Account box.</summary>
    public IReadOnlyList<string> AccountNames => _progress?.AccountNames?.Invoke() ?? Array.Empty<string>();

    /// <summary>The account name typed for this character; empty when none. Saved when the box loses focus.</summary>
    public string AccountName
    {
        get => _progress?.Account?.Invoke() ?? string.Empty;
        set
        {
            string name = (value ?? string.Empty).Trim();
            if (_progress?.SetAccount is null || name == AccountName)
            {
                return;
            }

            _progress.SetAccount(name);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AccountNames));
            Rebuild();
        }
    }

    /// <summary>"Same account: Ream, Reamii, Reamiiv", or how to link characters when the account has only this one.</summary>
    [ObservableProperty]
    private string _accountMembers = string.Empty;

    /// <summary>Identifies the window so a second click on the same character reuses it.</summary>
    public string Key => $"{CharacterName}_{ServerName}";

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private bool _onlyWithScroll;

    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>When each file was written, e.g. "Inventory Oct 28 18:12 · Spellbook Oct 28 18:12 · Missing spells not read yet".</summary>
    [ObservableProperty]
    private string _sourceText = string.Empty;

    /// <summary>"Scribed: 168 · Missing: 44 · Scrolls on hand for missing spells: 3".</summary>
    [ObservableProperty]
    private string _missingSummary = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<InventoryRow> _inventoryRows = Array.Empty<InventoryRow>();

    [ObservableProperty]
    private IReadOnlyList<SpellRow> _spellbookRows = Array.Empty<SpellRow>();

    [ObservableProperty]
    private IReadOnlyList<MissingSpellRow> _missingRows = Array.Empty<MissingSpellRow>();

    /// <summary>Missing spells not out on this server yet (later expansion, above the level cap) or never seen anywhere.</summary>
    [ObservableProperty]
    private IReadOnlyList<MissingSpellRow> _hiddenMissingRows = Array.Empty<MissingSpellRow>();

    [ObservableProperty]
    private string _hiddenMissingHeader = string.Empty;

    /// <summary>Hide missing spells the server can't have yet (on by default).</summary>
    [ObservableProperty]
    private bool _onlyAvailable = true;

    [ObservableProperty]
    private string _onlyAvailableText = "Only spells available now";

    /// <summary>"New at level 52: Spell A (Merchant (Zone)) · Spell B (Quest)", or empty.</summary>
    [ObservableProperty]
    private string _newSpellsLine = string.Empty;

    partial void OnOnlyAvailableChanged(bool value) => Rebuild();

    /// <summary>"Reading merchant prices from your logs: 3 of 40…" while the one-time read runs, then empty.</summary>
    [ObservableProperty]
    private string _missingVendorNote = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<KeyRingRow> _keyRingRows = Array.Empty<KeyRingRow>();

    /// <summary>The Inventory tab's picture of the worn gear, bags, bank and shared bank.</summary>
    public InventoryPanelViewModel InventoryPanel { get; } = new();

    /// <summary>Why the chosen persona has no worn gear, or empty.</summary>
    [ObservableProperty]
    private string _inventoryNote = string.Empty;

    /// <summary>Why the Spellbook tab is empty for the chosen persona, or empty.</summary>
    [ObservableProperty]
    private string _spellbookNote = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<SkillRowView> _skillRows = Array.Empty<SkillRowView>();

    [ObservableProperty]
    private IReadOnlyList<TradeskillRowView> _tradeskillRows = Array.Empty<TradeskillRowView>();

    /// <summary>Recipes from <c>/outputfile recipes all</c> that still count toward skill past 300.</summary>
    [ObservableProperty]
    private IReadOnlyList<EQOverwatch.Core.Characters.KnownRecipe> _recipeRows = Array.Empty<EQOverwatch.Core.Characters.KnownRecipe>();

    /// <summary>"42 recipes in 5 tradeskills still give skill-ups past 300." or how to get the list.</summary>
    [ObservableProperty]
    private string _recipeSummary = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<FactionRowView> _factionRows = Array.Empty<FactionRowView>();

    [ObservableProperty]
    private IReadOnlyList<FlagRowView> _flagRows = Array.Empty<FlagRowView>();

    /// <summary>The server's challenge achievements and this character's standing (Frostreaver and Vaniki characters only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChallenges))]
    private IReadOnlyList<ChallengeRowView> _challengeRows = Array.Empty<ChallengeRowView>();

    public bool HasChallenges => ChallengeRows.Count > 0;

    /// <summary>The persona's alternate abilities, A to Z.</summary>
    [ObservableProperty]
    private IReadOnlyList<AaRowView> _aaRows = Array.Empty<AaRowView>();

    [ObservableProperty]
    private string _aaSummary = string.Empty;

    [ObservableProperty]
    private AaRowView? _selectedAa;

    /// <summary>The ability being added or changed, and its rank.</summary>
    [ObservableProperty]
    private string _aaName = string.Empty;

    [ObservableProperty]
    private string _aaRank = "1";

    [ObservableProperty]
    private string _aaStatus = string.Empty;

    private IReadOnlyList<string>? _aaNames;

    /// <summary>Every ability name in the game files, for the name box.</summary>
    public IReadOnlyList<string> AaNameChoices => _aaNames ??= _progress?.Aas?.Names() ?? Array.Empty<string>();

    partial void OnSelectedAaChanged(AaRowView? value)
    {
        if (value is not null)
        {
            AaName = value.Name;
            AaRank = value.Rank.ToString(System.Globalization.CultureInfo.CurrentCulture);
        }
    }

    /// <summary>Adds the ability or changes its rank; the log takes over again when it shows the ability learned later.</summary>
    [RelayCommand]
    private void SaveAa()
    {
        if (_progress?.Aas is not { } aas || AaName.Trim().Length == 0)
        {
            AaStatus = "Type or pick an ability name first.";
            return;
        }

        if (!int.TryParse(AaRank, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out int rank) || rank < 1)
        {
            AaStatus = "The rank must be 1 or more.";
            return;
        }

        aas.Set(PersonaName, AaName.Trim(), rank);
        AaStatus = $"Saved {AaName.Trim()} at rank {rank}.";
        Reload();
    }

    /// <summary>Hides the selected ability until the log shows it learned again.</summary>
    [RelayCommand]
    private void RemoveAa()
    {
        if (_progress?.Aas is not { } aas || SelectedAa is not { } row)
        {
            AaStatus = "Pick an ability in the list first.";
            return;
        }

        aas.Remove(PersonaName, row.Name);
        AaStatus = $"Removed {row.Name}.";
        Reload();
    }

    [ObservableProperty]
    private IReadOnlyList<AchievementRowView> _achievementRows = Array.Empty<AchievementRowView>();

    [ObservableProperty]
    private IReadOnlyList<string> _achievementCategories = new[] { AllCategories };

    [ObservableProperty]
    private string _achievementCategory = AllCategories;

    [ObservableProperty]
    private bool _onlyCompletedAchievements;

    /// <summary>"678 of 5,231 completed", or how to get the file.</summary>
    [ObservableProperty]
    private string _achievementSummary = string.Empty;

    partial void OnAchievementCategoryChanged(string value) => Rebuild();

    partial void OnOnlyCompletedAchievementsChanged(bool value) => Rebuild();

    /// <summary>Hides skills already at their most for the character's class and level.</summary>
    [ObservableProperty]
    private bool _onlyUnmaxedSkills;

    public bool CanForget => _forget is not null;

    partial void OnFilterTextChanged(string value) => Rebuild();

    partial void OnOnlyUnmaxedSkillsChanged(bool value) => Rebuild();

    // The log-based tabs change as the character plays, so they are read again whenever a tab is picked.
    partial void OnSelectedTabIndexChanged(int value)
    {
        Rebuild();
        if (value == PlayedTab)
        {
            LoadPlayed();
        }
    }

    /// <summary>The Played tab's days, newest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<PlayedRowView> _playedRows = Array.Empty<PlayedRowView>();

    /// <summary>"Reading the log…", or how many days and hours the list holds.</summary>
    [ObservableProperty]
    private string _playedStatus = string.Empty;

    private bool _playedLoading;

    /// <summary>The Played tab's read (for tests).</summary>
    public Task PlayedTask { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the play sessions (only what the logs gained since last time) in the background, then fills the Played tab.</summary>
    public void LoadPlayed()
    {
        if (_progress?.Played is null || _playedLoading)
        {
            return;
        }

        _playedLoading = true;
        PlayedStatus = PlayedRows.Count == 0 ? "Reading the log…" : PlayedStatus;
        Func<CancellationToken, IReadOnlyList<EQOverwatch.Core.Session.PlayedDay>> read = _progress.Played();
        PlayedTask = FillPlayedAsync(read);
    }

    private async Task FillPlayedAsync(Func<CancellationToken, IReadOnlyList<EQOverwatch.Core.Session.PlayedDay>> read)
    {
        try
        {
            IReadOnlyList<EQOverwatch.Core.Session.PlayedDay> days = await Task.Run(() => read(CancellationToken.None));
            CultureInfo culture = CultureInfo.CurrentCulture;
            PlayedRows = days.Select(d => PlayedRowView.From(d, culture)).ToList();
            TimeSpan total = TimeSpan.FromTicks(days.Sum(d => d.Played.Ticks));
            PlayedStatus = days.Count == 0
                ? "No play time in the log yet."
                : $"{days.Count.ToString("N0", culture)} day{(days.Count == 1 ? string.Empty : "s")} played · {((int)total.TotalHours).ToString("N0", culture)}h {total.Minutes:00}m in all";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            PlayedStatus = "Couldn't read the log.";
        }
        finally
        {
            _playedLoading = false;
        }
    }

    /// <summary>Forgets the character's saved /outputfile data (after asking), then refreshes the window.</summary>
    [RelayCommand]
    private void Forget()
    {
        _forget?.Invoke();
        Rebuild();
    }

    partial void OnOnlyWithScrollChanged(bool value) => Rebuild();

    /// <summary>Reads this character's files from the game folder again and refreshes the tables.</summary>
    [RelayCommand]
    public void Refresh()
    {
        _store.ScanAll(_eqFolder()); // this character's files, and the other characters' (their scrolls are listed too)
        LoadPersonas();
        Rebuild();
        if (SelectedTabIndex == PlayedTab)
        {
            LoadPlayed();
        }
    }

    /// <summary>Shows what is stored now, without reading the game folder (a file was just read for this character).</summary>
    public void Reload()
    {
        LoadPersonas();
        Rebuild();
    }

    /// <summary>"Oct 28 18:12" in the PC's local time, or "not read yet".</summary>
    public static string Describe(DateTime? utc) =>
        utc is { } value ? value.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.CurrentCulture) : "not read yet";

    private void Rebuild()
    {
        CharacterData? data = _store.Find(CharacterName, ServerName);
        string server = data?.Server ?? ServerName;
        SharedBankData? shared = server.Length > 0 ? _store.FindShared(CharacterName, server) : null;
        List<string> others = shared?.Characters.Where(c => !c.Equals(CharacterName, StringComparison.OrdinalIgnoreCase)).ToList() ?? new List<string>();
        AccountMembers = others.Count > 0
            ? $"Same account: {string.Join(", ", others)}"
            : "Give characters on one account the same name to link their shared bank.";
        string filter = FilterText?.Trim() ?? string.Empty;

        bool Match(string text) => filter.Length == 0 || text.Contains(filter, StringComparison.OrdinalIgnoreCase);

        string className = _classLabel();
        if (string.IsNullOrEmpty(className) && data is not null)
        {
            className = data.ClassCode;
        }

        var details = new List<string>();
        if (!string.IsNullOrEmpty(className))
        {
            details.Add(className);
        }

        if (server.Length > 0)
        {
            details.Add(server);
        }

        Title = details.Count == 0
            ? $"{CharacterName} · Inventory / Profile"
            : $"{CharacterName} ({string.Join(", ", details)}) · Inventory / Profile";

        SourceText = data is null
            ? "No /outputfile data has been read yet."
            : $"Inventory {Describe(data.InventoryUtc)} · Spellbook {Describe(data.SpellbookUtc)} · Missing spells {Describe(data.MissingUtc)}";

        // Worn gear is each persona's own; bags, bank and shared bank are the same for every persona.
        string code = EQOverwatch.Core.Roster.EqClass.Abbreviate(PersonaName);
        bool byPersona = data is not null && code.Length > 0 && data.Worn.Count > 0;
        PersonaWorn? worn = byPersona ? data!.WornFor(code) : null;
        List<InventoryItem> layout = data is null ? new List<InventoryItem>()
            : byPersona ? (worn?.Rows ?? new List<InventoryItem>()).Concat(data.UnwornLayout).ToList()
            : data.InventoryLayout;
        InventoryNote = byPersona && worn is null
            ? $"No worn gear for the {PersonaName} persona yet: type /outputfile inventory in game while it is on. Bags and bank are the same for every persona."
            : string.Empty;

        var items = new List<InventoryItem>();
        if (data is not null)
        {
            items.AddRange(byPersona
                ? (worn?.Rows ?? new List<InventoryItem>()).Where(i => !i.Name.Equals("Empty", StringComparison.OrdinalIgnoreCase))
                    .Concat(data.Inventory.Where(i => !InventoryLayout.IsWornRow(i.Location)))
                : data.Inventory);
        }

        if (shared is not null)
        {
            items.AddRange(shared.Items);
        }

        InventoryPanel.Load(layout, byPersona ? $"Worn ({PersonaName})" : "Worn");
        InventoryRows = items
            .Where(i => Match(i.Name) || Match(i.Where))
            .Select(i => new InventoryRow(i.Where, i.Name, i.ItemId, i.Count))
            .ToList();
        NoteEpicInventory(data);
        LoadEpic();

        // Achievements the log has completed since the achievements file was written count as done.
        var doneInLog = new HashSet<string>(_progress?.AchievementsDone?.Invoke() ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        List<AchievementEntry> achievements = (data?.Achievements ?? new List<AchievementEntry>())
            .Select(a => !a.IsDone && doneInLog.Contains(a.Name) ? a with { Status = "C", StepsDone = a.Steps } : a)
            .ToList();

        // Special keys: the achievements file's completed keys and the keys the log says were added, each once.
        var keyRing = (data?.KeyRing ?? new List<KeyRingEntry>())
            .Select(k => new KeyRingRow(k.Type, k.Name, k.ItemId.ToString(CultureInfo.InvariantCulture)))
            .ToList();
        var seen = new HashSet<string>(keyRing.Select(k => k.Name), StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> specials = achievements.Where(a => a.IsDone && a.Category.Equals(KeysCategory, StringComparison.OrdinalIgnoreCase)).Select(a => a.Name)
            .Concat(_progress?.KeyRingAdds?.Invoke() ?? Array.Empty<string>());
        foreach (string name in specials.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(name))
            {
                keyRing.Add(new KeyRingRow(SpecialKeyType, name, string.Empty));
            }
        }

        KeyRingRows = keyRing.Where(k => Match(k.Name) || Match(k.Type)).ToList();

        var categories = achievements.Select(a => a.Category).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        categories.Insert(0, AllCategories);
        if (!categories.SequenceEqual(AchievementCategories))
        {
            string keep = AchievementCategory;
            AchievementCategories = categories;
            if (!categories.Contains(keep))
            {
                AchievementCategory = AllCategories; // rebuilds again
                return;
            }
        }

        bool allCategories = AchievementCategory is null or AllCategories;
        AchievementRows = achievements
            .Where(a => (allCategories || a.Category.Equals(AchievementCategory, StringComparison.OrdinalIgnoreCase))
                        && (!OnlyCompletedAchievements || a.IsDone)
                        && (Match(a.Name) || Match(a.Category)))
            .Select(a => new AchievementRowView(
                a.Category,
                a.Name,
                a.Status switch { "C" => "Done", "L" => "Locked", _ => "Not done" },
                a.Steps == 0 ? string.Empty : $"{a.StepsDone}/{a.Steps}",
                a.IsDone))
            .ToList();
        int distinct = achievements.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int done = achievements.Where(a => a.IsDone).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        AchievementSummary = data?.AchievementsUtc is null
            ? "No achievements read yet: type /output achievements in game."
            : $"{done:N0} of {distinct:N0} completed · file {Describe(data.AchievementsUtc)}";

        // A persona's own lists come from the files with its class code; with no personas known, the newest lists are shown.
        PersonaBooks? books = data is null ? null
            : code.Length > 0 ? data.Books(code)
            : new PersonaBooks { SpellbookUtc = data.SpellbookUtc, Spellbook = data.Spellbook, MissingUtc = data.MissingUtc, Missing = data.Missing };
        SpellbookRows = (books?.Spellbook ?? new List<SpellListEntry>())
            .Where(s => Match(s.Name))
            .OrderByDescending(s => s.Level) // highest level first, then by name
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new SpellRow(s.Level, s.Name))
            .ToList();

        // A scroll in a bag or bank is named "Spell: <spell>". This character's own (and the shared bank's) come first, then the
        // other characters' on the same server with their name in front, e.g. "Ream: Spell: Sanctuary · General 2 · slot 3".
        // Scrolls on another server cannot be traded over, so they are not listed.
        var holders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void AddScroll(InventoryItem item, string owner)
        {
            if (!item.Name.StartsWith(ScrollPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string spell = item.Name[ScrollPrefix.Length..].Trim();
            if (spell.Length == 0)
            {
                return;
            }

            if (!holders.TryGetValue(spell, out List<string>? list))
            {
                holders[spell] = list = new List<string>();
            }

            list.Add($"{owner}{item.Name} · {item.Where}");
        }

        foreach (InventoryItem item in items)
        {
            AddScroll(item, string.Empty);
        }

        foreach (CharacterData other in _store.All()
                     .Where(c => !c.Name.Equals(CharacterName, StringComparison.OrdinalIgnoreCase)
                                 && (server.Length == 0 || c.Server.Equals(server, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (InventoryItem item in other.Inventory)
            {
                AddScroll(item, $"{other.Name}: ");
            }
        }

        var scrolls = holders.ToDictionary(p => p.Key, p => string.Join("; ", p.Value), StringComparer.OrdinalIgnoreCase);

        List<SpellListEntry> missing = books?.Missing ?? new List<SpellListEntry>();
        int withScroll = missing.Count(m => scrolls.ContainsKey(m.Name));
        // Each spell's sources and the expansion it was first seen in; a spell not yet out on this server (or above its level cap)
        // goes in the hidden list while Only available spells is ticked.
        string era = _progress?.ServerExpansion?.Invoke() ?? string.Empty;
        int? cap = _progress?.LevelCap?.Invoke();
        var shown = new List<MissingSpellRow>();
        var hidden = new List<MissingSpellRow>();
        Dictionary<string, EQOverwatch.Core.Spells.SpellAvailability?> known = Availability(missing, _progress);
        bool anySeen = era.Length > 0 && known.Values.Any(a => a is not null); // a server that is not a TLP has everything: nothing is hidden
        foreach (SpellListEntry m in missing.Where(m => Match(m.Name)).OrderByDescending(m => m.Level).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            EQOverwatch.Core.Spells.SpellAvailability? found = known.GetValueOrDefault(m.Name);
            var row = new MissingSpellRow(m.Level, m.Name, scrolls.GetValueOrDefault(m.Name) ?? None, _progress?.VendorsFor?.Invoke(m.Name) ?? None,
                found?.Since is { } x ? EQOverwatch.Core.Maps.ZoneDirectory.ExpansionName(x) : found is null ? "Never seen" : "—",
                found?.SourceText(null) ?? string.Empty, found?.Tip ?? "Not seen dropping, sold or researched anywhere yet");
            if (OnlyWithScroll && row.Scroll == None)
            {
                continue;
            }

            (IsShown(found, m.Level, anySeen, cap, OnlyAvailable) ? shown : hidden).Add(row);
        }

        MissingRows = shown;
        HiddenMissingRows = hidden;
        HiddenMissingHeader = hidden.Count == 0 ? string.Empty
            : $"{hidden.Count:N0} spell{(hidden.Count == 1 ? string.Empty : "s")} not available on {EQOverwatch.Core.Tlp.ServerNames.Display(ServerName)}"
              + (era.Length > 0 ? $" in {era}" : string.Empty) + " yet, or never seen";
        OnlyAvailableText = era.Length > 0 ? $"Only spells available in {era}" : "Only spells seen on this server";
        NewSpellsLine = _progress?.NewSpellsLine?.Invoke() ?? string.Empty;

        if (_progress is not null)
        {
            SkillRows = _progress.Skills(PersonaName).Where(r => Match(r.Skill) && (!OnlyUnmaxedSkills || !r.IsMaxed)).ToList();
            TradeskillRows = _progress.Tradeskills().Where(r => Match(r.Recipe)).ToList();
            IReadOnlyList<EQOverwatch.Core.Characters.KnownRecipe> recipes = EQOverwatch.Core.Characters.RecipeFiles.Read(_eqFolder(), CharacterName, server);
            RecipeRows = recipes.Where(r => Match(r.Recipe) || Match(r.Tradeskill)).ToList();
            int skills = recipes.Select(r => r.Tradeskill).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            RecipeSummary = recipes.Count == 0
                ? "Type /outputfile recipes all in game to list the recipes that still give skill-ups past 300."
                : $"{recipes.Count:N0} recipe{(recipes.Count == 1 ? string.Empty : "s")} in {skills:N0} tradeskill{(skills == 1 ? string.Empty : "s")} still give skill-ups past 300 (from /outputfile recipes all).";
            FactionRows = _progress.Factions(PersonaName).Where(r => Match(r.Faction) || Match(r.ComesFrom)).ToList();
            FlagRows = (_progress.Flags?.Invoke() ?? Array.Empty<FlagRowView>()).Where(r => Match(r.Flag)).ToList();
            ChallengeRows = (_progress.Challenges?.Invoke() ?? Array.Empty<ChallengeRowView>()).Where(r => Match(r.Goal) || Match(r.Reward)).ToList();
            IReadOnlyList<AaRowView> aas = _progress.Aas?.Rows(PersonaName) ?? Array.Empty<AaRowView>();
            AaRows = aas.Where(r => Match(r.Name)).ToList();
            int points = aas.Sum(r => int.TryParse(r.Points, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out int p) ? p : 0);
            AaSummary = aas.Count == 0
                ? "No alternate abilities yet: they come from the log's \"You have gained the ability\" and \"You have improved\" lines, or add them here."
                : $"{aas.Count:N0} abilities · {points:N0} points spent (from the logs)";
        }

        MissingSummary = books?.MissingUtc is null
            ? (code.Length > 0
                ? $"No missing spells for the {PersonaName} persona yet: type /outputfile missingspells in game while it is on."
                : "Missing spells have not been read yet.")
            : $"Scribed: {books.Spellbook.Count:N0} · Missing: {missing.Count:N0} · Scrolls on hand for missing spells: {withScroll:N0}";
        MissingVendorNote = _progress?.VendorStatus?.Invoke() ?? string.Empty;
        SpellbookNote = books?.SpellbookUtc is null && code.Length > 0
            ? $"No spellbook for the {PersonaName} persona yet: type /outputfile spellbook in game while it is on."
            : string.Empty;
    }

    private static Dictionary<string, EQOverwatch.Core.Spells.SpellAvailability?> Availability(IEnumerable<SpellListEntry> missing, CharacterProgressSource? source) =>
        missing.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(n => n, n => source?.SpellAvailable?.Invoke(n), StringComparer.OrdinalIgnoreCase);

    /// <summary>Shown when nothing is filtered, or the spell is out on the server now and not above its level cap (unless seen there).</summary>
    public static bool IsShown(EQOverwatch.Core.Spells.SpellAvailability? found, int level, bool filter, int? cap, bool onlyAvailable) =>
        !onlyAvailable || !filter || (found?.Available == true && (cap is not { } c || level <= c || found.SeenHere));

    /// <summary>Each missing spell and whether Missing Spells shows it (false: in the hidden list).</summary>
    public static IReadOnlyList<(string Name, bool Shown)> MissingSplit(IEnumerable<SpellListEntry> missing, CharacterProgressSource? source, bool onlyAvailable)
    {
        List<SpellListEntry> list = missing.ToList();
        Dictionary<string, EQOverwatch.Core.Spells.SpellAvailability?> known = Availability(list, source);
        bool filter = !string.IsNullOrEmpty(source?.ServerExpansion?.Invoke()) && known.Values.Any(a => a is not null);
        int? cap = source?.LevelCap?.Invoke();
        return list.Select(m => (m.Name, IsShown(known.GetValueOrDefault(m.Name), m.Level, filter, cap, onlyAvailable))).ToList();
    }
}
