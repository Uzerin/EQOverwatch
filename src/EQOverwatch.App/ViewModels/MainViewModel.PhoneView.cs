using System.Globalization;
using EQOverwatch.Core.Drops;
using System.IO;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Chat;
using EQOverwatch.Core.Loot;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Phone;
using EQOverwatch.Core.Search;

namespace EQOverwatch.App.ViewModels;

// Settings › Sharing › Phone view: the app serves read-only pages to your phone on the home network (Live, Fights, Raid, Loot, Characters, Chat).
public sealed partial class MainViewModel
{
    private const int PhoneRows = 200;
    private PhoneViewServer? _phoneServer;
    private Dispatcher? _phoneDispatcher;
    private string _phoneViewKey = string.Empty;
    private DateTime _nextPhoneAddressCheck = DateTime.MinValue;
    private bool _phoneConnected;
    private int _phoneJustConnected;
    private string? _phoneAddress;

    /// <summary>Serve the phone view on the home network (off by default).</summary>
    [ObservableProperty]
    private bool _phoneView;

    /// <summary>The phone view's address with its private key (empty while off or with no home network).</summary>
    [ObservableProperty]
    private string _phoneViewLink = string.Empty;

    [ObservableProperty]
    private string _phoneViewStatus = "Off. Tick it to open the app on your phone over your home Wi-Fi.";

    private void RestorePhoneView(Core.Settings.AppSettings settings)
    {
        _phoneViewKey = settings.PhoneViewKey ?? string.Empty;
        _phoneConnected = settings.PhoneViewConnected;
        PhoneView = settings.PhoneView;
        ApplyPhoneView();
    }

    private void SavePhoneView(Core.Settings.AppSettings settings)
    {
        settings.PhoneView = PhoneView;
        settings.PhoneViewKey = _phoneViewKey;
        settings.PhoneViewConnected = _phoneConnected;
    }

    partial void OnPhoneViewChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        ApplyPhoneView();
        RequestSave();
    }

    /// <summary>Makes a new private key: the old QR code stops working.</summary>
    [RelayCommand]
    private void NewPhoneViewLink()
    {
        if (!PhoneView || !_dialogs.Confirm("Make a new phone view link?", "The old link and QR code stop working. Scan the new code on your phone."))
        {
            return;
        }

        _phoneViewKey = PhoneViewServer.NewKey();
        ApplyPhoneView();
        RequestSave();
    }

    [RelayCommand]
    private void CopyPhoneViewLink()
    {
        if (PhoneViewLink.Length > 0)
        {
            _clipboard.SetText(PhoneViewLink);
            StatusMessage = "Phone view link copied. Keep it private.";
        }
    }

    /// <summary>Stops the phone view (app exit).</summary>
    public void StopPhoneView()
    {
        _phoneServer?.Dispose();
        _phoneServer = null;
    }

    private void ApplyPhoneView()
    {
        if (!PhoneView)
        {
            StopPhoneView();
            PhoneViewLink = string.Empty;
            PhoneViewStatus = "Off. Tick it to open the app on your phone over your home Wi-Fi.";
            return;
        }

        if (_phoneViewKey.Length == 0)
        {
            _phoneViewKey = PhoneViewServer.NewKey();
            RequestSave();
        }

        _phoneDispatcher ??= Dispatcher.CurrentDispatcher;
        if (_phoneServer is null)
        {
            _phoneServer = new PhoneViewServer(PhoneSectionAsync);
            _phoneServer.Connected += () => Interlocked.Exchange(ref _phoneJustConnected, 1);
        }

        try
        {
            _phoneServer.Start(PhoneViewServer.DefaultPort, _phoneViewKey);
        }
        catch (SocketException)
        {
            StopPhoneView();
            PhoneViewLink = string.Empty;
            PhoneViewStatus = $"Port {PhoneViewServer.DefaultPort} is in use by another program, so the phone view could not start.";
            return;
        }

        _nextPhoneAddressCheck = DateTime.MinValue;
        RefreshPhoneView(DateTime.UtcNow);
    }

    /// <summary>Once a minute: follows this PC's home network address, so the QR code stays right.</summary>
    private void RefreshPhoneView(DateTime nowUtc)
    {
        if (_phoneServer is not { IsRunning: true })
        {
            return;
        }

        bool justConnected = Interlocked.Exchange(ref _phoneJustConnected, 0) == 1 && !_phoneConnected;
        if (justConnected)
        {
            _phoneConnected = true;
            RequestSave();
        }

        if (nowUtc >= _nextPhoneAddressCheck)
        {
            _nextPhoneAddressCheck = nowUtc.AddMinutes(1);
            _phoneAddress = PhoneViewServer.LocalAddress();
            string link = PhoneViewServer.Link(_phoneAddress, _phoneServer.Port, _phoneViewKey);
            if (link != PhoneViewLink)
            {
                PhoneViewLink = link;
            }
        }
        else if (!justConnected)
        {
            return;
        }

        PhoneViewStatus = PhoneViewStatusText(_phoneAddress is not null, _phoneConnected);
    }

    /// <summary>What Settings › Sharing says about the phone view while it is on.</summary>
    public static string PhoneViewStatusText(bool onHomeNetwork, bool connected) => !onHomeNetwork
        ? "On, but this PC isn't on a home network right now."
        : connected
            ? "On. Scan the code with a phone on the same Wi-Fi. Read-only; keep the code private."
            : "On. No phone has connected yet. If your phone says \"Can't reach your PC\": check that both are on the same Wi-Fi, and allow EQ Overwatch " +
              "on private networks when Windows asks (or in Windows Security, Firewall, Allow an app through firewall). Keep the code private.";

    /// <summary>The phone's request for one section, answered on the app's own thread.</summary>
    private async Task<object?> PhoneSectionAsync(string section, IReadOnlyDictionary<string, string> query)
    {
        if (section == "search")
        {
            return await PhoneSearchAsync(query.GetValueOrDefault("q") ?? string.Empty).ConfigureAwait(false);
        }

        Dispatcher? dispatcher = _phoneDispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return null;
        }

        return await dispatcher.InvokeAsync(() => PhoneSection(section, query, DateTime.UtcNow));
    }

    /// <summary>One section's data for the phone page (public for tests).</summary>
    public object? PhoneSection(string section, IReadOnlyDictionary<string, string> query, DateTime nowUtc) => section switch
    {
        "live" => PhoneLive(nowUtc),
        "fights" => PhoneFights(),
        "fight" => long.TryParse(query.GetValueOrDefault("id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? PhoneFight(id) : null,
        "raid" => PhoneRaid(),
        "loot" => PhoneLoot(),
        "chars" => PhoneCharacters(),
        "char" => PhoneCharacter(query.GetValueOrDefault("name") ?? string.Empty),
        "chat" => PhoneChat(query.GetValueOrDefault("ch") ?? "all", query),
        "plat" => PhonePlat(query),
        "help" => PhoneHelp(),
        "community" => PhoneCommunity(),
        _ => null,
    };

    /// <summary>The Community tab's counts, as the app last read them (no extra request from the phone).</summary>
    private object PhoneCommunity() => new
    {
        ready = CommunityGrowth is not null || CommunityServers.Count > 0,
        players = CommunityPlayersText,
        downloads = CommunityDownloadsText,
        since = CommunitySinceText,
        platinum = CommunityPlatinumText,
        raids = CommunityRaidText,
        data = CommunityDataText,
        servers = CommunityServers.Select(s => new
        {
            name = s.Server, today = s.PlayersToday, ever = s.PlayersEver, kills = s.Kills, drops = s.Drops, items = s.Items,
            hours = s.LevelingHours, tasks = s.Tasks,
        }).ToList(),
        growth = (CommunityGrowth ?? Array.Empty<CommunityWeek>()).Select(w => new { start = CommunityStats.Day(w.Start), kills = w.Kills, players = w.Players }).ToList(),
        heat = CommunityHeat.Select(h => new { s = Math.Round(h.Strength, 2), t = h.Tip }).ToList(),
        status = CommunityStatus,
    };

    /// <summary>The Help pages, as the app's Help window shows them.</summary>
    private static object PhoneHelp() => new
    {
        tabs = Help.HelpPages.Load().Select(t => new
        {
            name = t.Name,
            pages = t.Pages.Select(p => new { name = p.Name, sections = p.Sections.Select(x => new { heading = x.Heading, text = x.Text }).ToList() }).ToList(),
        }).ToList(),
    };

    private HashSet<string> MyNames() => Logs.Select(l => l.CharacterName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private object PhoneLive(DateTime nowUtc)
    {
        EncounterSnapshot? fight = _pipeline.LiveDps.Snapshot.Active
            .Where(e => e.Participants.Count > 0)
            .OrderByDescending(e => e.EndTime)
            .FirstOrDefault();
        object? shown = null;
        if (fight is not null)
        {
            HashSet<string> mine = MyNames();
            EncounterSnapshot named = fight.WithClassesAt(ClassLabelAt);
            double top = named.Participants.Count > 0 ? named.Participants.Max(p => p.Dps) : 0;
            shown = new
            {
                name = named.TargetName,
                seconds = named.DurationSeconds,
                dps = named.DurationSeconds > 0 ? named.TotalDamage / named.DurationSeconds : 0,
                rows = named.Participants.OrderByDescending(p => p.Dps).Take(PhoneRows).Select(p => new
                {
                    name = p.Name,
                    cls = p.Class,
                    dps = p.Dps,
                    pct = top > 0 ? p.Dps / top * 100 : 0,
                    mine = mine.Contains(p.Name),
                }).ToList(),
            };
        }

        var timers = _pipeline.Triggers.Snapshot.GetActive(nowUtc)
            .Select(t => (Timer: t, Left: (t.PausedUtc ?? nowUtc) > t.ExpiresUtc ? TimeSpan.Zero : t.ExpiresUtc - (t.PausedUtc ?? nowUtc)))
            .OrderBy(t => t.Left)
            .Take(PhoneRows)
            .Select(t => new
            {
                text = t.Timer.Note.Length > 0 ? $"{t.Timer.Text} ({t.Timer.Note})" : t.Timer.Text,
                who = t.Timer.CharacterName,
                left = t.Left.TotalSeconds,
                leftText = PhoneTime(t.Left),
                urgent = t.Left.TotalSeconds <= TimerBarViewModel.UrgentThresholdSeconds,
            })
            .ToList();
        return new { fight = shown, timers, characters = ActiveCharacterNames() };
    }

    /// <summary>Your characters whose logs had a line in the last minute, for the phone's character chips.</summary>
    private List<string> ActiveCharacterNames() => Logs.Where(l => l.IsActiveNow).Select(l => l.CharacterName)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    private static string PhoneTime(TimeSpan left) => left.TotalHours >= 1
        ? ((int)left.TotalHours).ToString(CultureInfo.InvariantCulture) + left.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture)
        : ((int)left.TotalMinutes).ToString(CultureInfo.InvariantCulture) + left.ToString(@"\:ss", CultureInfo.InvariantCulture);

    private object PhoneFights() => new
    {
        rows = Encounters.Where(e => e.Snapshot is not null).Take(PhoneRows).Select(e =>
        {
            EncounterSnapshot s = e.Snapshot!;
            return new
            {
                id = e.Key,
                name = s.TargetName,
                zone = s.Zone,
                when = s.IsActive ? "live" : s.EndTime.ToString("MMM d HH:mm", CultureInfo.CurrentCulture),
                seconds = s.DurationSeconds,
                dps = s.DurationSeconds > 0 ? s.TotalDamage / s.DurationSeconds : 0,
                live = s.IsActive,
            };
        }).ToList(),
    };

    private object? PhoneFight(long id)
    {
        if (Encounters.FirstOrDefault(e => e.Key == id)?.Snapshot is not { } raw)
        {
            return null;
        }

        EncounterSnapshot s = raw.WithClassesAt(ClassLabelAt);
        long top = s.Participants.Count > 0 ? s.Participants.Max(p => p.TotalDamage) : 0;
        return new
        {
            name = s.TargetName,
            zone = s.Zone,
            when = s.IsActive ? "Live" : "Killed " + s.EndTime.ToString("MMM d HH:mm", CultureInfo.CurrentCulture),
            seconds = s.DurationSeconds,
            dps = s.Participants.Select(p => new { name = p.DisplayName, cls = p.Class, total = p.TotalDamage, dps = p.Dps, pct = top > 0 ? p.TotalDamage * 100.0 / top : 0 }).ToList(),
            taken = s.TakenRows.Select(t => new
            {
                name = t.Name,
                total = t.TotalDamage,
                hits = t.Hits,
                avoid = t.Hits + t.Avoided > 0 ? t.Avoided * 100.0 / (t.Hits + t.Avoided) : 0,
            }).ToList(),
            healing = s.HealingRows.OrderByDescending(h => h.Effective).Select(h => new { name = h.Name, hps = h.Hps, effective = h.Effective, overheal = h.Overheal }).ToList(),
            deaths = s.DeathRows.Select(d => new
            {
                when = PhoneTime(d.Time - s.StartTime < TimeSpan.Zero ? TimeSpan.Zero : d.Time - s.StartTime),
                name = d.Name,
                by = d.KilledBy,
            }).ToList(),
        };
    }

    private object PhoneRaid()
    {
        var chain = _pipeline.ChChain.Positions()
            .Where(p => p.Value > 0)
            .OrderBy(p => p.Value)
            .Select(p => new { position = p.Value, name = p.Key, casting = _pipeline.ChChain.IsAwaitingCast(p.Key) })
            .ToList();
        AttendanceRaidRow? raid = AttendanceRaids.OrderByDescending(r => r.Record.Taken).FirstOrDefault();
        IReadOnlyList<object> groups = raid is null
            ? Array.Empty<object>()
            : raid.Record.Members
                .GroupBy(m => m.Group)
                .OrderBy(g => g.Key == 0 ? int.MaxValue : g.Key)
                .Select(g => new
                {
                    group = g.Key,
                    members = g.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(m => new { name = m.Name, level = m.Level, cls = m.Class, role = m.Role }).ToList(),
                })
                .ToList<object>();
        return new
        {
            chain,
            when = raid?.When ?? string.Empty,
            count = raid?.Members ?? 0,
            groups,
            totals = AttendanceTotals.OrderByDescending(t => t.Percent).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Take(PhoneRows)
                .Select(t => new { name = t.Name, cls = t.Class, percent = t.Percent, present = t.Present, raids = t.Raids }).ToList(),
        };
    }

    private object PhoneLoot()
    {
        IReadOnlyList<LootEntry> entries = _pipeline.Loot.Entries;
        return new
        {
            loot = entries.OrderByDescending(e => e.Time).Take(PhoneRows).Select(e => new
            {
                time = e.Time.ToString("MMM d HH:mm", CultureInfo.CurrentCulture),
                item = e.Item,
                looter = e.Looter,
                mob = e.Mob,
            }).ToList(),
            posted = PostedLootRows.OrderByDescending(p => p.TimeSort).Take(PhoneRows)
                .Select(p => new { time = p.Time, mob = p.Mob, poster = p.Poster, items = p.Items }).ToList(),
        };
    }

    private object PhoneCharacters()
    {
        var xp = ExperienceRows.GroupBy(r => r.Character + "|" + r.Server, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return new
        {
            rows = SortedCharacters.Select(l => new
            {
                name = l.CharacterName,
                server = l.ServerName,
                level = l.LevelText,
                cls = l.ClassText,
                active = l.IsActiveNow,
                xp = (xp.TryGetValue(l.CharacterName + "|" + l.ServerName, out ExperienceRowView? x) || xp.TryGetValue(l.CharacterName + "|", out x)) && x.XpSession is { Length: > 0 } s && s != "—" ? "XP " + s : string.Empty,
            }).ToList(),
        };
    }

    private object? PhoneCharacter(string name)
    {
        WatchedLogConfig? log = LogNamed(name);
        if (log is null)
        {
            return null;
        }

        var experience = new List<string[]>();
        if (ExperienceRows.FirstOrDefault(r => r.Character.Equals(name, StringComparison.OrdinalIgnoreCase)
                                               && (r.Server.Length == 0 || r.Server.Equals(log.ServerName, StringComparison.OrdinalIgnoreCase))) is { } x)
        {
            experience.Add(["XP this session", x.XpSession]);
            experience.Add(["XP per hour", x.XpPerHour]);
            experience.Add(["Next level in", x.NextLevel]);
            experience.Add(["AAs gained", x.AaGained.ToString(CultureInfo.CurrentCulture)]);
            experience.Add(["Next AA in", x.NextAa]);
            experience.Add(["Kills with XP", x.Kills.ToString(CultureInfo.CurrentCulture)]);
            experience.Add(["Played", x.Played]);
        }

        Core.Characters.CharacterData? data = _characterData.All().FirstOrDefault(c =>
            c.Name.Equals(log.CharacterName, StringComparison.OrdinalIgnoreCase)
            && (c.Server.Length == 0 || log.ServerName.Length == 0 || c.Server.Equals(log.ServerName, StringComparison.OrdinalIgnoreCase)));
        if (data is not null && data.Spellbook.Count > 0)
        {
            experience.Add(["Spells known", data.Spellbook.Count.ToString(CultureInfo.CurrentCulture)]);
        }

        DateTime nowUtc = DateTime.UtcNow;
        IReadOnlyList<ActiveTimerSnapshot> running = _pipeline.Triggers.Snapshot.GetActive(nowUtc);
        var abilities = TrackedAbilities.Where(a => a.IsEnabled).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(a =>
        {
            ActiveTimerSnapshot? Bar(string suffix) => running.FirstOrDefault(t => t.TriggerId == a.Id
                && t.CharacterName.Equals(log.CharacterName, StringComparison.OrdinalIgnoreCase)
                && t.Text.EndsWith(suffix, StringComparison.Ordinal));
            ActiveTimerSnapshot? active = Bar(Core.Services.AbilityTrackerService.ActiveSuffix);
            ActiveTimerSnapshot? cooldown = Bar(Core.Services.AbilityTrackerService.CooldownSuffix);
            return active is not null
                ? new { name = a.Name, state = "active", text = "active " + PhoneTime(active.ExpiresUtc - nowUtc) }
                : cooldown is not null
                    ? new { name = a.Name, state = "cooldown", text = "ready in " + PhoneTime(cooldown.ExpiresUtc - nowUtc) }
                    : new { name = a.Name, state = "ready", text = "ready" };
        }).ToList();

        return new
        {
            name = log.CharacterName,
            summary = $"{log.LevelText} {log.ClassText} · {log.ServerName}",
            experience,
            abilities,
            missing = (data?.Missing ?? new List<Core.Characters.SpellListEntry>())
                .OrderByDescending(m => m.Level).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new { level = m.Level, name = m.Name }).ToList(),
        };
    }

    private object PhoneChat(string channel, IReadOnlyDictionary<string, string> query)
    {
        if (channel == "tells")
        {
            string to = query.GetValueOrDefault("who") ?? string.Empty;
            return new
            {
                rows = TellRows.Where(t => to.Length == 0 || t.To.Equals(to, StringComparison.OrdinalIgnoreCase)).Take(PhoneRows)
                    .Select(t => new { when = t.When, to = t.To, from = t.From, text = t.Message, answered = !t.IsUnanswered }).ToList(),
                characters = ActiveCharacterNames(),
            };
        }

        Core.Chat.ChatChannel? only = channel switch
        {
            "say" => Core.Chat.ChatChannel.Say,
            "group" => Core.Chat.ChatChannel.Group,
            "raid" => Core.Chat.ChatChannel.Raid,
            "guild" => Core.Chat.ChatChannel.Guild,
            "ooc" => Core.Chat.ChatChannel.Ooc,
            "shout" => Core.Chat.ChatChannel.Shout,
            "auction" => Core.Chat.ChatChannel.Auction,
            "channels" => Core.Chat.ChatChannel.Channel,
            _ => null,
        };
        string mine = query.GetValueOrDefault("who") ?? string.Empty;
        var rows = new List<object>();
        DateTime today = _clock().Date;
        foreach (MergedChatLine merged in ChatMerge.NewestFirst(_pipeline.Chat.All()))
        {
            if (rows.Count >= PhoneRows)
            {
                break;
            }

            ChatLine line = merged.Line;
            if ((only is { } c && line.Channel != c)
                || (mine.Length > 0 && !merged.SeenBy.Contains(mine, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            DateTime local = line.Utc.ToLocalTime();
            rows.Add(new
            {
                when = local.ToString(local.Date == today ? "HH:mm:ss" : "MMM d HH:mm", CultureInfo.CurrentCulture),
                channel = ChannelLabel(line),
                who = line.Speaker,
                text = line.Text,
                you = merged.IsYou,
                seen = merged.SeenText,
            });
        }

        return new { rows, characters = ActiveCharacterNames() };
    }

    /// <summary>The phone's Log Search: every channel of your logs from the last 30 days, the newest 200 matches.</summary>
    private async Task<object> PhoneSearchAsync(string query)
    {
        if (LogSearchService.ParseQuery(query).Count == 0)
        {
            return new { status = "Type something to search for.", rows = Array.Empty<object>() };
        }

        Dispatcher? dispatcher = _phoneDispatcher;
        if (dispatcher is null)
        {
            return new { status = "The app isn't ready.", rows = Array.Empty<object>() };
        }

        (List<(string Character, string Path)> files, DateTime now) = await dispatcher.InvokeAsync(() => (SearchableLogs(), _clock()));
        if (files.Count == 0)
        {
            return new { status = "No logs to search. Add a character's log on the Characters tab.", rows = Array.Empty<object>() };
        }

        // All of your logs, newest first: the last month, then the last year, then everything, until enough matches are found.
        LogSearchResult result = await Task.Run(() =>
        {
            LogSearchResult found = LogSearchService.Search(files, query, Core.Search.ChatChannel.All, now.AddDays(-30), PhoneRows);
            if (!found.HitLimit)
            {
                found = LogSearchService.Search(files, query, Core.Search.ChatChannel.All, now.AddDays(-365), PhoneRows);
            }

            if (!found.HitLimit)
            {
                found = LogSearchService.Search(files, query, Core.Search.ChatChannel.All, null, PhoneRows * 20); // read forward: keep plenty, the newest are shown
            }

            return found;
        }).ConfigureAwait(false);
        return new
        {
            status = $"{Math.Min(result.Hits.Count, PhoneRows):N0} match{(result.Hits.Count == 1 ? string.Empty : "es")} in {result.FilesSearched} log{(result.FilesSearched == 1 ? string.Empty : "s")}" +
                     (result.Hits.Count >= PhoneRows ? $", newest {PhoneRows} shown." : "."),
            rows = result.Hits.OrderByDescending(h => h.Time)
                .GroupBy(h => (h.Message, Bucket: h.Time.Ticks / ChatMerge.Window.Ticks))
                .Select(g => g.First() with { Character = string.Join(", ", g.Select(h => h.Character).Distinct(StringComparer.OrdinalIgnoreCase)) })
                .Take(PhoneRows)
                .Select(h => new
            {
                time = h.Time.ToString("MMM d HH:mm", CultureInfo.CurrentCulture),
                character = h.Character,
                channel = ChannelName(h.Channel),
                line = h.Message,
            }).ToList(),
        };
    }
}
