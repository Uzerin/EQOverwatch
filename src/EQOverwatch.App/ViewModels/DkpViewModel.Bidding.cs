using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Dkp;

namespace EQOverwatch.App.ViewModels;

/// <summary>An item a raid leader linked or typed in, before it is approved.</summary>
public sealed partial class DkpListRow : ObservableObject
{
    public static IReadOnlyList<string> TimeChoices { get; } = new[] { "1 min", "2 min", "3 min", "5 min", "10 min" };

    public IReadOnlyList<string> Times => TimeChoices;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _copies = "1";

    [ObservableProperty]
    private string _time = "2 min";
}

/// <summary>An item up for bids. It stays the same object while the service's answers come in, so a bid being typed isn't lost.</summary>
public sealed partial class DkpBidRow : ObservableObject
{
    public required long Id { get; init; }
    public required string Title { get; init; }
    public DkpAuction Auction { get; set; } = null!;
    public double? SentBid { get; set; }

    [ObservableProperty]
    private string _timeLeft = string.Empty;

    [ObservableProperty]
    private string _bid = string.Empty;

    [ObservableProperty]
    private string _bidButton = "Bid";

    /// <summary>"✓ Sent as Ream", a bid that is too high now, or how it ended.</summary>
    [ObservableProperty]
    private string _note = string.Empty;

    [ObservableProperty]
    private bool _isProblem;

    /// <summary>The time still runs.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The time is up and a raid leader has to award it.</summary>
    [ObservableProperty]
    private bool _isOver;

    [ObservableProperty]
    private string _bids = string.Empty;

    /// <summary>What only the raid leader sees.</summary>
    [ObservableProperty]
    private string _result = string.Empty;

    [ObservableProperty]
    private string _awardButton = "Award";

    /// <summary>The guild leader and officers can delete a winning bid until the item is awarded.</summary>
    [ObservableProperty]
    private bool _canDeleteBid;
}

// Bidding: loot linked in the channel the raid leader picked is checked, approved and opened with a code said in chat; bids stay hidden until the raid leader awards.
public sealed partial class DkpViewModel
{
    private static readonly TimeSpan BidLookEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NamesKept = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan WaitForAward = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ShowEnded = TimeSpan.FromMinutes(30);
    private readonly Queue<(string Code, string Server, int Tries)> _codes = new();
    private readonly HashSet<string> _toldDeleted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _heard = new(StringComparer.Ordinal);

    // Link All writes big loot as several lines at once: the same item on two of them is two copies.
    private static readonly TimeSpan OneLinkAll = TimeSpan.FromSeconds(1);
    private readonly Dictionary<string, int> _linkAll = new(StringComparer.Ordinal);
    private (string Character, DateTime At) _linkAllFrom;
    private HashSet<string>? _itemNames;
    private DateTime _itemNamesAt;
    private DateTime _nextBids;
    private DateTime _windowUntil;
    private long _clockAhead;
    private int _bidSeconds = 120;
    private string _approvedCode = string.Empty;

    /// <summary>The bid window should open (or come up again).</summary>
    public event Action? BidWindowRequested;

    /// <summary>Nothing is left in the bid window.</summary>
    public event Action? BidWindowDone;

    public ObservableCollection<DkpListRow> Listing { get; } = new();

    public ObservableCollection<DkpBidRow> BidRows { get; } = new();

    [ObservableProperty]
    private bool _hasListing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoBids))]
    private bool _hasBids;

    public bool HasNoBids => !HasBids;

    [ObservableProperty]
    private string _newItem = string.Empty;

    /// <summary>"Bidding is open K7M4Q", once the list is approved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApproved))]
    private string _openLine = string.Empty;

    public bool IsApproved => OpenLine.Length > 0;

    [ObservableProperty]
    private IReadOnlyList<string> _bidAsChoices = Array.Empty<string>();

    [ObservableProperty]
    private string? _bidAs;

    [ObservableProperty]
    private string _ownDkp = string.Empty;

    [ObservableProperty]
    private string _minimumText = string.Empty;

    [ObservableProperty]
    private bool _showBidWindow = true;

    [ObservableProperty]
    private bool _sayBidding = true;

    // ---- where the loot is linked: each raid leader picks it, per guild

    private const string NamedChannel = "channel";
    private static readonly string[] LinkInKeys = { LootChannels.Raid, LootChannels.Guild, LootChannels.Group, LootChannels.Say, NamedChannel };

    public IReadOnlyList<string> LinkInChoices { get; } = new[] { "Raid", "Guild", "Group", "Say", "Chat channel" };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNamedChannel), nameof(LinkHint), nameof(PasteText))]
    private int _linkInIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinkHint), nameof(PasteText))]
    private string _linkChannel = string.Empty;

    public bool IsNamedChannel => LinkInKey == NamedChannel;

    private string LinkInKey => LinkInIndex >= 0 && LinkInIndex < LinkInKeys.Length ? LinkInKeys[LinkInIndex] : LootChannels.Raid;

    /// <summary>"raid chat", "/say", "the officerloot channel".</summary>
    private string LinkPlace => LinkInKey switch
    {
        LootChannels.Say => "/say",
        NamedChannel => LootChannels.CleanName(LinkChannel) is { Length: > 0 } name ? $"the {name} channel" : "your chat channel",
        string key => key + " chat",
    };

    public string LinkHint => (IsNamedChannel && LootChannels.CleanName(LinkChannel).Length == 0 ? "Type the chat channel's name below first. " : string.Empty)
        + $"Link the loot in {LinkPlace} and it shows up here and over the game. Check the names, click Approve, then paste the line in {LinkPlace}: that opens the bidding for everyone who sees it there. When the time is up, click Award and hand out the item.";

    public string PasteText => $"Copied. Paste this in {LinkPlace} to start the bidding: ";

    partial void OnLinkInIndexChanged(int value) => KeepLinkIn();

    partial void OnLinkChannelChanged(string value) => KeepLinkIn();

    private void KeepLinkIn()
    {
        if (!_filling && SelectedGuild?.Guild is { } guild)
        {
            guild.LinkIn = LinkInKey == LootChannels.Raid ? null : LinkInKey;
            guild.LinkChannel = LinkChannel.Trim() is { Length: > 0 } name ? name : null;
            _host.Save();
        }
    }

    private void ShowLinkIn(DkpGuildSetting guild)
    {
        if ((guild.LinkChannel ?? string.Empty) == LinkChannel.Trim() && (guild.LinkIn ?? LootChannels.Raid) == LinkInKey)
        {
            return; // also while the name is being typed
        }

        _filling = true;
        LinkInIndex = Math.Max(0, Array.IndexOf(LinkInKeys, guild.LinkIn ?? LootChannels.Raid));
        LinkChannel = guild.LinkChannel ?? string.Empty;
        _filling = false;
    }

    /// <summary>Said where this raid leader links the loot.</summary>
    private bool IsLinkPlace(string channel) =>
        channel.Equals(IsNamedChannel ? LootChannels.CleanName(LinkChannel) : LinkInKey, StringComparison.OrdinalIgnoreCase);

    public double? BidWindowLeft { get; set; }

    public double? BidWindowTop { get; set; }

    partial void OnShowBidWindowChanged(bool value) => _host.Save();

    partial void OnSayBiddingChanged(bool value) => _host.Save();

    public void MoveBidWindow(double left, double top)
    {
        (BidWindowLeft, BidWindowTop) = (left, top);
        _host.Save();
    }

    private void ClearBidding()
    {
        foreach (DkpListRow row in Listing)
        {
            row.PropertyChanged -= OnListingChanged;
        }

        Listing.Clear();
        BidRows.Clear();
        HasListing = HasBids = false;
        OpenLine = _approvedCode = OwnDkp = MinimumText = string.Empty;
        BidAsChoices = Array.Empty<string>();
        BidAs = null;
        _nextBids = default;
        BidWindowDone?.Invoke();
    }

    // ---- chat

    /// <summary>A line of one of your logs.</summary>
    public void OnChatLine(DkpChatLine line)
    {
        if (line.Code.Length > 0)
        {
            // Every character of yours in the raid logs the same line.
            string key = line.Server.ToLowerInvariant() + line.Code;
            if (_heard.TryAdd(key, _host.Now()) && _joined.Any(g => g.Server.Equals(line.Server, StringComparison.OrdinalIgnoreCase)))
            {
                _codes.Enqueue((line.Code, line.Server, 0));
            }

            return;
        }

        if (SelectedGuild?.Guild is not { } guild || !IsActive || !IsLinkPlace(line.Channel) || !guild.Server.Equals(line.Server, StringComparison.OrdinalIgnoreCase)
            || _state?.Members?.FirstOrDefault(m => m.IsMine && m.Name.Equals(line.Character, StringComparison.OrdinalIgnoreCase)) is not { } speaker || RoleOrder(speaker.Role) > 2)
        {
            return;
        }

        IReadOnlyList<(string Name, int Copies)> items = LinkedItems.Read(line.Said, ItemNames(), _state.Members!.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).Contains, _host.IsZone);
        if (items.Count == 0)
        {
            return;
        }

        if (!CanRaid)
        {
            Acting = speaker.Name;
        }

        bool linkAll = LinkedItems.IsLinkAll(line.Said);
        if (linkAll)
        {
            if (_linkAllFrom.Character != line.Character || line.At - _linkAllFrom.At > OneLinkAll)
            {
                _linkAll.Clear();
            }

            _linkAllFrom = (line.Character, line.At);
        }

        foreach ((string name, int copies) in items)
        {
            AddToListing(name, linkAll ? _linkAll[name] = _linkAll.GetValueOrDefault(name) + copies : copies);
        }

        BidWindowRequested?.Invoke();
    }

    private HashSet<string> ItemNames()
    {
        DateTime now = _host.Now();
        if (_itemNames is null || now - _itemNamesAt > NamesKept)
        {
            _itemNames = new HashSet<string>(_host.ItemNames(), StringComparer.Ordinal);
            _itemNamesAt = now;
        }

        _itemNames.UnionWith(_state?.Items?.Select(i => i.Item) ?? Array.Empty<string>());
        return _itemNames;
    }

    // ---- the raid leader's list

    private void AddToListing(string name, int copies)
    {
        if (Listing.FirstOrDefault(r => r.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) is { } there)
        {
            // Linked again: still the same drops, unless more were linked at once.
            if (!int.TryParse(there.Copies, out int had) || had < copies)
            {
                there.Copies = copies.ToString(CultureInfo.InvariantCulture);
            }

            return;
        }

        InsertListing(Listing.Count, name, copies.ToString(CultureInfo.InvariantCulture), TimeText(_bidSeconds));
    }

    private void InsertListing(int at, string name, string copies, string time)
    {
        var row = new DkpListRow { Name = name, Copies = copies, Time = time };
        row.PropertyChanged += OnListingChanged;
        Listing.Insert(at, row);
        HasListing = true;
        Unapprove();
    }

    private void OnListingChanged(object? sender, PropertyChangedEventArgs e) => Unapprove();

    /// <summary>The list changed after it was approved: its code no longer fits, so it has to be approved again.</summary>
    private void Unapprove() => OpenLine = _approvedCode = string.Empty;

    [RelayCommand]
    private void AddToList()
    {
        string name = NewItem.Trim();
        if (name.Length == 0)
        {
            Tell("Type the item's name.", true);
            return;
        }

        IReadOnlyList<(string Name, int Copies)> items = LinkedItems.Read(name, ItemNames());
        foreach ((string item, int copies) in items.Count > 0 ? items : new[] { (name, 1) })
        {
            AddToListing(item, copies);
        }

        NewItem = string.Empty;
        Tell(string.Empty, false);
    }

    [RelayCommand]
    private void RemoveFromList(DkpListRow? row)
    {
        if (row is null)
        {
            return;
        }

        row.PropertyChanged -= OnListingChanged;
        Listing.Remove(row);
        HasListing = Listing.Count > 0;
        Unapprove();
    }

    /// <summary>Two items that ran together become two lines.</summary>
    public void Split(DkpListRow row, string first, string second)
    {
        int at = Listing.IndexOf(row);
        if (at >= 0)
        {
            row.Name = first;
            InsertListing(at + 1, second, row.Copies, row.Time);
        }
    }

    /// <summary>"2 min", "90 s", "1.5" (minutes) or "1 h" in seconds, from 30 seconds to 24 hours.</summary>
    public static int? ReadTime(string text)
    {
        string t = text.Trim().ToLowerInvariant();
        string number = t.TrimEnd('a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n', 'o', 'p', 'q', 'r', 's', 't', 'u', 'v', 'w', 'x', 'y', 'z', ' ', '.');
        string unit = t[number.Length..].Trim();
        int each = unit.Length == 0 || unit[0] == 'm' ? 60 : unit[0] == 's' ? 1 : unit[0] == 'h' ? 3600 : 0;
        return each > 0 && Number(number, out double value) && value * each is >= 30 and <= 86400 ? (int)Math.Round(value * each) : null;
    }

    public static string TimeText(int seconds) =>
        seconds % 60 == 0 ? $"{(seconds / 60).ToString(CultureInfo.CurrentCulture)} min" : $"{seconds.ToString(CultureInfo.CurrentCulture)} s";

    [RelayCommand]
    private Task ApproveList()
    {
        var items = new List<object>();
        foreach (DkpListRow row in Listing)
        {
            string name = row.Name.Trim();
            if (name.Length == 0)
            {
                return Problem("An item has no name. Type it or remove the line.");
            }

            if (!int.TryParse(row.Copies.Trim(), out int copies) || copies is < 1 or > 20)
            {
                return Problem($"{name}: type how many copies dropped.");
            }

            if (ReadTime(row.Time) is not { } seconds)
            {
                return Problem($"{name}: the bid time is between 30 seconds and 24 hours, like 2 min.");
            }

            items.Add(new { n = name, c = copies, s = seconds });
        }

        return items.Count == 0 ? Problem($"Link the loot in {LinkPlace} or add an item first.") : Work = Try(async client =>
        {
            if (SelectedGuild?.Guild is not { } guild)
            {
                return;
            }

            JsonElement answer = await client.PostAsync(guild.Id + "/list", Caller(guild), new { items });
            _approvedCode = answer.GetProperty("code").GetString()!;
            OpenLine = "Bidding is open " + _approvedCode;
            _host.Copy(OpenLine);
            Tell(string.Empty, false);
        });
    }

    [RelayCommand]
    private void CopyOpenLine()
    {
        if (IsApproved)
        {
            _host.Copy(OpenLine);
        }
    }

    // ---- bidding

    /// <summary>A code was said in chat: the first app to tell the service starts the time.</summary>
    private async Task OpenAsync(string code, string server, int tries)
    {
        if (Client is not { } client)
        {
            return;
        }

        foreach (DkpGuildSetting guild in _joined.Where(g => g.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).OrderByDescending(g => g == SelectedGuild?.Guild).ToList())
        {
            try
            {
                JsonElement answer = await client.PostAsync(guild.Id + "/open", Caller(guild), new { code });
                if (SelectedGuild?.Guild != guild)
                {
                    SelectedGuild = Guilds.FirstOrDefault(g => g.Guild == guild);
                    await Work;
                }

                if (code == _approvedCode)
                {
                    foreach (DkpListRow row in Listing)
                    {
                        row.PropertyChanged -= OnListingChanged;
                    }

                    Listing.Clear();
                    HasListing = false;
                    Unapprove();
                }

                ShowBids(answer.Deserialize<DkpBiddingState>()!);
                if (BidRows.Any(r => r.IsOpen))
                {
                    if (ShowBidWindow)
                    {
                        BidWindowRequested?.Invoke();
                    }

                    if (SayBidding)
                    {
                        _host.Speak("Bidding is open");
                    }
                }

                return;
            }
            catch (DkpRefusedException ex) when (ex.Status < 500)
            {
                // another guild's code, a made-up one, or not let in yet
            }
            catch (Exception ex) when (ex is DkpRefusedException or System.Net.Http.HttpRequestException or TaskCanceledException or JsonException)
            {
                if (tries < 5)
                {
                    _codes.Enqueue((code, server, tries + 1));
                }

                return;
            }
        }
    }

    private async Task ReadBidsAsync(IDkpClient client, DkpGuildSetting guild)
    {
        try
        {
            JsonElement answer = await client.GetAsync(guild.Id + "/bids", Caller(guild));
            if (SelectedGuild?.Guild == guild)
            {
                ShowBids(answer.Deserialize<DkpBiddingState>()!);
            }
        }
        catch (DkpRefusedException ex) when (ex.Status == 404)
        {
            // a service without bidding
        }
    }

    private long ServiceNow => new DateTimeOffset(_host.Now().ToUniversalTime()).ToUnixTimeSeconds() + _clockAhead;

    private void ShowBids(DkpBiddingState state)
    {
        if (state.Items is null || state.Dkp is null)
        {
            return;
        }

        _clockAhead = 0;
        _clockAhead = state.Now - ServiceNow;
        _bidSeconds = state.Seconds;
        _balances = state.Dkp;
        MinimumText = $"Minimum {state.Minimum.ToString("0.##", CultureInfo.CurrentCulture)} DKP";
        List<DkpAuction> items = state.Items.Where(a => a.State == "open" || a.Ends > state.Now - ShowEnded.TotalSeconds).ToList();
        bool finished = false;
        foreach (DkpBidRow gone in BidRows.Where(r => items.All(a => a.Id != r.Id)).ToList())
        {
            BidRows.Remove(gone);
        }

        foreach (DkpAuction a in items)
        {
            DkpBidRow? row = BidRows.FirstOrDefault(r => r.Id == a.Id);
            if (row is null)
            {
                row = new DkpBidRow { Id = a.Id, Title = a.Copies > 1 ? $"{a.Item} ×{a.Copies}" : a.Item, Auction = a };
                BidRows.Add(row);
            }
            else
            {
                finished |= row.Auction.State == "open" && a.State != "open";
            }

            row.Auction = a;
            if (a.Mine?.Dkp != row.SentBid)
            {
                row.SentBid = a.Mine?.Dkp;
                row.Bid = a.Mine?.Dkp.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
            }

            row.BidButton = a.Mine is null ? "Bid" : "Change";
            if (a.Mine is { DeletedBy: { Length: > 0 } who } && _toldDeleted.Add($"{SelectedGuild?.Guild?.Id}|{a.Id}"))
            {
                _host.Notify($"Your bid on {a.Item} was deleted", $"{who} deleted {a.Mine.Name}'s bid. Ask them if that's a mistake.");
            }
        }

        HasBids = BidRows.Count > 0;
        ShowBidAs();
        ShowTimes();
        if (finished && _visible)
        {
            _nextLook = default; // the balances and items won changed
        }
    }

    private IReadOnlyDictionary<string, double> _balances = new Dictionary<string, double>();

    partial void OnBidAsChanged(string? value)
    {
        if (!_filling && value is not null && SelectedGuild?.Guild is { } guild && guild.BidAs != value)
        {
            guild.BidAs = value;
            _host.Save();
        }

        OwnDkp = value is not null && _balances.TryGetValue(value, out double dkp) ? dkp.ToString("0.##", CultureInfo.CurrentCulture) : string.Empty;
    }

    /// <summary>Your characters in the guild that are logged in. The one picked stays, also when its log is quiet for a minute.</summary>
    private void ShowBidAs()
    {
        if (SelectedGuild?.Guild is not { } guild || !IsActive)
        {
            return;
        }

        var active = _host.Active().Where(c => c.Server.Equals(guild.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> names = _state!.Members!.Where(m => m.IsMine && m.State != "left" && (active.Contains(m.Name) || m.Name == BidAs)).Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        string? pick = BidAs is not null && names.Contains(BidAs) ? BidAs : names.Contains(guild.BidAs ?? string.Empty) ? guild.BidAs : names.Contains(guild.ActingAs ?? string.Empty) ? guild.ActingAs : names.FirstOrDefault();
        if (!names.SequenceEqual(BidAsChoices))
        {
            _filling = true;
            BidAsChoices = names;
            BidAs = null;
            BidAs = pick;
            _filling = false;
        }

        OnBidAsChanged(BidAs);
    }

    private static string Wins(DkpAuction a, string word) => string.Join(", ", a.Winners.Select(w => $"{w.Name} {word} for {w.Dkp.ToString("0.##", CultureInfo.CurrentCulture)} DKP"));

    private void ShowTimes()
    {
        long now = ServiceNow;
        foreach (DkpBidRow row in BidRows)
        {
            DkpAuction a = row.Auction;
            long left = a.Ends - now;
            row.IsOpen = a.State == "open" && left > 0;
            row.IsOver = a.State == "open" && left <= 0;
            row.TimeLeft = !row.IsOpen ? row.IsOver ? "Time is up" : "Done" : left >= 3600 ? $"{left / 3600}:{left / 60 % 60:00}:{left % 60:00}" : $"{left / 60}:{left % 60:00}";
            row.IsProblem = a.State == "open" && a.Mine is { TooHigh: true } or { DeletedBy.Length: > 0 };
            row.Note = a.State switch
            {
                "cancelled" => "Cancelled",
                "done" => a.Winners.Count == 0 ? "Nobody won" : Wins(a, "won"),
                _ when a.Mine is null => string.Empty,
                _ when a.Mine.DeletedBy is { Length: > 0 } who => $"{who} deleted your bid.",
                _ when a.Mine.TooHigh => row.IsOpen ? $"{a.Mine.Name} has less DKP than this now. Lower it, or it can't win." : $"Not counted: {a.Mine.Name} has less DKP than this.",
                _ => $"✓ Sent as {a.Mine.Name}",
            };
            row.Bids = CanRaid && a.State == "open" ? a.Bids == 1 ? "1 bid" : $"{a.Bids} bids" : string.Empty;
            row.Result = !CanRaid || !row.IsOver ? string.Empty : a.Winners.Count > 0 ? Wins(a, "wins") : a.Bids == 0 ? "Nobody bid" : "No bid counts";
            row.CanDeleteBid = IsOfficer && row.IsOver && a.Winners.Count > 0;
            row.AwardButton = a.Winners.Count > 0 ? "Award" : "Done";
        }
    }

    /// <summary>Asks for something about an item; the answer is the list as it is now.</summary>
    private Task BidAct(string action, object body, string done, bool readGuild = false) => Work = Try(async client =>
    {
        if (SelectedGuild?.Guild is not { } guild)
        {
            return;
        }

        try
        {
            ShowBids((await client.PostAsync($"{guild.Id}/{action}", Caller(guild), body)).Deserialize<DkpBiddingState>()!);
        }
        catch (DkpRefusedException)
        {
            _nextBids = default; // it looks different now
            throw;
        }

        Tell(done, false);
        if (readGuild)
        {
            await ReadStateAsync(client, guild);
            Tell(done, false);
        }
    });

    [RelayCommand]
    private Task SendBid(DkpBidRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        if (BidAs is not { } name)
        {
            return Problem("Log in with one of your characters in the guild to bid.");
        }

        bool none = row.Bid.Trim().Length == 0;
        if (none && row.Auction.Mine is null)
        {
            return Problem("Type how much DKP you bid.");
        }

        if (!none && (!Number(row.Bid, out double typed) || typed <= 0))
        {
            return Problem("The bid isn't a number.");
        }

        Number(none ? "0" : row.Bid, out double dkp);
        return BidAct("bid", new { id = row.Id, name, dkp, none }, none ? $"Your bid on {row.Auction.Item} is taken back." : string.Empty);
    }

    [RelayCommand]
    private Task AddBidTime(DkpBidRow? row) => row is null ? Task.CompletedTask : BidAct("addtime", new { id = row.Id, s = 60 }, string.Empty);

    [RelayCommand]
    private Task CloseBids(DkpBidRow? row) => row is null ? Task.CompletedTask : BidAct("closebids", new { id = row.Id }, string.Empty);

    [RelayCommand]
    private Task CancelBids(DkpBidRow? row) => row is not null && _host.Confirm("Cancel the bidding?", $"Nobody wins {row.Title}. The history shows that it was cancelled.")
        ? BidAct("cancelbids", new { id = row.Id }, string.Empty) : Task.CompletedTask;

    [RelayCommand]
    private Task AwardItem(DkpBidRow? row) => row is null ? Task.CompletedTask
        : BidAct("award", new { id = row.Id, w = row.Auction.Winners.Select(w => w.Name) }, row.Auction.Winners.Count == 0 ? string.Empty : $"{row.Auction.Item}: {Wins(row.Auction, "won")}.", true);

    /// <summary>Takes a winner's bid out before the award; the next bidder wins then.</summary>
    public Task DeleteBid(DkpBidRow row, string name) => _host.Confirm($"Delete {name}'s bid?", $"The next highest bidder wins {row.Title} then, and the price is worked out as if this bid was never made. {name} gets a notice, and every member sees it in the history.")
        ? BidAct("dropbid", new { id = row.Id, name }, $"{name}'s bid on {row.Auction.Item} is deleted.") : Task.CompletedTask;

    [RelayCommand]
    private void OpenBidWindow() => BidWindowRequested?.Invoke();

    /// <summary>Every second: the time left, codes heard in chat, and a look at the service every 30 seconds while something is open.</summary>
    private void BiddingTimer(DateTime now)
    {
        if (_codes.Count > 0 && Work.IsCompleted)
        {
            (string code, string server, int tries) = _codes.Dequeue();
            Work = OpenAsync(code, server, tries);
            return;
        }

        foreach (string old in _heard.Where(h => now - h.Value > TimeSpan.FromHours(2)).Select(h => h.Key).ToList())
        {
            _heard.Remove(old);
        }

        if (BidRows.Count > 0 || Listing.Count > 0)
        {
            int open = BidRows.Count(r => r.IsOpen);
            ShowBidAs();
            ShowTimes();
            if (BidRows.Count(r => r.IsOpen) < open)
            {
                _nextBids = now + TimeSpan.FromSeconds(2); // a time just ran out: who won?
            }

            long service = ServiceNow;
            bool waiting = BidRows.Any(r => r.IsOpen || (r.IsOver && service - r.Auction.Ends < WaitForAward.TotalSeconds));
            if (waiting || Listing.Count > 0)
            {
                _windowUntil = now + TimeSpan.FromMinutes(1);
            }
            else if (_windowUntil != default && now >= _windowUntil)
            {
                _windowUntil = default;
                BidWindowDone?.Invoke();
            }

            if (waiting && now >= _nextBids && Work.IsCompleted && SelectedGuild?.Guild is { } guild)
            {
                _nextBids = now + BidLookEvery;
                Work = Try(client => ReadBidsAsync(client, guild));
            }
        }
    }
}
