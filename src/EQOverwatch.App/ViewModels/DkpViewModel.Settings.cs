using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Dkp;

namespace EQOverwatch.App.ViewModels;

/// <summary>A line of the preview when shared DKP is given to each character: a player (Is Player) or one of its characters.</summary>
public sealed record DkpSplitRow(string Name, double Earned, string Share, double Spent, double Dkp, bool IsPlayer);

// The guild leader's settings (what they typed stays until it is saved), and the characters this PC acts as.
public sealed partial class DkpViewModel
{
    private Dictionary<string, string>? _shownForm; // what the boxes said when they were last filled from the guild
    private string _formGuild = string.Empty;
    private bool _fillingForm;
    private readonly HashSet<string> _expansionsTried = new();

    [ObservableProperty]
    private bool _settingsUnsaved;

    [ObservableProperty]
    private string _offerText = string.Empty;

    private IReadOnlyList<string> _offered = Array.Empty<string>();

    /// <summary>Your other characters in the guild dump; untick those that belong to another PC.</summary>
    public ObservableCollection<DkpJoinChoice> CreateOthers { get; } = new();

    [ObservableProperty]
    private bool _hasCreateOthers;

    /// <summary>Shows what every player gets before shared DKP is separated.</summary>
    public Func<IReadOnlyList<DkpSplitRow>, bool>? ConfirmSplit { get; set; }

    partial void OnShareAltsChanged(bool value) => ShowUnsaved();

    partial void OnIntervalChanged(string value) => ShowUnsaved();

    partial void OnBidTimeChanged(string value) => ShowUnsaved();

    private void RowChanged(object? sender, PropertyChangedEventArgs e) => ShowUnsaved();

    private void ShowUnsaved()
    {
        if (!_fillingForm)
        {
            SettingsUnsaved = Edited().Count > 0;
        }
    }

    private Dictionary<string, string> ReadForm()
    {
        var form = new Dictionary<string, string> { ["share"] = ShareAlts ? "on" : "off", ["interval"] = Interval.Trim(), ["bid"] = BidTime.Trim() };
        foreach (DkpValueRow v in Values)
        {
            form[$"value {v.Number} from"] = v.Starts.Trim();
            form[$"value {v.Number} dkp"] = v.Dkp.Trim();
            form[$"value {v.Number} least"] = v.Minimum.Trim();
        }

        foreach (DkpRankRow r in Ranks)
        {
            form["rank " + r.Rank] = r.Role;
        }

        return form;
    }

    /// <summary>What the leader changed and didn't save yet.</summary>
    private Dictionary<string, string> Edited() => _shownForm is not { } shown ? new() : ReadForm().Where(f => shown.TryGetValue(f.Key, out string? was) && was != f.Value).ToDictionary(f => f.Key, f => f.Value);

    private void ShowSettings(DkpState state)
    {
        DkpSettings s = state.Settings!;
        Dictionary<string, string> edited = _formGuild == state.Id ? Edited() : new();
        _formGuild = state.Id;
        _fillingForm = true;
        ShareAlts = s.Share;
        Interval = s.Interval.ToString(CultureInfo.CurrentCulture);
        BidTime = TimeText(s.BidSeconds > 0 ? s.BidSeconds : 120);
        string leader = state.Members!.FirstOrDefault(m => m.Role == "leader")?.Name ?? string.Empty;
        LeaderRankText = $"{leader} is the guild leader. When an officer's guild dump shows another one, an officer names the new leader and another member confirms.";

        // The rows stay the same ones while they can, so a box being typed in keeps the cursor.
        if (!Values.Select(v => v.Number).SequenceEqual(s.Values.Select(v => v.Expansion)))
        {
            Values.Clear();
            foreach (DkpValue v in s.Values)
            {
                var row = new DkpValueRow { Number = v.Expansion };
                row.PropertyChanged += RowChanged;
                Values.Add(row);
            }
        }

        foreach ((DkpValueRow row, DkpValue v) in Values.Zip(s.Values))
        {
            row.Starts = v.From == 0 ? string.Empty : DateTimeOffset.FromUnixTimeSeconds(v.From).LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
            row.Dkp = v.Dkp?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
            row.Minimum = v.Minimum?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
        }

        ILookup<string, DkpMember> byRank = state.Members!.Where(m => m.State == "here" && m.Role != "leader").ToLookup(m => m.Rank);
        List<(string Rank, int Members, string Role)> ranks = s.Ranks.Where(r => byRank.Contains(r.Key)).OrderBy(r => RoleOrder(r.Value)).ThenBy(r => r.Key, StringComparer.Ordinal).Select(r => (r.Key, byRank[r.Key].Count(), RoleLabel(r.Value))).ToList();
        if (!Ranks.Select(r => (r.Rank, r.Members)).SequenceEqual(ranks.Select(r => (r.Rank, r.Members))))
        {
            Ranks.Clear();
            foreach ((string rank, int members, _) in ranks)
            {
                var row = new DkpRankRow { Rank = rank, Members = members };
                row.PropertyChanged += RowChanged;
                Ranks.Add(row);
            }
        }

        foreach ((DkpRankRow row, (_, _, string role)) in Ranks.Zip(ranks))
        {
            row.Role = role;
        }

        _shownForm = ReadForm();
        ShareAlts = edited.TryGetValue("share", out string? share) ? share == "on" : ShareAlts;
        Interval = edited.GetValueOrDefault("interval", Interval);
        BidTime = edited.GetValueOrDefault("bid", BidTime);
        foreach (DkpValueRow v in Values)
        {
            v.Starts = edited.GetValueOrDefault($"value {v.Number} from", v.Starts);
            v.Dkp = edited.GetValueOrDefault($"value {v.Number} dkp", v.Dkp);
            v.Minimum = edited.GetValueOrDefault($"value {v.Number} least", v.Minimum);
        }

        foreach (DkpRankRow r in Ranks)
        {
            r.Role = edited.GetValueOrDefault("rank " + r.Rank, r.Role);
        }

        _fillingForm = false;
        ShowUnsaved();
    }

    /// <summary>Saves only what was changed here, so changes made on another PC meanwhile stay.</summary>
    [RelayCommand]
    private Task SaveSettings()
    {
        Dictionary<string, string> edited = Edited();
        if (edited.Count == 0)
        {
            Tell("Nothing was changed.", false);
            return Task.CompletedTask;
        }

        var body = new Dictionary<string, object>();
        if (edited.ContainsKey("interval"))
        {
            if (!int.TryParse(Interval.Trim(), out int interval) || interval is < 0 or > 1440)
            {
                return Problem("The tick interval is a number of minutes (0 for no reminders).");
            }

            body["interval"] = interval;
        }

        if (edited.ContainsKey("bid"))
        {
            if (ReadTime(BidTime) is not { } bid)
            {
                return Problem("The bid time is between 30 seconds and 24 hours, like 2 min.");
            }

            body["bid"] = bid;
        }

        if (edited.Keys.Any(k => k.StartsWith("value ", StringComparison.Ordinal)))
        {
            var values = new List<DkpValue>();
            foreach (DkpValueRow row in Values)
            {
                long from = 0;
                if (row.Starts.Trim().Length > 0)
                {
                    if (!DateTime.TryParse(row.Starts, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime day))
                    {
                        return Problem($"{row.Expansion}: that isn't a date.");
                    }

                    from = Math.Max(0, Unix(day.Date));
                }

                if (!Amount(row.Dkp, out double? dkp))
                {
                    return Problem($"{row.Expansion}: the DKP isn't a number.");
                }

                if (!Amount(row.Minimum, out double? minimum))
                {
                    return Problem($"{row.Expansion}: the minimum bid isn't a number.");
                }

                values.Add(new DkpValue(row.Number, from, dkp, minimum));
            }

            body["values"] = values;
        }

        Dictionary<string, string> ranks = edited.Where(e => e.Key.StartsWith("rank ", StringComparison.Ordinal)).ToDictionary(e => e.Key[5..], e => RoleKey(e.Value));
        if (ranks.Count > 0)
        {
            body["ranks"] = ranks;
        }

        bool separate = edited.GetValueOrDefault("share") == "off";
        if (edited.ContainsKey("share"))
        {
            body["share"] = ShareAlts;
        }

        return Work = Try(async client =>
        {
            if (SelectedGuild?.Guild is not { } guild)
            {
                return;
            }

            if (separate)
            {
                JsonElement look = await client.PostAsync(guild.Id + "/settings", Caller(guild), new { share = false, look = true });
                List<DkpSplitRow> rows = SplitRows(look.TryGetProperty("split", out JsonElement split) ? split.Deserialize<List<DkpSplit>>()! : new());
                if (rows.Count > 0 && !(ConfirmSplit?.Invoke(rows) ?? _host.Confirm("Give each character its own DKP?", string.Join("\n", rows.Where(r => !r.IsPlayer).Select(r => $"{r.Name}: {r.Dkp.ToString("0.##", CultureInfo.CurrentCulture)}")))))
                {
                    return;
                }
            }

            await client.PostAsync(guild.Id + "/settings", Caller(guild), body);
            _shownForm = null; // saved: show it the way the guild has it
            await ReadStateAsync(client, guild);
            if (_shownForm is null && _state is { Settings: not null, Members: not null } state)
            {
                ShowSettings(state);
            }

            Tell("Settings saved.", false);
        });
    }

    private static bool Amount(string text, out double? value)
    {
        value = null;
        if (text.Trim().Length == 0)
        {
            return true;
        }

        bool good = Number(text, out double number) && number >= 0;
        value = number;
        return good;
    }

    /// <summary>The players with more than one character that has or had DKP.</summary>
    private static List<DkpSplitRow> SplitRows(IEnumerable<DkpSplit> splits)
    {
        var rows = new List<DkpSplitRow>();
        foreach (DkpSplit player in splits.OrderBy(s => s.Main, StringComparer.Ordinal))
        {
            List<DkpSplitLine> lines = player.Rows.Where(r => r.Earned != 0 || r.Dkp != 0 || r.Name == player.Main).ToList();
            if (lines.Count < 2)
            {
                continue;
            }

            rows.Add(new DkpSplitRow(player.Main, lines.Sum(l => l.Earned), string.Empty, lines.Sum(l => l.Spent), Math.Round(lines.Sum(l => l.Dkp), 2), true));
            rows.AddRange(lines.Select(l => new DkpSplitRow(l.Name, l.Earned, l.Percent.ToString("0.##", CultureInfo.CurrentCulture) + "%", l.Spent, l.Dkp, false)));
        }

        return rows;
    }

    /// <summary>An expansion Overwatch learned about since the guild was made joins the tick values. The guild leader's app does it, once.</summary>
    private async Task AddNewExpansionsAsync(IDkpClient client, DkpGuildSetting guild, DkpState state)
    {
        if (!IsActive || !IsLeader || state.Settings is not { } settings || DkpText.WithNewExpansions(settings.Values, guild.Server, _host.Now()) is not { } values || !_expansionsTried.Add($"{guild.Id} {values.Count}"))
        {
            return;
        }

        await client.PostAsync(guild.Id + "/settings", Caller(guild), new { values });
        await ReadStateAsync(client, guild);
    }

    // ---- which characters are this PC's

    private static List<string>? NullIfEmpty(IEnumerable<string> names) => names.ToList() is { Count: > 0 } list ? list : null;

    private bool MyPlayers(string name) => _state?.Members?.Any(m => m.Name == name && m.IsMine) == true;

    /// <summary>A character of yours the last guild dump brought into the guild.</summary>
    private void ShowOffer(DkpState state, DkpGuildSetting guild)
    {
        HashSet<string> own = _host.Characters().Where(c => !c.IsRetired && c.Server.Equals(guild.Server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _offered = state.Members!.Where(m => !m.Joined && m.State == "here" && own.Contains(m.Name) && guild.NotAdded?.Contains(m.Name) != true && state.Asked?.Contains(m.Name) != true).Select(m => m.Name).ToList();
        OfferText = _offered.Count == 0 ? string.Empty : $"{string.Join(", ", _offered)} {(_offered.Count == 1 ? "is" : "are")} in the guild too. Add {(_offered.Count == 1 ? "it" : "them")} to this PC?";
    }

    [RelayCommand]
    private Task AcceptOffer() => _offered.Count == 0 ? Task.CompletedTask : Claim(_offered.ToList());

    [RelayCommand]
    private void DeclineOffer()
    {
        if (SelectedGuild?.Guild is { } guild)
        {
            guild.NotAdded = (guild.NotAdded ?? new()).Concat(_offered).Distinct().ToList();
            _host.Save();
        }

        OfferText = string.Empty;
    }
}
