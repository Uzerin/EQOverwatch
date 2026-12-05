using System.Globalization;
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
        PhoneView = settings.PhoneView;
        ApplyPhoneView();
    }

    private void SavePhoneView(Core.Settings.AppSettings settings)
    {
        settings.PhoneView = PhoneView;
        settings.PhoneViewKey = _phoneViewKey;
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
        _phoneServer ??= new PhoneViewServer(PhoneSectionAsync);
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
        if (_phoneServer is not { IsRunning: true } || nowUtc < _nextPhoneAddressCheck)
        {
            return;
        }

        _nextPhoneAddressCheck = nowUtc.AddMinutes(1);
        string? address = PhoneViewServer.LocalAddress();
        string link = PhoneViewServer.Link(address, _phoneServer.Port, _phoneViewKey);
        if (link != PhoneViewLink)
        {
            PhoneViewLink = link;
        }

        PhoneViewStatus = address is null
            ? "On, but this PC isn't on a home network right now."
            : "On. Scan the code with a phone on the same Wi-Fi. Windows may ask once to allow EQ Overwatch on private networks. Read-only; keep the code private.";
    }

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
        "chat" => PhoneChat(query.GetValueOrDefault("ch") ?? "all"),
        _ => null,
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
            EncounterSnapshot named = fight.WithClassesOnServer(ClassLabelOnServer);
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
        return new { fight = shown, timers };
    }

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
                when = s.StartTime.ToString("ddd HH:mm", CultureInfo.CurrentCulture),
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

        EncounterSnapshot s = raw.WithClassesOnServer(ClassLabelOnServer);
        long top = s.Participants.Count > 0 ? s.Participants.Max(p => p.TotalDamage) : 0;
        return new
        {
            name = s.TargetName,
            zone = s.Zone,
            when = s.StartTime.ToString("ddd MMM d, HH:mm", CultureInfo.CurrentCulture),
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
        var xp = ExperienceRows.GroupBy(r => r.Character, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return new
        {
            rows = SortedCharacters.Select(l => new
            {
                name = l.CharacterName,
                server = l.ServerName,
                level = l.LevelText,
                cls = l.ClassText,
                active = l.IsActiveNow,
                xp = xp.TryGetValue(l.CharacterName, out ExperienceRowView? x) && x.XpSession is { Length: > 0 } s && s != "—" ? "XP " + s : string.Empty,
            }).ToList(),
        };
    }

    private object? PhoneCharacter(string name)
    {
        WatchedLogConfig? log = SortedCharacters.FirstOrDefault(l => l.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (log is null)
        {
            return null;
        }

        var experience = new List<string[]>();
        if (ExperienceRows.FirstOrDefault(r => r.Character.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } x)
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

        return new
        {
            name = log.CharacterName,
            summary = $"{log.LevelText} {log.ClassText} · {log.ServerName}",
            experience,
            missing = (data?.Missing ?? new List<Core.Characters.SpellListEntry>())
                .OrderByDescending(m => m.Level).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new { level = m.Level, name = m.Name }).ToList(),
        };
    }

    private object PhoneChat(string channel)
    {
        if (channel == "tells")
        {
            return new
            {
                rows = TellRows.Take(PhoneRows).Select(t => new { when = t.When, to = t.To, from = t.From, text = t.Message, answered = !t.IsUnanswered }).ToList(),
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
        IReadOnlyList<ChatLine> all = _pipeline.Chat.All();
        var rows = new List<object>();
        DateTime today = _clock().Date;
        for (int i = all.Count - 1; i >= 0 && rows.Count < PhoneRows; i--)
        {
            ChatLine line = all[i];
            if (only is { } c && line.Channel != c)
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
                you = line.IsYou,
            });
        }

        return new { rows };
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

        (List<(string Character, string Path)> files, DateTime from) = await dispatcher.InvokeAsync(() => (SearchableLogs(), _clock().AddDays(-30)));
        if (files.Count == 0)
        {
            return new { status = "No logs to search. Add a character's log on the Characters tab.", rows = Array.Empty<object>() };
        }

        LogSearchResult result = await Task.Run(() => LogSearchService.Search(files, query, Core.Search.ChatChannel.All, from, PhoneRows)).ConfigureAwait(false);
        return new
        {
            status = $"{result.Hits.Count:N0} match{(result.Hits.Count == 1 ? string.Empty : "es")} in {result.FilesSearched} log{(result.FilesSearched == 1 ? string.Empty : "s")}" +
                     (result.HitLimit ? $", stopped at {PhoneRows}." : "."),
            rows = result.Hits.OrderByDescending(h => h.Time).Select(h => new
            {
                time = h.Time.ToString("MMM d HH:mm", CultureInfo.CurrentCulture),
                character = h.Character,
                channel = ChannelName(h.Channel),
                line = h.Message,
            }).ToList(),
        };
    }
}
