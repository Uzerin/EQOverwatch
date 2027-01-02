using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Dkp;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.App.ViewModels;

/// <summary>One of your characters, as the DKP tab needs it.</summary>
public sealed record DkpOwnCharacter(string Name, string Server, string LogPath, bool IsRetired = false);

/// <summary>What the DKP tab needs from the app.</summary>
public sealed class DkpHost
{
    public required Func<DateTime> Now { get; init; }
    public required Func<IReadOnlyList<DkpOwnCharacter>> Characters { get; init; }

    /// <summary>The characters heard from in the last 60 seconds, the newest first.</summary>
    public required Func<IReadOnlyList<DkpOwnCharacter>> Active { get; init; }
    public required Func<string> Folder { get; init; }
    public required Func<string, string, bool> Confirm { get; init; }
    public required Action<string> Copy { get; init; }
    public required Action<string> Speak { get; init; }
    public required Action Save { get; init; }

    /// <summary>A small notice without sound (title, text).</summary>
    public Action<string, string> Notify { get; init; } = (_, _) => { };

    /// <summary>Your characters on that server that are in a raid now: since when, and who else is in it as far as the log tells.</summary>
    public Func<string, IReadOnlyList<DkpRaid>> Raids { get; init; } = _ => Array.Empty<DkpRaid>();

    /// <summary>Every item name Overwatch knows.</summary>
    public Func<IEnumerable<string>> ItemNames { get; init; } = () => Array.Empty<string>();

    /// <summary>Whether a text is a zone's name.</summary>
    public Func<string, bool> IsZone { get; init; } = _ => false;
}

public sealed record DkpRaid(string Character, DateTime? Joined, IReadOnlyCollection<string> Members);

public sealed record DkpGuildRow(DkpGuildSetting Guild)
{
    public string Label => $"{Guild.Name} ({TlpServers.Find(Guild.Server)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Guild.Server)}){(Guild.IsTest ? " · TEST" : string.Empty)}";

    public override string ToString() => Label;
}

/// <summary>A member. Alts stand under their main; while alts share its DKP, only the main shows a balance.</summary>
public sealed record DkpMemberRow(string Name, string Main, string Rank, string Class, int Level, double? Dkp, string Percent30, string Percent90, string Joined, double Sort30, double Sort90, bool IsMine, bool IsUnderMain, DkpEarnsMark? Mark)
{
    public bool IsBelowZero => Dkp < 0;

    public string? NameTip => Main.Length > 0 ? $"Alt of {Main}" : null;
}

/// <summary>The Earns DKP checkbox of a member. It changes in place, so the list keeps its scroll position and sorting while the leader ticks boxes.</summary>
public sealed class DkpEarnsMark(string name, bool on) : ObservableObject
{
    public string Name { get; } = name;

    public bool On { get; private set; } = on;

    /// <summary>Always raised: a box clicked for a change the service refused has to go back.</summary>
    public void Show(bool on)
    {
        On = on;
        OnPropertyChanged(nameof(On));
    }
}

/// <summary>A line of the history every member sees. Names: everyone in a tick.</summary>
public sealed record DkpLogRow(long Id, string When, string Who, string Change, string What, string By, string Names)
{
    public bool HasNames => Names.Length > 0;
}

public sealed record DkpHistoryRow(string When, string Change, string Reason, string By, bool IsLoss);

public sealed record DkpTickRow(DkpTick Tick, string When, double Dkp, int Players, string By, string State, string Names);

public sealed record DkpItemRow(DkpItem Item, string When, string Name, string Winner, double Dkp, string By, string State);

public sealed record DkpWaitingRow(DkpWaiting Waiting, string Names, string Note, string SameLabel)
{
    public bool CanPart => Waiting.CanPart;
}

/// <summary>An alt without a main, or a member the last complete dump didn't list.</summary>
public sealed record DkpFixRow(string Name, string Rank, string Note, string Why);

/// <summary>One of your characters on the guild's roster, and what its public note should say.</summary>
public sealed record DkpOwnRow(string Name, string Status, string NoteToCopy, bool CanCopy);

/// <summary>A raid dump that can be awarded as a tick.</summary>
public sealed record DkpPendingTick(string FileName, DateTime Taken, IReadOnlyList<string> Names, int InGuild, double Dkp)
{
    public string Title => $"Raid dump at {Taken.ToString("t", CultureInfo.CurrentCulture)}{(Taken.Date == DateTime.Today ? string.Empty : Taken.ToString(", MMM d", CultureInfo.CurrentCulture))}";
    public string Players => $"{InGuild} in the guild{(Names.Count > InGuild ? $", {Names.Count - InGuild} from outside left out" : string.Empty)}";
    public string Worth => $"{Dkp.ToString("0.##", CultureInfo.CurrentCulture)} DKP each";
}

public sealed partial class DkpJoinChoice : ObservableObject
{
    public required string Name { get; init; }

    [ObservableProperty]
    private bool _isChosen = true;
}

public sealed partial class DkpValueRow : ObservableObject
{
    public int Number { get; init; }
    public string Expansion => ZoneDirectory.ExpansionName(Number);

    [ObservableProperty]
    private string _starts = string.Empty;

    [ObservableProperty]
    private string _dkp = string.Empty;

    [ObservableProperty]
    private string _minimum = string.Empty;
}

/// <summary>One line of what a member is asked to confirm.</summary>
public sealed record DkpConfirmLine(string Label, string Names);

/// <summary>A rank that may have been renamed, for the guild leader to answer.</summary>
public sealed record DkpRankAskRow(DkpRankAsk Ask, string Text);

public sealed partial class DkpRankRow : ObservableObject
{
    public static IReadOnlyList<string> Roles { get; } = new[] { "Officer", "Raid Leader", "Member" };

    public required string Rank { get; init; }
    public int Members { get; init; }
    public IReadOnlyList<string> Choices => Roles;

    [ObservableProperty]
    private string _role = "Member";
}

/// <summary>A guild dump in the game folder a guild can be made from.</summary>
public sealed record DkpDumpChoice(string Guild, string Server, string Path, DateTime Taken, IReadOnlyList<GuildDumpRow> Rows)
{
    public string Label => $"{Guild} ({TlpServers.Find(Server)?.Name ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Server)}), {Taken.ToString("g", CultureInfo.CurrentCulture)}, {Rows.Count} members";

    public override string ToString() => Label;
}

/// <summary>
/// The DKP tab: a guild's raid ticks, balances, attendance, items won and history. Everything is kept by the service behind the guild's
/// invite code; nothing here uses the sharing ids. What a player may do is decided by the service from the rank of the character acted as.
/// </summary>
public sealed partial class DkpViewModel : ObservableObject
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LeaderLookEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan RaidGoesOn = TimeSpan.FromMinutes(90);
    private static readonly TimeSpan NewTick = TimeSpan.FromHours(1);

    /// <summary>The History tab's place among the DKP tabs.</summary>
    public const int HistoryTab = 5;
    private static readonly TimeSpan SameDump = TimeSpan.FromMinutes(2);
    private readonly DkpHost _host;
    private readonly List<DkpGuildSetting> _joined = new();
    private readonly HashSet<string> _done = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DkpPendingTick>> _pending = new();
    private DkpState? _state;
    private DateTime _nextLook;
    private bool _filling;
    private long _remindedFor;
    private long _warnedFor;
    private bool _visible;
    private bool _foundOld;
    private long _logRev;
    private HashSet<long>? _seenTicks;
    private DkpGuildSetting? _looked;

    public DkpViewModel(DkpHost host) => _host = host;

    /// <summary>Set by the app; tests give a fake.</summary>
    public IDkpClient? Client { get; set; }

    /// <summary>The last thing asked of the service (for tests).</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public DkpState? State => _state;

    public ObservableCollection<DkpGuildRow> Guilds { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGuild))]
    [NotifyPropertyChangedFor(nameof(IsNotIn))]
    private DkpGuildRow? _selectedGuild;

    public bool HasGuild => SelectedGuild is not null;

    /// <summary>The join and create panel: always there without a guild, else opened with Add Guild.</summary>
    [ObservableProperty]
    private bool _isAdding = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotIn))]
    private bool _isActive;

    /// <summary>A guild is picked, but this PC isn't let in (yet): it can be taken off the list.</summary>
    public bool IsNotIn => HasGuild && !IsActive;

    [ObservableProperty]
    private IReadOnlyList<string> _actingChoices = Array.Empty<string>();

    [ObservableProperty]
    private string? _acting;

    [ObservableProperty]
    private string _roleText = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private bool _isProblem;

    [ObservableProperty]
    private string _tickText = string.Empty;

    /// <summary>Guild leader.</summary>
    [ObservableProperty]
    private bool _isLeader;

    /// <summary>May enter items won: guild leader, officer or raid leader.</summary>
    [ObservableProperty]
    private bool _canRaid;

    /// <summary>Guild leader or officer: only they turn raid dumps into ticks.</summary>
    [ObservableProperty]
    private bool _isOfficer;

    [ObservableProperty]
    private bool _isTest;

    [ObservableProperty]
    private IReadOnlyList<DkpPendingTick> _pendingTicks = Array.Empty<DkpPendingTick>();

    [ObservableProperty]
    private IReadOnlyList<DkpMemberRow> _members = Array.Empty<DkpMemberRow>();

    [ObservableProperty]
    private DkpMemberRow? _selectedMember;

    [ObservableProperty]
    private string _memberFilter = string.Empty;

    [ObservableProperty]
    private string _historyTitle = "Pick a member to see their history.";

    [ObservableProperty]
    private IReadOnlyList<DkpHistoryRow> _historyRows = Array.Empty<DkpHistoryRow>();

    [ObservableProperty]
    private string _changeAmount = string.Empty;

    [ObservableProperty]
    private string _changeReason = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DkpTickRow> _ticks = Array.Empty<DkpTickRow>();

    [ObservableProperty]
    private DkpTickRow? _selectedTick;

    [ObservableProperty]
    private IReadOnlyList<DkpItemRow> _items = Array.Empty<DkpItemRow>();

    [ObservableProperty]
    private DkpItemRow? _selectedItem;

    [ObservableProperty]
    private string _itemFilter = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _memberNames = Array.Empty<string>();

    [ObservableProperty]
    private string _winner = string.Empty;

    [ObservableProperty]
    private string _itemName = string.Empty;

    [ObservableProperty]
    private string _itemDkp = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DkpOwnRow> _ownRows = Array.Empty<DkpOwnRow>();

    public bool HasUnlinkedAlts => UnlinkedAlts.Count > 0;

    public bool HasMissing => Missing.Count > 0;

    public bool HasWaiting => Waiting.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnlinkedAlts))]
    private IReadOnlyList<DkpFixRow> _unlinkedAlts = Array.Empty<DkpFixRow>();

    [ObservableProperty]
    private DkpFixRow? _selectedAlt;

    [ObservableProperty]
    private string _altMain = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissing))]
    private IReadOnlyList<DkpFixRow> _missing = Array.Empty<DkpFixRow>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaiting))]
    private IReadOnlyList<DkpWaitingRow> _waiting = Array.Empty<DkpWaitingRow>();

    /// <summary>The shared history, newest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<DkpLogRow> _guildLog = Array.Empty<DkpLogRow>();

    [ObservableProperty]
    private bool _hasOlder;

    [ObservableProperty]
    private int _innerTab;

    partial void OnInnerTabChanged(int value)
    {
        if (value == HistoryTab && Work.IsCompleted && _state is { } state && _logRev != state.Rev)
        {
            Work = ReadLogAsync(false);
        }
    }

    /// <summary>For officers: the leader left or has another rank, and who leads now has to be named.</summary>
    [ObservableProperty]
    private string _leaderChangeText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _newLeaderChoices = Array.Empty<string>();

    [ObservableProperty]
    private string? _newLeader;

    /// <summary>What another member has to confirm; empty when nothing waits.</summary>
    [ObservableProperty]
    private string _confirmTitle = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DkpConfirmLine> _confirmLines = Array.Empty<DkpConfirmLine>();

    [ObservableProperty]
    private string _confirmProgress = string.Empty;

    [ObservableProperty]
    private bool _canSayYes;

    [ObservableProperty]
    private bool _canSayNo;

    [ObservableProperty]
    private bool _canStopChange;

    [ObservableProperty]
    private bool _canPretendConfirm;

    [ObservableProperty]
    private IReadOnlyList<DkpRankAskRow> _rankAsks = Array.Empty<DkpRankAskRow>();

    private (string Guild, int Number, int No) _toldNo;

    [ObservableProperty]
    private string _inviteCode = string.Empty;

    [ObservableProperty]
    private bool _showInviteCode;

    public string InviteCodeText => InviteCode.Length == 0 ? string.Empty : ShowInviteCode ? $"{InviteCode[..4]}-{InviteCode[4..]}" : "••••-••••";

    partial void OnInviteCodeChanged(string value) => OnPropertyChanged(nameof(InviteCodeText));

    partial void OnShowInviteCodeChanged(bool value) => OnPropertyChanged(nameof(InviteCodeText));

    [ObservableProperty]
    private bool _shareAlts = true;

    [ObservableProperty]
    private string _interval = "60";

    [ObservableProperty]
    private string _bidTime = "2 min";

    public ObservableCollection<DkpValueRow> Values { get; } = new();

    public ObservableCollection<DkpRankRow> Ranks { get; } = new();

    [ObservableProperty]
    private string _leaderRankText = string.Empty;

    [ObservableProperty]
    private string _importText = string.Empty;

    // ---- joining and creating

    [ObservableProperty]
    private string _joinCode = string.Empty;

    [ObservableProperty]
    private string _joinGuild = string.Empty;

    public ObservableCollection<DkpJoinChoice> JoinCharacters { get; } = new();

    [ObservableProperty]
    private IReadOnlyList<DkpDumpChoice> _dumpChoices = Array.Empty<DkpDumpChoice>();

    [ObservableProperty]
    private DkpDumpChoice? _selectedDump;

    [ObservableProperty]
    private IReadOnlyList<string> _createCharacters = Array.Empty<string>();

    [ObservableProperty]
    private string? _createAs;

    [ObservableProperty]
    private bool _createTest;

    /// <summary>What each rank of the chosen dump may do; the leader sets it before creating the guild.</summary>
    public ObservableCollection<DkpRankRow> CreateRanks { get; } = new();

    // ---- settings

    public void Restore(AppSettings settings)
    {
        _joined.Clear();
        _joined.AddRange((settings.DkpGuilds ?? new()).Where(g => g.Id.Length > 0 && g.Key.Length > 0));
        _done.Clear();
        _done.UnionWith(settings.DkpDoneDumps ?? new());
        ShowBidWindow = settings.DkpBidWindow;
        SayBidding = settings.DkpBidVoice;
        (BidWindowLeft, BidWindowTop) = (settings.DkpBidLeft, settings.DkpBidTop);
        ShowGuilds(settings.DkpGuild);
    }

    public void Save(AppSettings settings)
    {
        settings.DkpGuilds = _joined.Count == 0 ? null : _joined.ToList();
        settings.DkpGuild = SelectedGuild?.Guild.Id;
        settings.DkpBidWindow = ShowBidWindow;
        settings.DkpBidVoice = SayBidding;
        (settings.DkpBidLeft, settings.DkpBidTop) = (BidWindowLeft, BidWindowTop);
        settings.DkpDoneDumps = _done.Count == 0 ? null : _done.OrderByDescending(Stamp, StringComparer.Ordinal).Take(200).ToList();
    }

    private static string Stamp(string done) => done.Length < 19 ? done : done[^19..];

    private void ShowGuilds(string? id)
    {
        _filling = true;
        Guilds.Clear();
        foreach (DkpGuildSetting guild in _joined)
        {
            Guilds.Add(new DkpGuildRow(guild));
        }

        SelectedGuild = Guilds.FirstOrDefault(g => g.Guild.Id == id) ?? Guilds.FirstOrDefault();
        IsAdding = SelectedGuild is null;
        _filling = false;
        Clear();
    }

    partial void OnSelectedGuildChanged(DkpGuildRow? value)
    {
        if (_filling)
        {
            return;
        }

        Clear();
        _host.Save();
        if (value is not null)
        {
            IsAdding = false;
            Work = LookAsync();
        }
    }

    partial void OnActingChanged(string? value)
    {
        if (_filling || SelectedGuild is not { } row)
        {
            return;
        }

        row.Guild.ActingAs = value;
        _host.Save();
        ShowRole();
        ShowPending();
    }

    private void Clear()
    {
        _state = null;
        _nextLook = default;
        _filling = true;
        Acting = null;
        ActingChoices = Array.Empty<string>();
        SelectedMember = null;
        _filling = false;
        IsActive = IsLeader = CanRaid = IsOfficer = IsTest = false;
        RoleText = TickText = InviteCode = string.Empty;
        ShowChange();
        ShowInviteCode = false;
        Members = Array.Empty<DkpMemberRow>();
        Ticks = Array.Empty<DkpTickRow>();
        Items = Array.Empty<DkpItemRow>();
        PendingTicks = Array.Empty<DkpPendingTick>();
        HistoryRows = Array.Empty<DkpHistoryRow>();
        GuildLog = Array.Empty<DkpLogRow>();
        HasOlder = false;
        _logRev = 0;
        _seenTicks = null;
        Waiting = Array.Empty<DkpWaitingRow>();
        OwnRows = Array.Empty<DkpOwnRow>();
        UnlinkedAlts = Missing = Array.Empty<DkpFixRow>();
        HistoryTitle = "Pick a member to see their history.";
        ClearBidding();
        Tell(string.Empty, false);
    }

    private void Tell(string text, bool problem)
    {
        Status = text;
        IsProblem = problem;
    }

    // ---- asking the service

    private DkpCaller Caller(DkpGuildSetting guild, string? acting = null) => new(guild.Key, acting ?? guild.ActingAs);

    /// <summary>Runs one request and says what went wrong, if anything.</summary>
    private async Task Try(Func<IDkpClient, Task> run)
    {
        if (Client is not { } client)
        {
            return;
        }

        try
        {
            await run(client);
        }
        catch (DkpRefusedException ex)
        {
            Tell(ex.Message, true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Tell("The Overwatch service could not be reached. Try again in a moment.", true);
        }
    }

    /// <summary>Asks for something to be done as the chosen character, then reads the guild again.</summary>
    private Task Act(string action, object body, string? done = null, Action<JsonElement>? then = null) => Work = Try(async client =>
    {
        if (SelectedGuild?.Guild is not { } guild)
        {
            return;
        }

        JsonElement answer = await client.PostAsync($"{guild.Id}/{action}", Caller(guild), body);
        await ReadStateAsync(client, guild);
        if (done is not null)
        {
            Tell(done, false);
        }

        then?.Invoke(answer);
    });

    private Task LookAsync() => Try(async client =>
    {
        if (SelectedGuild?.Guild is { } guild)
        {
            _nextLook = _host.Now() + LookEvery;
            await ReadStateAsync(client, guild);
            if (IsActive)
            {
                await ReadBidsAsync(client, guild);
            }
        }
    });

    [RelayCommand]
    private Task RefreshGuild() => Work = LookAsync();

    private async Task ReadStateAsync(IDkpClient client, DkpGuildSetting guild)
    {
        long have = _state is { } old && old.Id == guild.Id ? old.Rev : 0;
        DkpState? state;
        try
        {
            state = (await client.GetAsync(have > 0 ? $"{guild.Id}?have={have.ToString(CultureInfo.InvariantCulture)}" : guild.Id, Caller(guild))).Deserialize<DkpState>();
        }
        catch (DkpRefusedException ex) when (ex.Status is 403 or 404)
        {
            if (SelectedGuild?.Guild == guild)
            {
                Clear();
            }

            throw;
        }

        if (state is null || SelectedGuild?.Guild != guild || state.Same)
        {
            return;
        }

        _state = state;
        Show(state, guild);
        TellNewTicks(state, guild);
        await AddNewExpansionsAsync(client, guild, state);
        if (InnerTab == HistoryTab && IsActive)
        {
            await ReadLogPageAsync(client, guild, false);
        }
    }

    /// <summary>A new tick: says whether you were counted, so a raider left out finds out while the raid still goes on.</summary>
    private void TellNewTicks(DkpState state, DkpGuildSetting guild)
    {
        if (!IsActive)
        {
            return;
        }

        bool first = _seenTicks is null;
        _seenTicks ??= new HashSet<long>();
        long from = Unix(_host.Now() - NewTick);
        foreach (DkpTick tick in state.Ticks!.Where(t => _seenTicks.Add(t.Id) && !first && !t.Undone && t.Time >= from && t.Names.Count > 0))
        {
            DateTime at = DateTimeOffset.FromUnixTimeSeconds(tick.Time).LocalDateTime;
            string time = at.ToString("t", CultureInfo.CurrentCulture), worth = tick.Dkp.ToString("0.##", CultureInfo.CurrentCulture);
            var names = tick.Names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<string> there = state.Members!.Where(m => m.IsMine && names.Contains(m.Name)).Select(m => m.Name).ToList();
            List<string> counted = there.Except(tick.Idle ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase).ToList();
            if (counted.Count > 0)
            {
                _host.Notify($"Raid tick {time}: +{worth} DKP", string.Join(", ", counted));
            }
            else if (there.Count > 0)
            {
                _host.Notify($"Raid tick {time}: no DKP", $"Counted for attendance, but {string.Join(", ", there)} {(there.Count == 1 ? "doesn't" : "don't")} earn DKP. The guild leader sets who does.");
            }
            else if (_host.Raids(guild.Server).FirstOrDefault(r => r.Joined <= at && state.Members!.Any(m => m.IsMine && m.Name.Equals(r.Character, StringComparison.OrdinalIgnoreCase)) && r.Members.Any(names.Contains)) is { } raid)
            {
                _host.Notify($"Not counted in the {time} raid tick", $"{raid.Character} was in this raid but not in the tick. Tell an officer.");
            }
        }
    }

    private Task ReadLogAsync(bool older) => Try(async client =>
    {
        if (SelectedGuild?.Guild is { } guild)
        {
            await ReadLogPageAsync(client, guild, older);
        }
    });

    [RelayCommand]
    private Task ShowOlder() => Work = ReadLogAsync(true);

    private async Task ReadLogPageAsync(IDkpClient client, DkpGuildSetting guild, bool older)
    {
        long rev = _state?.Rev ?? 0;
        long before = older && GuildLog.Count > 0 ? GuildLog[^1].Id : 0;
        JsonElement answer = await client.GetAsync(before > 0 ? $"{guild.Id}/log?before={before.ToString(CultureInfo.InvariantCulture)}" : guild.Id + "/log", Caller(guild));
        if (SelectedGuild?.Guild != guild)
        {
            return;
        }

        IEnumerable<DkpLogRow> rows = answer.GetProperty("rows").Deserialize<List<DkpLogLine>>()!.Select(LogRow);
        GuildLog = (before > 0 ? GuildLog.Concat(rows) : rows).ToList();
        HasOlder = answer.GetProperty("more").GetBoolean();
        _logRev = rev;
    }

    private static DkpLogRow LogRow(DkpLogLine l)
    {
        string tick = l.At > 0 ? DateTimeOffset.FromUnixTimeSeconds(l.At).LocalDateTime.ToString("MMM d, ", CultureInfo.CurrentCulture) + DateTimeOffset.FromUnixTimeSeconds(l.At).LocalDateTime.ToString("t", CultureInfo.CurrentCulture) : string.Empty;
        string what = l.Kind switch
        {
            "award" => $"Tick from the raid dump of {tick}",
            "delete" => $"Deleted the tick of {tick}",
            "adjust" => $"Correction: {l.Text}",
            "import" => "Balance imported",
            "bids" => $"Bids for {l.Text}",
            _ => System.Text.RegularExpressions.Regex.Replace(l.Text, @"\{x:(\d{1,2})\}", m => ZoneDirectory.ExpansionName(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))),
        };
        return new DkpLogRow(l.Id, When(l.Time), l.Kind == "bids" ? l.Names.Count == 1 ? "1 bid" : $"{l.Names.Count} bids" : l.Names.Count > 0 ? $"{l.Names.Count} characters" : l.Name, l.Change == 0 ? string.Empty : Signed(l.Change), what + (l.Undone ? " (undone)" : string.Empty), l.By, TickNames(l.Names, l.Idle));
    }

    /// <summary>Everyone in a tick, the ones who earned nothing last.</summary>
    private static string TickNames(IReadOnlyList<string> names, IReadOnlyList<string>? idle) => idle is not { Count: > 0 } ? string.Join(", ", names)
        : $"{string.Join(", ", names.Except(idle))}. Without DKP: {string.Join(", ", idle)}";

    // ---- showing it

    private static string When(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("MMM d, ", CultureInfo.CurrentCulture) + DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("t", CultureInfo.CurrentCulture);

    private static string Percent(double? value) => value is { } v ? v.ToString("0", CultureInfo.CurrentCulture) + "%" : "—";

    private static string Signed(double value) => (value > 0 ? "+" : value < 0 ? "−" : string.Empty) + Math.Abs(value).ToString("0.##", CultureInfo.CurrentCulture);

    private static int RoleOrder(string role) => role switch { "leader" => 0, "officer" => 1, "raid" => 2, _ => 3 };

    /// <summary>A character was retired or brought back.</summary>
    public void OwnCharactersChanged()
    {
        if (_state is { } state && SelectedGuild?.Guild is { } guild && state.Id == guild.Id && IsActive)
        {
            Show(state, guild);
        }
    }

    private void Show(DkpState state, DkpGuildSetting guild)
    {
        IsTest = state.IsTest;
        ShowLinkIn(guild);
        IsActive = state.Status == "active" && state.Members is not null;
        if (!IsActive)
        {
            Tell(state.Status == "declined" ? "The guild leader declined your request." : "Waiting for your guild leader to approve you.", state.Status == "declined");
            return;
        }

        if (Status.Length == 0 || IsProblem || Status.StartsWith("Waiting", StringComparison.Ordinal))
        {
            Tell(string.Empty, false);
        }

        IReadOnlyList<DkpMember> all = state.Members!;
        List<DkpMember> mine = all.Where(m => m.IsMine).OrderBy(m => RoleOrder(m.Role)).ThenBy(m => m.IsAlt).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
        // A retired character is left out, unless none of the others has its rank in the guild.
        var retired = _host.Characters().Where(c => c.IsRetired && c.Server.Equals(guild.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int best = mine.Where(m => !retired.Contains(m.Name)).Select(m => RoleOrder(m.Role)).DefaultIfEmpty(int.MaxValue).Min();
        mine.RemoveAll(m => retired.Contains(m.Name) && RoleOrder(m.Role) >= best);
        _filling = true;
        ActingChoices = mine.Select(m => m.Name).ToList();
        Acting = mine.FirstOrDefault(m => m.Name == guild.ActingAs)?.Name ?? mine.FirstOrDefault()?.Name;
        _filling = false;
        if (guild.ActingAs != Acting)
        {
            guild.ActingAs = Acting;
            _host.Save();
        }

        ShowMembers();
        MemberNames = all.Where(m => m.State != "left").Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        long selectedTick = SelectedTick?.Tick.Id ?? 0;
        Ticks = state.Ticks!.Select(t => new DkpTickRow(t, When(t.Time), t.Dkp, t.Count, t.By, t.Undone ? "Deleted" : string.Empty, TickNames(t.Names, t.Idle))).ToList();
        SelectedTick = Ticks.FirstOrDefault(t => t.Tick.Id == selectedTick);
        ShowItems();
        Waiting = (state.Waiting ?? Array.Empty<DkpWaiting>()).Select(w => new DkpWaitingRow(w, string.Join(", ", w.Names),
            w.HappensAt > 0 ? $"An officer approved this. It happens {When(w.HappensAt)}, or when a second officer approves."
            : w.CanPart ? w.Has is { Count: > 0 } has ? $"{string.Join(", ", has)} {(has.Count == 1 ? "is" : "are")} in already on another PC. Who is asking?" : "More characters for a PC that shares a player with another one. Whose are they?"
            : w.AnotherPc ? "Already joined on another PC. Approving lets this PC act as these characters too, so ask them first."
            : w.MoreCharacters ? "More characters of a player who has joined." : string.Empty,
            !w.CanPart ? "Approve" : mine.Count > 0 && w.Has?.Any(n => MyPlayers(n)) == true ? "My Other PC" : "Same Player")).ToList();
        InviteCode = state.Code;
        OwnRows = mine.Select(m => OwnRow(m, mine)).ToList();
        UnlinkedAlts = all.Where(m => m.IsAlt && m.Main.Length == 0 && m.State == "here").Select(m => new DkpFixRow(m.Name, m.Rank, m.Note, "Its note names no main, or more than one")).ToList();
        Missing = all.Where(m => m.State == "missing").Select(m => new DkpFixRow(m.Name, m.Rank, m.Note, "Not in the last guild dump")).ToList();
        ShowSettings(state);
        ShowOffer(state, guild);
        ShowRole();
        ShowPending();
    }

    private static DkpOwnRow OwnRow(DkpMember m, List<DkpMember> mine)
    {
        string main = mine.FirstOrDefault(x => x.Main.Length > 0)?.Main ?? mine.FirstOrDefault(x => !x.IsAlt)?.Name ?? string.Empty;
        return !m.IsAlt ? new DkpOwnRow(m.Name, m.Main.Length > 0 ? $"✓ Alt of {m.Main}" : "Main (no ALT mark)", string.Empty, false)
            : m.Main.Length > 0 ? new DkpOwnRow(m.Name, $"✓ Alt of {m.Main}", string.Empty, false)
            : new DkpOwnRow(m.Name, "Not linked to a main", main.Length > 0 ? $"Alt - {main}" : string.Empty, main.Length > 0);
    }

    private void ShowMembers()
    {
        if (_state?.Members is not { } all)
        {
            return;
        }

        string filter = MemberFilter.Trim();
        bool share = _state.Settings!.Share;
        string? selected = SelectedMember?.Name;
        List<DkpMemberRow> rows = all.Where(m => m.State != "left" || (m.Dkp != 0 && !(share && m.Main.Length > 0)))
            .GroupBy(m => m.Main.Length > 0 ? m.Main : m.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => filter.Length == 0 || g.Any(m => m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(g => g.FirstOrDefault(m => m.Main.Length == 0)?.Dkp ?? g.Max(m => m.Dkp)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g =>
            {
                bool main = g.Any(m => m.Main.Length == 0);
                return g.OrderBy(m => m.Main.Length > 0).ThenByDescending(m => m.Dkp).ThenBy(m => m.Name, StringComparer.Ordinal)
                    .Select(m => new DkpMemberRow(m.Name, m.Main, m.State == "left" ? "Left the guild" : m.Rank, m.Class, m.Level, share && main && m.Main.Length > 0 ? null : m.Dkp, Percent(m.Percent30), Percent(m.Percent90),
                        m.Joined ? "Yes" : string.Empty, m.Percent30 ?? -1, m.Percent90 ?? -1, m.IsMine, main && m.Main.Length > 0, m.State == "left" ? null : new DkpEarnsMark(m.Name, m.Earns)));
            }).ToList();
        if (rows.Count == Members.Count && rows.Zip(Members).All(p => p.First with { Mark = null } == p.Second with { Mark = null } && p.First.Mark is null == p.Second.Mark is null))
        {
            foreach ((DkpMemberRow now, DkpMemberRow shown) in rows.Zip(Members))
            {
                shown.Mark?.Show(now.Mark!.On);
            }

            return;
        }

        Members = rows;
        SelectedMember = Members.FirstOrDefault(m => m.Name == selected);
    }

    private void ShowItems()
    {
        string filter = ItemFilter.Trim();
        long selected = SelectedItem?.Item.Id ?? 0;
        Items = (_state?.Items ?? Array.Empty<DkpItem>())
            .Where(i => filter.Length == 0 || i.Item.Contains(filter, StringComparison.OrdinalIgnoreCase) || i.Winner.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(i => new DkpItemRow(i, When(i.Time), i.Item, i.Winner, i.Dkp, i.By, i.Undone ? "Undone" : string.Empty)).ToList();
        SelectedItem = Items.FirstOrDefault(i => i.Item.Id == selected);
    }

    partial void OnMemberFilterChanged(string value) => ShowMembers();

    partial void OnItemFilterChanged(string value) => ShowItems();

    private string Role => _state?.Members?.FirstOrDefault(m => m.Name == Acting)?.Role ?? "member";

    private void ShowRole()
    {
        string role = Role;
        IsLeader = IsActive && role == "leader";
        IsOfficer = IsActive && role is "leader" or "officer";
        CanRaid = IsActive && role is "leader" or "officer" or "raid";
        RoleText = !IsActive ? string.Empty : role switch { "leader" => "Guild leader", "officer" => "Officer", "raid" => "Raid leader", _ => "Member" };
        ShowChange();
    }

    /// <summary>The cards above the tabs: what members confirm, naming a new leader, and ranks that may have been renamed.</summary>
    private void ShowChange()
    {
        DkpLeaderChange? change = IsActive ? _state?.Change : null;
        IReadOnlyList<DkpMember> all = _state?.Members ?? Array.Empty<DkpMember>();
        bool named = change is { To.Length: > 0 };
        string Names(string role) => string.Join(", ", all.Where(m => m.Role == role && m.State == "here").Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal)) is { Length: > 0 } names ? names : "Nobody";

        ConfirmTitle = !named ? string.Empty : change!.IsNew ? $"Is this right for {_state!.Name}?" : $"Is {change.To} your new guild leader?";
        ConfirmLines = !named ? Array.Empty<DkpConfirmLine>()
            : change!.IsNew ? new[] { new DkpConfirmLine("Guild leader", change.To), new DkpConfirmLine("Officers", Names("officer")), new DkpConfirmLine("Raid leaders", Names("raid")) }
            : new[] { new DkpConfirmLine("Guild leader until now", change.From), new DkpConfirmLine("New guild leader", change.To), new DkpConfirmLine("Named by", change.Who) };
        ConfirmProgress = !named ? string.Empty
            : (change!.IsNew ? "Another member has to confirm this. Ticks and bidding start after that." : "Another member has to confirm this.")
              + (change.No.Count > 0 ? $" Not right, says {string.Join(", ", change.No)}." : string.Empty)
              + (change.IsNew && IsLeader ? " You can still change what each rank may do on the Settings tab." : string.Empty);
        CanSayYes = named && change!.CanConfirm && change.Said != "yes";
        CanSayNo = named && change!.CanConfirm && change.Said != "no";
        CanStopChange = change is { IsNew: false } && IsOfficer;
        CanPretendConfirm = IsTest && named;

        LeaderChangeText = change is { IsNew: false } && !named && IsOfficer
            ? $"{change.Who}'s guild dump shows that {change.From} {(change.Left ? "isn't in the guild any more" : "has another rank now")}. Who is the guild leader now? Another member confirms it."
            : string.Empty;
        string? picked = NewLeader;
        NewLeaderChoices = LeaderChangeText.Length == 0 ? Array.Empty<string>() : all.Where(m => m.Joined && m.State == "here").Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        NewLeader = picked is not null && NewLeaderChoices.Contains(picked) ? picked
            : all.FirstOrDefault(m => m.Rank == _state?.Settings?.LeaderRank && m.Name != change?.From && NewLeaderChoices.Contains(m.Name))?.Name;

        RankAsks = !IsLeader ? Array.Empty<DkpRankAskRow>() : (_state?.Settings?.Asks ?? Array.Empty<DkpRankAsk>()).Select(a => new DkpRankAskRow(a,
            $"{a.Count} {(a.Count == 1 ? "member" : "members")} of the rank {a.Old} {(a.Count == 1 ? "is" : "are")} {a.Now} now. Is {a.Now} the same rank with a new name? {a.Old} may act as {RoleLabel(a.Role)}; until you answer, {a.Now} acts as Member.")).ToList();

        if (change is { IsNew: true } && IsLeader && change.No.Count > 0 && _toldNo != (_state!.Id, change.Number, change.No.Count))
        {
            _toldNo = (_state.Id, change.Number, change.No.Count);
            _host.Notify("The guild's leaders aren't right", $"{string.Join(", ", change.No)} said so on the DKP tab. Check what each rank may do on its Settings tab.");
        }
    }

    private static string RoleLabel(string role) => role switch { "officer" => "Officer", "raid" => "Raid Leader", _ => "Member" };

    private static string RoleKey(string label) => label switch { "Officer" => "officer", "Raid Leader" => "raid", _ => "member" };

    partial void OnSelectedMemberChanged(DkpMemberRow? value)
    {
        if (_filling)
        {
            return;
        }

        if (value is null)
        {
            HistoryRows = Array.Empty<DkpHistoryRow>();
            HistoryTitle = "Pick a member to see their history.";
            return;
        }

        Work = ReadHistoryAsync(value.Name);
    }

    private Task ReadHistoryAsync(string name) => Try(async client =>
    {
        if (SelectedGuild?.Guild is not { } guild)
        {
            return;
        }

        JsonElement answer = await client.GetAsync($"{guild.Id}/history?name={Uri.EscapeDataString(name)}", Caller(guild));
        if (SelectedMember?.Name != name || SelectedGuild?.Guild != guild)
        {
            return;
        }

        HistoryTitle = $"{name}'s history";
        HistoryRows = answer.GetProperty("rows").Deserialize<List<DkpChange>>()!
            .Select(r => new DkpHistoryRow(When(r.Time), Signed(r.Change), r.Name == name ? r.Reason : $"{r.Reason} ({r.Name})", r.By, r.Change < 0)).ToList();
    });

    // ---- ticks

    private double WorthAt(long unix) => _state?.Settings?.Values.Where(v => v.From <= unix && v.Dkp is not null).Select(v => v.Dkp!.Value).LastOrDefault() ?? 0;

    private static long Unix(DateTime local) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeSeconds();

    private void ShowPending()
    {
        if (SelectedGuild?.Guild is not { } guild || _state?.Members is not { } members || !IsOfficer || !_pending.TryGetValue(guild.Id, out List<DkpPendingTick>? list))
        {
            PendingTicks = Array.Empty<DkpPendingTick>();
            return;
        }

        var here = members.Where(m => m.State != "left").Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        list.RemoveAll(p => _done.Contains(guild.Id + "|" + p.FileName) || _state.Ticks!.Any(t => !t.Undone && Math.Abs(t.Time - Unix(p.Taken)) <= SameDump.TotalSeconds));
        PendingTicks = list.OrderBy(p => p.Taken).Select(p => p with { InGuild = p.Names.Count(here.Contains), Dkp = WorthAt(Unix(p.Taken)) }).Where(p => p.InGuild > 0).ToList();
    }

    [RelayCommand]
    private Task Award(DkpPendingTick? tick) => tick is null ? Task.CompletedTask : Work = Try(async client =>
    {
        if (SelectedGuild?.Guild is not { } guild)
        {
            return;
        }

        JsonElement answer = await client.PostAsync($"{guild.Id}/tick", Caller(guild), new { t = Unix(tick.Taken), names = tick.Names });
        if (answer.TryGetProperty("soon", out JsonElement soon))
        {
            if (!_host.Confirm("Award this tick?", $"A tick was already awarded for {When(soon.GetInt64())}, less than half an interval from this one. Award this one too?"))
            {
                return;
            }

            answer = await client.PostAsync($"{guild.Id}/tick", Caller(guild), new { t = Unix(tick.Taken), names = tick.Names, sure = true });
        }

        Finish(guild, tick);
        await ReadStateAsync(client, guild);
        int idle = answer.TryGetProperty("idle", out JsonElement without) ? without.GetInt32() : 0;
        Tell($"{answer.GetProperty("dkp").GetDouble().ToString("0.##", CultureInfo.CurrentCulture)} DKP awarded to {answer.GetProperty("players").GetInt32()} {(answer.GetProperty("players").GetInt32() == 1 ? "player" : "players")}."
            + (idle > 0 ? $" {idle} {(idle == 1 ? "character was there but doesn't" : "characters were there but don't")} earn DKP." : string.Empty), false);
    });

    [RelayCommand]
    private void SkipTick(DkpPendingTick? tick)
    {
        if (tick is not null && SelectedGuild?.Guild is { } guild)
        {
            Finish(guild, tick);
            ShowPending();
        }
    }

    private void Finish(DkpGuildSetting guild, DkpPendingTick tick)
    {
        // Dumps within two minutes of each other are the same tick.
        foreach (DkpPendingTick p in _pending.GetValueOrDefault(guild.Id)?.Where(p => (p.Taken - tick.Taken).Duration() <= SameDump) ?? Array.Empty<DkpPendingTick>())
        {
            _done.Add(guild.Id + "|" + p.FileName);
        }

        _host.Save();
    }

    [RelayCommand]
    private Task DeleteTick() => SelectedTick is { Tick.Undone: false } row
        && _host.Confirm("Delete this tick?", $"Takes back {row.Dkp:0.##} DKP from everyone who got it on {row.When}, and it no longer counts for attendance. Every member still sees it in the history as deleted.")
            ? Act("undotick", new { id = row.Tick.Id }, "Tick deleted.")
            : Task.CompletedTask;

    // ---- dumps

    /// <summary>The logs say the game wrote this file: a raid dump can become a tick, and a guild dump updates the roster.</summary>
    public void OnFileWritten(string character, string fileName)
    {
        if (_joined.Count > 0 && Client is not null)
        {
            Work = TakeDumpAsync(character, fileName);
        }
    }

    private async Task TakeDumpAsync(string character, string fileName)
    {
        bool raid = RaidRosterStore.TryParseFileName(fileName, out string server, out DateTime taken);
        string guildName = string.Empty;
        if (!raid && !GuildRoster.TryParseFileName(fileName, out guildName, out server, out taken))
        {
            return;
        }

        List<DkpGuildSetting> guilds = _joined.Where(g => g.Server.Equals(server, StringComparison.OrdinalIgnoreCase) && (raid || g.Name.Equals(guildName, StringComparison.OrdinalIgnoreCase))
            && !_done.Contains(g.Id + "|" + fileName)).ToList();
        if (guilds.Count == 0)
        {
            return;
        }

        string path = Path.Combine(_host.Folder(), fileName);
        List<string> logs = _host.Characters().Where(c => c.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Name.Equals(character, StringComparison.OrdinalIgnoreCase)).Select(c => c.LogPath).ToList();
        (string? problem, string[] lines) = await Task.Run(() =>
        {
            try
            {
                string? wrong = DumpCheck.Problem(path, taken, DumpCheck.LoggedAt(logs, fileName));
                return (wrong, wrong is null ? File.ReadAllLines(path) : Array.Empty<string>());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ("The dump could not be read.", Array.Empty<string>());
            }
        });

        if (problem is not null)
        {
            if (SelectedGuild is { } shown && guilds.Contains(shown.Guild))
            {
                Tell($"{fileName} isn't used: {problem}", true);
            }

            return;
        }

        foreach (DkpGuildSetting guild in guilds)
        {
            if (raid)
            {
                AddPending(guild, fileName, taken, lines);
            }
            else
            {
                await SendGuildDumpAsync(guild, character, fileName, lines);
            }
        }

        ShowPending();
    }

    private void AddPending(DkpGuildSetting guild, string fileName, DateTime taken, string[] lines)
    {
        List<string> names = RaidRosterStore.ParseMembers(lines).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!_pending.TryGetValue(guild.Id, out List<DkpPendingTick>? list))
        {
            _pending[guild.Id] = list = new List<DkpPendingTick>();
        }

        // Of dumps within two minutes of each other, the one with the most raiders is kept.
        if (names.Count == 0 || list.Any(p => (p.Taken - taken).Duration() <= SameDump && p.Names.Count >= names.Count))
        {
            return;
        }

        list.RemoveAll(p => (p.Taken - taken).Duration() <= SameDump);
        list.Add(new DkpPendingTick(fileName, taken, names, 0, 0));
    }

    private Task SendGuildDumpAsync(DkpGuildSetting guild, string character, string fileName, string[] lines) => Try(async client =>
    {
        DkpState? state = _state?.Id == guild.Id ? _state : null;
        if (state is null)
        {
            state = (await client.GetAsync(guild.Id, Caller(guild))).Deserialize<DkpState>();
        }

        // As the character who made the dump when its rank may send it, else as the one acted as.
        DkpMember? sender = state?.Members?.Where(m => m.IsMine && m.Role is "leader" or "officer")
            .OrderByDescending(m => m.Name.Equals(character, StringComparison.OrdinalIgnoreCase)).ThenByDescending(m => m.Name == guild.ActingAs).FirstOrDefault(m => m.IsMine);
        List<GuildDumpRow> rows = DkpText.ReadGuildDump(lines);
        if (sender is null || rows.Count == 0)
        {
            return;
        }

        JsonElement answer = await client.PostAsync(guild.Id + "/dump", Caller(guild, sender.Name), new { members = rows.Select(DkpText.ToSend) });
        _done.Add(guild.Id + "|" + fileName);
        _host.Save();
        if (SelectedGuild?.Guild != guild)
        {
            return;
        }

        await ReadStateAsync(client, guild);
        string problem = answer.GetProperty("problem").GetString() ?? string.Empty;
        string leader = answer.GetProperty("leader").GetString() ?? string.Empty;
        int missing = answer.GetProperty("missing").GetInt32();
        Tell(string.Join(" ", new[] { $"Guild dump read: {answer.GetProperty("members").GetInt32()} members.", problem, missing > 0 ? $"{missing} are missing from it: see the Alts tab." : string.Empty, leader }.Where(t => t.Length > 0)), problem.Length > 0);
    });

    /// <summary>Once after the start: dumps of the last 24 hours made while the app was closed.</summary>
    private async Task FindOldDumpsAsync()
    {
        string folder = _host.Folder();
        if (_joined.Count == 0 || folder.Length == 0 || !Directory.Exists(folder))
        {
            return;
        }

        DateTime from = _host.Now().ToLocalTime().AddDays(-1);
        List<string> files = await Task.Run(() =>
        {
            try
            {
                var found = Directory.EnumerateFiles(folder, "*_*-*-*.txt").Select(f => Path.GetFileName(f)!)
                    .Select(f => RaidRosterStore.TryParseFileName(f, out _, out DateTime t) ? (File: f, Taken: t, Guild: string.Empty)
                        : GuildRoster.TryParseFileName(f, out string g, out string s, out t) ? (File: f, Taken: t, Guild: g + "|" + s) : (File: f, Taken: DateTime.MinValue, Guild: string.Empty))
                    .Where(f => f.Taken >= from).ToList();
                return found.Where(f => f.Guild.Length == 0).Concat(found.Where(f => f.Guild.Length > 0).GroupBy(f => f.Guild).Select(g => g.MaxBy(f => f.Taken)))
                    .OrderBy(f => f.Taken).Select(f => f.File).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new List<string>();
            }
        });
        foreach (string file in files)
        {
            await TakeDumpAsync(string.Empty, file);
        }
    }

    // ---- every second

    /// <summary>The tab was opened or left.</summary>
    public void SetVisible(bool visible)
    {
        if (visible && !_visible)
        {
            _nextLook = default;
            if (IsAdding)
            {
                ReadDumpChoices();
            }
        }

        _visible = visible;
    }

    public void OnTimer()
    {
        DateTime now = _host.Now();
        if (Client is null || SelectedGuild?.Guild is not { } guild)
        {
            return;
        }

        BiddingTimer(now);

        long unix = new DateTimeOffset(now.ToUniversalTime()).ToUnixTimeSeconds();
        long last = _state?.Ticks?.Where(t => !t.Undone).Select(t => t.Time).DefaultIfEmpty(0).Max() ?? 0;
        bool raidGoesOn = last > 0 && unix - last < RaidGoesOn.TotalSeconds;
        bool mine = _host.Active().Any(c => c.Server.Equals(guild.Server, StringComparison.OrdinalIgnoreCase));
        bool first = !_foundOld && (_visible || mine);
        // While the tab is open or one of your characters is in a raid: every five minutes. Leaders and officers who play look once an hour.
        if (Work.IsCompleted && (first || (now >= _nextLook && (_visible || (mine && (raidGoesOn || _host.Raids(guild.Server).Count > 0))))
                || (mine && IsOfficer && now >= _nextLook - LookEvery + LeaderLookEvery)))
        {
            _nextLook = now + LookEvery;
            Work = first ? StartAsync() : LookAsync();
        }

        int interval = _state?.Settings?.Interval ?? 0;
        TickText = IsOfficer && interval > 0 && raidGoesOn ? $"Next tick {When(last + (interval * 60))}" : string.Empty;
        if (TickText.Length > 0 && mine && unix >= last + (interval * 60) && _remindedFor != last && PendingTicks.Count == 0)
        {
            _remindedFor = last;
            _host.Speak("Raid tick due. Make a raid dump.");
        }

        if (_state?.Change is { IsNew: false } change && mine && (change.To.Length == 0 ? IsOfficer : CanSayYes && change.Said.Length == 0) && _warnedFor != change.Number)
        {
            _warnedFor = change.Number;
            _host.Speak("A guild leader change is waiting on the DKP tab.");
        }
        else if (_state is { Change: null })
        {
            _warnedFor = 0;
        }
    }

    private async Task StartAsync()
    {
        _foundOld = true;
        await LookAsync();
        await FindOldDumpsAsync();
    }

    // ---- members, items, alts

    [RelayCommand]
    private async Task SetEarns(DkpEarnsMark? mark)
    {
        if (mark is null)
        {
            return;
        }

        bool on = !mark.On;
        await Act("earn", new { name = mark.Name, on }, $"{mark.Name} {(on ? "earns" : "no longer earns")} DKP from the next tick.");
        ShowMembers();
    }

    [RelayCommand]
    private Task ChangeDkp()
    {
        if (SelectedMember is not { } member)
        {
            Tell("Pick a member first.", true);
            return Task.CompletedTask;
        }

        if (!Number(ChangeAmount, out double change))
        {
            Tell("Type how much DKP to add, or take away with a minus.", true);
            return Task.CompletedTask;
        }

        return Act("adjust", new { name = member.Name, change, reason = ChangeReason }, $"{member.Name}: {Signed(change)} DKP.", _ =>
        {
            ChangeAmount = ChangeReason = string.Empty;
            Work = ReadHistoryAsync(member.Name);
        });
    }

    private static bool Number(string text, out double value) =>
        double.TryParse(text.Trim().Replace('−', '-'), NumberStyles.Number, CultureInfo.CurrentCulture, out value);

    [RelayCommand]
    private Task AddItem()
    {
        if (!Number(ItemDkp, out double dkp))
        {
            Tell("Type how much DKP it cost.", true);
            return Task.CompletedTask;
        }

        string winner = Winner.Trim(), item = ItemName.Trim();
        return Act("item", new { name = winner, item, dkp }, $"{winner} won {item} for {dkp:0.##} DKP.", _ => Winner = ItemName = ItemDkp = string.Empty);
    }

    [RelayCommand]
    private Task UndoItem() => SelectedItem is { Item.Undone: false } row
        && _host.Confirm("Undo this item?", $"Gives {row.Winner} {row.Dkp:0.##} DKP back for {row.Name}. The history keeps both.")
            ? Act("undoitem", new { id = row.Item.Id }, "Item undone.")
            : Task.CompletedTask;

    [RelayCommand]
    private void CopyNote(DkpOwnRow? row)
    {
        if (row is { CanCopy: true })
        {
            _host.Copy(row.NoteToCopy);
            Tell($"Copied. Put it in {row.Name}'s public note, mark it as ALT, then make a new guild dump.", false);
        }
    }

    /// <summary>More of your characters that are on the roster join without the code.</summary>
    [RelayCommand]
    private Task AddCharacters()
    {
        if (_state?.Members is not { } members || SelectedGuild?.Guild is not { } guild)
        {
            return Task.CompletedTask;
        }

        var own = _host.Characters().Where(c => !c.IsRetired && c.Server.Equals(guild.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> names = members.Where(m => !m.IsMine && m.State != "left" && own.Contains(m.Name)).Select(m => m.Name).Except(_state.Asked ?? Array.Empty<string>()).ToList();
        if (names.Count == 0)
        {
            Tell(_state.Asked is { Count: > 0 } asked ? $"{string.Join(", ", asked)}: waiting for the guild leader." : "All your characters on the roster are in already.", false);
            return Task.CompletedTask;
        }

        return Claim(names);
    }

    private Task Claim(List<string> names)
    {
        return Act("claim", new { names }, null, a =>
        {
            int added = a.GetProperty("added").GetInt32(), waiting = a.GetProperty("waiting").GetInt32();
            Tell(added + waiting == 0 ? $"{string.Join(", ", names)}: another player has joined with that already. Ask your guild leader." : $"{added} added{(waiting > 0 ? $", {waiting} waiting for the guild leader" : string.Empty)}.", added + waiting == 0);
        });
    }

    [RelayCommand]
    private Task LinkAlt() => SelectedAlt is not { } alt ? Task.CompletedTask
        : AltMain.Trim().Length == 0 ? Problem("Type the main's name.")
        : Act("link", new { name = alt.Name, main = AltMain.Trim() }, $"{alt.Name} is {AltMain.Trim()}'s alt.", _ => AltMain = string.Empty);

    [RelayCommand]
    private Task MakeMain() => SelectedAlt is { } alt ? Act("link", new { name = alt.Name, main = string.Empty }, $"{alt.Name} counts as a main.") : Task.CompletedTask;

    private Task Problem(string text)
    {
        Tell(text, true);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task MembersLeft() => Missing.Count > 0 && _host.Confirm("Did they leave the guild?", $"{Missing.Count} members aren't in the last guild dump. Mark them as left? They get no more ticks; their DKP and history are kept.")
        ? Act("left", new { names = Missing.Select(m => m.Name) }, "Marked as left.")
        : Task.CompletedTask;

    [RelayCommand]
    private Task MembersStayed() => Missing.Count > 0 ? Act("left", new { names = Missing.Select(m => m.Name), keep = true }, "Kept.") : Task.CompletedTask;

    // ---- the guild leader's settings

    [RelayCommand]
    private Task Approve(DkpWaitingRow? row) => row is null ? Task.CompletedTask
        : row.Waiting is { AnotherPc: true, CanPart: false } && !_host.Confirm("Approve another PC?", $"{string.Join(", ", row.Waiting.Has ?? row.Waiting.Names)} already joined. Approving lets this second PC act as {row.Names} too. Did they tell you they are joining from another PC?") ? Task.CompletedTask
        : Act("approve", new { id = row.Waiting.Id }, null, a => Tell(a.TryGetProperty("wait", out JsonElement at) ? $"It happens {When(at.GetInt64())}, or when a second officer approves." : $"{row.Names} can use the guild's DKP now.", false));

    /// <summary>The PC belongs to someone else: the characters it named move to that player.</summary>
    [RelayCommand]
    private Task ApproveApart(DkpWaitingRow? row) => row is null ? Task.CompletedTask : Act("approve", new { id = row.Waiting.Id, apart = true }, $"{row.Names} can use the guild's DKP now, as another player.");

    [RelayCommand]
    private Task Decline(DkpWaitingRow? row) => row is null ? Task.CompletedTask : Act("approve", new { id = row.Waiting.Id, no = true }, $"{row.Names} declined.");

    [RelayCommand]
    private Task RemovePlayer() => SelectedMember is { } m && _host.Confirm("Remove their access?", $"{m.Name} and all characters of that player can't use the guild's DKP until they join again. Their DKP stays.")
        ? Act("remove", new { name = m.Name }, $"{m.Name}'s access removed.") : Task.CompletedTask;

    [RelayCommand]
    private Task StopLeaderChange() => Act("stopchange", new { }, "The leader change was stopped.");

    [RelayCommand]
    private Task NameLeader() => NewLeader is { } name ? Act("newleader", new { name }, $"Another member has to confirm {name}.") : Problem("Pick who leads the guild now. They have to join with the invite code first.");

    [RelayCommand]
    private Task SayYes() => _state?.Change is { } change ? Act("confirm", new { ok = true, n = change.Number }, "Confirmed.") : Task.CompletedTask;

    [RelayCommand]
    private Task SayNo() => _state?.Change is { } change ? Act("confirm", new { ok = false, n = change.Number }, "Everyone in the guild's DKP can see that you said this isn't right.") : Task.CompletedTask;

    [RelayCommand]
    private Task SameRank(DkpRankAskRow? row) => row is null ? Task.CompletedTask : Act("rank", new { name = row.Ask.Now, same = true }, $"{row.Ask.Now} acts as {RoleLabel(row.Ask.Role)}.");

    [RelayCommand]
    private Task DifferentRank(DkpRankAskRow? row) => row is null ? Task.CompletedTask : Act("rank", new { name = row.Ask.Now, same = false }, $"{row.Ask.Now} isn't {row.Ask.Old}. Its role is on the Settings tab.");

    [RelayCommand]
    private void CopyInviteCode()
    {
        if (InviteCode.Length == 8)
        {
            _host.Copy($"{InviteCode[..4]}-{InviteCode[4..]}");
            Tell("Invite code copied.", false);
        }
    }

    [RelayCommand]
    private Task NewInviteCode() => _host.Confirm("Make a new invite code?", "The old code stops working. Everyone who has joined stays in.") ? Act("newcode", new { }, "New invite code made.") : Task.CompletedTask;

    [RelayCommand]
    private Task Import()
    {
        List<(string Name, double Dkp)> rows = DkpText.ParseBalances(ImportText);
        if (rows.Count == 0)
        {
            return Problem("Paste lines with a name and a DKP balance first.");
        }

        var send = rows.Select(r => new { n = r.Name, d = r.Dkp }).ToList();
        return Work = Try(async client =>
        {
            if (SelectedGuild?.Guild is not { } guild)
            {
                return;
            }

            JsonElement look = await client.PostAsync(guild.Id + "/import", Caller(guild), new { rows = send });
            List<string> unknown = look.GetProperty("unknown").Deserialize<List<string>>()!;
            string left = unknown.Count == 0 ? string.Empty : $"\n\n{unknown.Count} names aren't in the guild and are left out: {string.Join(", ", unknown.Take(20))}{(unknown.Count > 20 ? ", …" : string.Empty)}";
            if (!_host.Confirm("Import these balances?", $"Sets the DKP of {look.GetProperty("players").GetInt32()} players to the pasted numbers ({look.GetProperty("changes").GetInt32()} change). The history shows each one.{left}"))
            {
                return;
            }

            await client.PostAsync(guild.Id + "/import", Caller(guild), new { rows = send, really = true });
            ImportText = string.Empty;
            await ReadStateAsync(client, guild);
            Tell("Balances imported.", false);
        });
    }

    [RelayCommand]
    private Task PretendLeaderChange() => OwnRows.Select(o => o.Name).FirstOrDefault(n => _state?.Members?.Any(m => m.Name == n && m.Role != "leader") == true) is { } other
        ? Act("pretend", new { name = other }, $"Pretending a guild dump shows {other} as the new leader.")
        : Problem("You need a second character of yours in the test guild.");

    [RelayCommand]
    private Task PretendConfirm() => Act("pretendconfirm", new { }, "A made-up member confirmed.");

    [RelayCommand]
    private Task DeleteGuild() => SelectedGuild is { } row && _host.Confirm("Delete this guild's DKP?", $"Deletes {row.Label} for everyone: every balance, tick, item and its history. This can't be undone.")
        ? Work = Try(async client =>
        {
            await client.PostAsync(row.Guild.Id + "/delete", Caller(row.Guild), new { });
            Forget(row.Guild);
            Tell("Deleted.", false);
        })
        : Task.CompletedTask;

    [RelayCommand]
    private Task LeaveGuild() => SelectedGuild is { } row && _host.Confirm("Leave this guild's DKP?", $"This PC leaves {row.Label}. Your DKP stays with the guild.")
        ? Work = Try(async client =>
        {
            try
            {
                await client.PostAsync(row.Guild.Id + "/leave", Caller(row.Guild), new { });
            }
            catch (DkpRefusedException ex) when (ex.Status is 403 or 404)
            {
                // not let in, or the guild is gone: only forgotten here
            }

            Forget(row.Guild);
        })
        : Task.CompletedTask;

    private void Forget(DkpGuildSetting guild)
    {
        _joined.Remove(guild);
        _pending.Remove(guild.Id);
        _done.RemoveWhere(d => d.StartsWith(guild.Id + "|", StringComparison.Ordinal));
        ShowGuilds(null);
        _host.Save();
    }

    // ---- joining and creating

    [RelayCommand]
    private void AddGuild()
    {
        IsAdding = !IsAdding || !HasGuild;
        if (IsAdding)
        {
            ReadDumpChoices();
        }
    }

    [RelayCommand]
    private Task FindGuild() => Work = Try(async client =>
    {
        JoinGuild = string.Empty;
        JoinCharacters.Clear();
        List<DkpOwnCharacter> own = _host.Characters().Where(c => !c.IsRetired).ToList();
        string key = HttpDkpClient.NewKey();
        JsonElement a = await client.PostAsync("join", new DkpCaller(key, null), new { code = JoinCode, names = own.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase), look = true });
        var looked = new DkpGuildSetting { Id = a.GetProperty("id").GetString()!, Key = key, Name = a.GetProperty("name").GetString()!, Server = a.GetProperty("server").GetString()!, IsTest = a.GetProperty("test").GetBoolean() };
        if (_joined.Any(g => g.Id == looked.Id && (_state?.Id != g.Id || _state.Status == "active")))
        {
            Tell("You joined this guild already.", false);
            return;
        }

        var roster = a.GetProperty("names").Deserialize<List<string>>()!.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in own.Where(c => c.Server.Equals(looked.Server, StringComparison.OrdinalIgnoreCase) && roster.Contains(c.Name)).Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal))
        {
            JoinCharacters.Add(new DkpJoinChoice { Name = name });
        }

        _looked = looked;
        JoinGuild = new DkpGuildRow(looked).Label;
        Tell(JoinCharacters.Count == 0 ? "None of your characters are on this guild's roster. Ask an officer to make a new guild dump." : string.Empty, JoinCharacters.Count == 0);
    });

    [RelayCommand]
    private Task Join() => _looked is not { } guild || JoinCharacters.All(c => !c.IsChosen) ? Problem("Find the guild with its invite code first, and keep at least one character.") : Work = Try(async client =>
    {
        // Asking again uses the same key, so the leader sees one request.
        if (_joined.FirstOrDefault(g => g.Id == guild.Id) is { } before)
        {
            guild = before;
        }

        guild.NotAdded = NullIfEmpty(JoinCharacters.Where(c => !c.IsChosen).Select(c => c.Name));
        await client.PostAsync("join", new DkpCaller(guild.Key, null), new { code = JoinCode, names = JoinCharacters.Where(c => c.IsChosen).Select(c => c.Name) });
        Added(guild);
        JoinCode = JoinGuild = string.Empty;
        JoinCharacters.Clear();
        _looked = null;
        await ReadStateAsync(client, guild);
    });

    private void Added(DkpGuildSetting guild)
    {
        if (!_joined.Contains(guild))
        {
            _joined.Add(guild);
        }

        ShowGuilds(guild.Id);
        _host.Save();
    }

    /// <summary>The newest dump of each guild in the game folder that lists one of your characters.</summary>
    public void ReadDumpChoices()
    {
        string folder = _host.Folder();
        ILookup<string, string> own = _host.Characters().Where(c => !c.IsRetired).ToLookup(c => c.Server, c => c.Name, StringComparer.OrdinalIgnoreCase);
        var found = new List<DkpDumpChoice>();
        try
        {
            if (folder.Length > 0 && Directory.Exists(folder))
            {
                foreach (var dumps in Directory.EnumerateFiles(folder, "*_*-*-*.txt")
                             .Select(f => GuildRoster.TryParseFileName(f, out string g, out string s, out DateTime t) ? (Path: f, Guild: g, Server: s, Taken: t) : default)
                             .Where(f => f.Path is not null).GroupBy(f => (f.Guild.ToLowerInvariant(), f.Server)))
                {
                    var d = dumps.MaxBy(f => f.Taken);
                    List<GuildDumpRow> rows = DkpText.ReadGuildDump(File.ReadLines(d.Path));
                    if (rows.Any(r => own[d.Server].Contains(r.Member.Name, StringComparer.OrdinalIgnoreCase)))
                    {
                        found.Add(new DkpDumpChoice(d.Guild, d.Server, d.Path, d.Taken, rows));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        string? before = SelectedDump?.Path;
        DumpChoices = found.OrderByDescending(d => d.Taken).ToList();
        SelectedDump = DumpChoices.FirstOrDefault(d => d.Path == before) ?? DumpChoices.FirstOrDefault();
    }

    partial void OnSelectedDumpChanged(DkpDumpChoice? value)
    {
        if (value is null)
        {
            CreateCharacters = Array.Empty<string>();
            CreateOthers.Clear();
            HasCreateOthers = false;
            CreateAs = null;
            CreateRanks.Clear();
            return;
        }

        var own = _host.Characters().Where(c => !c.IsRetired && c.Server.Equals(value.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<GuildDumpRow> mine = value.Rows.Where(r => own.Contains(r.Member.Name)).OrderByDescending(r => LooksLikeLeader(r.Member.Rank)).ThenBy(r => r.Member.Name, StringComparer.Ordinal).ToList();
        CreateCharacters = mine.Select(r => r.Member.Name).ToList();
        CreateRanks.Clear(); // another guild: start from the guesses
        CreateOthers.Clear();
        CreateAs = null;
        CreateAs = CreateCharacters.FirstOrDefault();
    }

    partial void OnCreateAsChanged(string? value)
    {
        if (value is null || SelectedDump is not { } dump)
        {
            return;
        }

        HashSet<string> left = CreateOthers.Where(c => !c.IsChosen).Select(c => c.Name).ToHashSet();
        CreateOthers.Clear();
        foreach (string name in CreateCharacters.Where(c => c != value))
        {
            CreateOthers.Add(new DkpJoinChoice { Name = name, IsChosen = !left.Contains(name) });
        }

        HasCreateOthers = CreateOthers.Count > 0;

        // Any names will do; the usual ones only fill in the first choice.
        Dictionary<string, string> chosen = CreateRanks.ToDictionary(r => r.Rank, r => r.Role);
        CreateRanks.Clear();
        foreach (var rank in dump.Rows.Where(r => r.Member.Name != value).GroupBy(r => r.Member.Rank)
                     .Select(g => new DkpRankRow { Rank = g.Key, Members = g.Count(), Role = chosen.TryGetValue(g.Key, out string? role) ? role : Guess(g.Key) })
                     .OrderBy(r => RoleOrder(RoleKey(r.Role))).ThenBy(r => r.Rank, StringComparer.Ordinal))
        {
            CreateRanks.Add(rank);
        }
    }

    private static string Guess(string rank) => rank.Contains("raid lead", StringComparison.OrdinalIgnoreCase) ? "Raid Leader" : rank.Contains("officer", StringComparison.OrdinalIgnoreCase) ? "Officer" : "Member";

    private static bool LooksLikeLeader(string rank) => rank.Contains("leader", StringComparison.OrdinalIgnoreCase) && !rank.Contains("raid", StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private Task Create()
    {
        if (SelectedDump is not { } dump || dump.Rows.FirstOrDefault(r => r.Member.Name == CreateAs) is not { } me)
        {
            return Problem("Make a guild dump in the game first: in the guild window, click Dump.");
        }

        return Work = Try(async client =>
        {
            List<string> logs = _host.Characters().Where(c => c.Server.Equals(dump.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.LogPath).ToList();
            string file = Path.GetFileName(dump.Path);
            string? wrong = await Task.Run(() => DumpCheck.Problem(dump.Path, dump.Taken, DumpCheck.LoggedAt(logs, file)));
            if (wrong is not null)
            {
                Tell(wrong, true);
                return;
            }

            var guild = new DkpGuildSetting { Key = HttpDkpClient.NewKey(), Name = dump.Guild, Server = dump.Server, IsTest = CreateTest, ActingAs = me.Member.Name, NotAdded = NullIfEmpty(CreateOthers.Where(c => !c.IsChosen).Select(c => c.Name)) };
            JsonElement a = await client.PostAsync("create", Caller(guild), new
            {
                name = dump.Guild,
                server = dump.Server,
                @as = me.Member.Name,
                names = CreateOthers.Where(c => c.IsChosen).Select(c => c.Name).Prepend(me.Member.Name),
                members = dump.Rows.Select(DkpText.ToSend),
                test = CreateTest,
                ranks = CreateRanks.ToDictionary(r => r.Rank, r => RoleKey(r.Role)),
                values = DkpText.DefaultValues(dump.Server, DateOnly.FromDateTime(_host.Now())),
            });
            guild.Id = a.GetProperty("id").GetString()!;
            _done.Add(guild.Id + "|" + file);
            Added(guild);
            await ReadStateAsync(client, guild);
            string problem = a.GetProperty("problem").GetString() ?? string.Empty;
            Tell(problem.Length > 0 ? problem : guild.IsTest ? "Test guild created. A made-up member confirmed its leaders." : "Guild created. Give out the invite code on the Settings tab: another member has to confirm the leaders before ticks and bidding start.", problem.Length > 0);
        });
    }
}
