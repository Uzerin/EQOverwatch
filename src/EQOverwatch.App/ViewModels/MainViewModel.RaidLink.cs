using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.RaidLink;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

// Raid Link: the raid's apps share their own numbers after every raid boss kill (the boss and the trash since their last report), so every
// linked Encounter list shows the whole raid's real parse. A key said in any chat channel joins the link; it ends when every linked
// character has left the raid, camped, or gone an hour without a log line.
public sealed partial class MainViewModel
{
    public const int RaidLinkRaidTab = 5;

    /// <summary>How often a linked app checks its characters in (and fetches new reports).</summary>
    private static readonly TimeSpan RaidLinkCheckInEvery = TimeSpan.FromMinutes(5);

    /// <summary>When reports are fetched after a kill: then every 2 minutes until 10 minutes after it.</summary>
    private static readonly TimeSpan[] RaidLinkPollsAfterKill =
    {
        TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4),
        TimeSpan.FromMinutes(6), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10),
    };

    /// <summary>The longest a kill's Discord post waits for every linked raider's report.</summary>
    private static readonly TimeSpan RaidLinkPostWait = TimeSpan.FromMinutes(2);

    /// <summary>How long after posting a kill a bigger merged picture still replaces it.</summary>
    private static readonly TimeSpan RaidLinkPostUpdateFor = TimeSpan.FromMinutes(10);

    private readonly RaidLinkStore _raidLinkStore = new();
    private readonly ConcurrentQueue<EncounterSnapshot> _raidLinkKills = new();
    private readonly List<DateTime> _raidLinkPolls = new();
    private readonly List<string> _raidLinkLeft = new();
    private readonly HashSet<string> _raidLinkLeftKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _raidLinkSealed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _raidLinkNames = new(StringComparer.Ordinal);
    private readonly List<(EncounterSnapshot Fight, DateTime KilledUtc)> _raidLinkPendingPosts = new();
    private readonly List<(EncounterSnapshot Fight, DateTime PostedUtc, int Reported)> _raidLinkPosted = new();
    private readonly ConditionalWeakTable<EncounterSnapshot, Tuple<long, EncounterSnapshot>> _raidLinkMerged = new();
    private IRaidLinkClient? _raidLinkClient;
    private string? _raidLinkStorePath;
    private RaidLinkSession? _raidLink;
    private long _raidLinkSince;
    private DateTime _raidLinkNextCheckIn;
    private bool _raidLinkBusy;
    private byte[]? _raidLinkReport;
    private long _raidLinkSavedVersion;
    private IReadOnlyList<string> _raidLinkConnected = Array.Empty<string>();

    /// <summary>Raid Link tab: join a link whose key is said in any chat channel.</summary>
    [ObservableProperty]
    private bool _raidLinkAutoJoin = true;

    /// <summary>Raid Link tab: "Linked as Stackprime, Ream · 37 connected", or "Not linked."</summary>
    [ObservableProperty]
    private string _raidLinkStatus = "Not linked.";

    /// <summary>Raid Link tab: who is connected, one per line (the status line's tooltip).</summary>
    [ObservableProperty]
    private string _raidLinkConnectedText = string.Empty;

    /// <summary>Raid Link tab: the key typed or pasted to join by hand.</summary>
    [ObservableProperty]
    private string _raidLinkKeyInput = string.Empty;

    /// <summary>Raid Link tab: the last thing that happened (joined, sent, a problem).</summary>
    [ObservableProperty]
    private string _raidLinkNote = string.Empty;

    /// <summary>True while this PC is in a link.</summary>
    [ObservableProperty]
    private bool _isRaidLinked;

    /// <summary>"7KQ4-M2XD" while linked.</summary>
    [ObservableProperty]
    private string _raidLinkKeyText = string.Empty;

    /// <summary>Sets up the server connection and the file the raid's reports are kept in (two weeks).</summary>
    public void ConfigureRaidLink(IRaidLinkClient client, string storePath)
    {
        _raidLinkClient = client;
        _raidLinkStorePath = storePath;
        _raidLinkStore.Load(storePath);
        _raidLinkStore.Prune(DateTime.Now);
        _raidLinkSavedVersion = _raidLinkStore.Version;
    }

    private void RestoreRaidLink(AppSettings settings)
    {
        RaidLinkAutoJoin = settings.RaidLinkAutoJoin;
        _raidLinkSince = settings.RaidLinkSince;
        if (settings.RaidLinkKey is { } key && RaidLinkKey.Parse(key) is { } parsed && settings.RaidLinkCharacters is { Count: > 0 } characters)
        {
            var session = new RaidLinkSession(parsed, settings.RaidLinkJoinedUtc ?? DateTime.UtcNow, settings.RaidLinkFrom ?? "you");
            foreach ((string name, DateTime last) in characters)
            {
                session.Restore(name, DateTime.SpecifyKind(last, DateTimeKind.Utc));
            }

            if (settings.RaidLinkLastReportUtc is { } reported)
            {
                session.LastReportUtc = DateTime.SpecifyKind(reported, DateTimeKind.Utc);
            }

            _raidLink = session;
            _raidLinkNextCheckIn = DateTime.UtcNow; // check in once the app is up
        }

        ShowRaidLink();
    }

    private void SaveRaidLink(AppSettings settings)
    {
        settings.RaidLinkAutoJoin = RaidLinkAutoJoin;
        settings.RaidLinkSince = _raidLinkSince;
        settings.RaidLinkKey = _raidLink?.Key;
        settings.RaidLinkFrom = _raidLink?.JoinedFrom;
        settings.RaidLinkJoinedUtc = _raidLink?.JoinedUtc;
        settings.RaidLinkCharacters = _raidLink is { } link ? new Dictionary<string, DateTime>(link.LastLines, StringComparer.OrdinalIgnoreCase) : null;
        settings.RaidLinkLastReportUtc = _raidLink?.LastReportUtc;
    }

    partial void OnRaidLinkAutoJoinChanged(bool value) => RequestSave();

    // ───────────── joining and leaving ─────────────

    /// <summary>Starts a new link: makes a key, links the active characters, and copies the line to say in raid chat.</summary>
    [RelayCommand]
    private void StartRaidLink()
    {
        JoinRaidLink(RaidLinkKey.New(), "you", DateTime.UtcNow);
        CopyRaidLinkLine();
    }

    /// <summary>Joins the link whose key was typed or pasted.</summary>
    [RelayCommand]
    private void JoinRaidLinkByKey()
    {
        if (RaidLinkKey.Parse(RaidLinkKeyInput) is not { } key)
        {
            RaidLinkNote = "That isn't a raid link key. It looks like 7KQ4-M2XD.";
            return;
        }

        JoinRaidLink(key, "you", DateTime.UtcNow);
        RaidLinkKeyInput = string.Empty;
    }

    /// <summary>Copies "/rsay {EQO:LINK:…}" so it can be pasted in EverQuest (anyone linked can say it again for late joiners).</summary>
    [RelayCommand]
    private void CopyRaidLinkLine()
    {
        if (_raidLink is not { } link)
        {
            return;
        }

        try
        {
            _clipboard.SetText("/rsay " + RaidLinkKey.Token(link.Key));
            RaidLinkNote = "Copied. Paste it in EverQuest and press Enter: every raider's app joins the link.";
        }
        catch (Exception ex)
        {
            RaidLinkNote = $"The clipboard could not be used: {ex.Message}";
        }
    }

    /// <summary>Leaves the link (every linked character).</summary>
    [RelayCommand]
    private void LeaveRaidLink()
    {
        if (_raidLink is { } link)
        {
            _raidLinkLeftKeys.Add(link.Key); // said again in chat, it doesn't pull you back in
        }

        EndRaidLink("You left the Raid Link.");
    }

    private void JoinRaidLink(string key, string from, DateTime utcNow)
    {
        if (_raidLink is { } current && current.Key == key)
        {
            return;
        }

        if (_raidLink is not null)
        {
            EndRaidLink(null);
        }

        var session = new RaidLinkSession(key, utcNow, from);
        CharacterActivityLines(out IReadOnlyList<(string Character, DateTime LastLineUtc)> lines);
        foreach ((string character, DateTime last) in lines)
        {
            if (utcNow - last <= Core.Pipeline.CharacterActivityService.ActiveWindow)
            {
                session.Add(character, last);
            }
        }

        if (session.IsEmpty)
        {
            RaidLinkNote = "No character is playing right now: log in, then join again.";
            return;
        }

        _raidLink = session;
        _raidLinkSince = 0;
        _raidLinkConnected = Array.Empty<string>();
        _raidLinkNextCheckIn = utcNow;
        RaidLinkNote = from == "you" ? $"Linked with key {RaidLinkKey.Display(key)}." : $"Joined the Raid Link {from} said in chat.";
        if (from != "you")
        {
            LiveNoticeRequested?.Invoke(new NoticeInfo($"Joined Raid Link from {from}", "Your boss kills now share with the raid. Leave it on the Raid tab."), false);
        }

        ShowRaidLink();
        RequestSave();
    }

    private void EndRaidLink(string? note)
    {
        if (_raidLink is not { } link)
        {
            return;
        }

        // Tell the server they're gone, so the connected count drops at once.
        _raidLinkLeft.AddRange(link.Characters);
        string key = link.Key;
        List<string> left = _raidLinkLeft.ToList();
        _raidLinkLeft.Clear();
        _raidLink = null;
        _raidLinkPolls.Clear();
        _raidLinkPendingPosts.Clear();
        _raidLinkConnected = Array.Empty<string>();
        if (_raidLinkClient is { } client)
        {
            (string id, string installKey) = DiscordInstall();
            _ = client.ExchangeAsync(RaidLinkKey.Room(key), id, installKey, Array.Empty<(string, string)>(),
                left.Select(c => RaidLinkKey.Member(key, c)).ToList(), null, long.MaxValue);
        }

        if (note is not null)
        {
            RaidLinkNote = note;
        }

        ShowRaidLink();
        RequestSave();
    }

    private void CharacterActivityLines(out IReadOnlyList<(string Character, DateTime LastLineUtc)> lines) => lines = _pipeline.Activity.LastLines();

    private void ShowRaidLink()
    {
        IsRaidLinked = _raidLink is not null;
        RaidLinkKeyText = _raidLink is { } link ? RaidLinkKey.Display(link.Key) : string.Empty;
        if (_raidLink is not { } session)
        {
            RaidLinkStatus = "Not linked.";
            RaidLinkConnectedText = string.Empty;
            return;
        }

        int connected = Math.Max(_raidLinkConnected.Count, session.Characters.Count);
        RaidLinkStatus = $"Linked as {string.Join(", ", session.Characters)} · {connected.ToString(CultureInfo.CurrentCulture)} connected"
            + (session.JoinedFrom == "you" ? string.Empty : $" · from {session.JoinedFrom}");
        RaidLinkConnectedText = _raidLinkConnected.Count > 0 ? string.Join("\n", _raidLinkConnected) : string.Join("\n", session.Characters);
    }

    // ───────────── the tick ─────────────

    private void TickRaidLink(DateTime utcNow)
    {
        while (_pipeline.RaidLink.Lines.TryDequeue(out RaidLinkLine line))
        {
            if (line.Key is { } heard)
            {
                if (RaidLinkAutoJoin && _raidLink?.Key != heard && !_raidLinkLeftKeys.Contains(heard))
                {
                    JoinRaidLink(heard, line.Speaker.Length > 0 ? line.Speaker : line.Character, utcNow);
                }

                continue;
            }

            if (_raidLink?.OnLine(line.Character, line.Message, line.Utc) is { } gone)
            {
                _raidLinkLeft.Add(gone);
                _raidLinkNextCheckIn = utcNow;
            }
        }

        while (_raidLinkKills.TryDequeue(out EncounterSnapshot? kill))
        {
            if (_raidLink is not null)
            {
                SendRaidLinkReport(kill, utcNow);
            }
        }

        if (_raidLink is { } link)
        {
            foreach ((string character, DateTime last) in _pipeline.Activity.LastLines())
            {
                link.Seen(character, last);
            }

            foreach (string gone in link.Tick(utcNow))
            {
                _raidLinkLeft.Add(gone);
                _raidLinkNextCheckIn = utcNow;
            }

            if (link.IsEmpty)
            {
                EndRaidLink("The Raid Link ended: none of your characters is in the raid any more.");
                return;
            }

            ReportMissedKills(link, utcNow);
            bool pollDue = _raidLinkPolls.Count > 0 && _raidLinkPolls[0] <= utcNow;
            if (!_raidLinkBusy && (utcNow >= _raidLinkNextCheckIn || pollDue || _raidLinkReport is not null || _raidLinkLeft.Count > 0))
            {
                _raidLinkPolls.RemoveAll(p => p <= utcNow);
                _ = ExchangeRaidLinkAsync(link, utcNow);
            }
        }

        TickRaidLinkPosts(utcNow);
        if (_raidLinkStore.Version != _raidLinkSavedVersion && _raidLinkStorePath is { } path && !_raidLinkBusy)
        {
            _raidLinkSavedVersion = _raidLinkStore.Version;
            try
            {
                _raidLinkStore.Save(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// A raid boss kill another app reported that this PC fought but never saw die (out of range of the death message): reports it as soon
    /// as this PC's copy of the fight is over.
    /// </summary>
    private void ReportMissedKills(RaidLinkSession link, DateTime utcNow)
    {
        DateTime after = link.LastReportUtc.ToLocalTime();
        foreach ((string mob, DateTime end) in _raidLinkStore.KillsAfter(after, OwnRaidLinkApp()))
        {
            EncounterSnapshot? mine = _pipeline.LiveDps.Snapshot.Completed
                .Where(f => string.Equals(f.TargetName, mob, StringComparison.OrdinalIgnoreCase) && Math.Abs((f.EndTime - end).TotalSeconds) <= 120)
                .OrderBy(f => Math.Abs((f.EndTime - end).TotalSeconds))
                .FirstOrDefault();
            if (mine is not null && mine.EndTime > after)
            {
                SendRaidLinkReport(mine, utcNow);
                return;
            }
        }
    }

    /// <summary>This install's id in reports (not secret: it only tells this app's reports apart).</summary>
    private string OwnRaidLinkApp()
    {
        (string id, _) = DiscordInstall();
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("raidlink app " + id)))[..16];
    }

    /// <summary>Builds this app's report after a raid boss kill (the boss and every fight since the last report) and queues it to send.</summary>
    private void SendRaidLinkReport(EncounterSnapshot boss, DateTime utcNow)
    {
        if (_raidLink is not { } link)
        {
            return;
        }

        DateTime after = link.LastReportUtc.ToLocalTime();
        DateTime upTo = boss.EndTime.AddSeconds(1);
        List<EncounterSnapshot> fights = _pipeline.LiveDps.Snapshot.Completed
            .Where(f => f.EndTime > after && f.EndTime <= upTo && !f.IsActive && f.TotalDamage > 0)
            .Where(f => link.Characters.Any(c => f.Participants.Any(p => p.Name.Equals(c, StringComparison.OrdinalIgnoreCase))
                || f.TakenRows.Any(t => t.Name.Equals(c, StringComparison.OrdinalIgnoreCase))
                || f.HealingRows.Any(h => h.Name.Equals(c, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(f => f.EndTime)
            .Take(RaidLinkReport.MaxFights)
            .Select(RaidLinkReport.Trim)
            .ToList();
        if (!fights.Any(f => RaidLinkStore.Same(f, boss)))
        {
            fights.Insert(0, RaidLinkReport.Trim(boss));
        }

        var report = new RaidLinkReport(
            RaidLinkReport.CurrentVersion, OwnRaidLinkApp(), link.Characters.ToList(), Math.Max(_raidLinkConnected.Count, link.Characters.Count),
            utcNow, (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes, fights);
        _raidLinkStore.Add(report, TimeZoneInfo.Local.GetUtcOffset(DateTime.Now));
        DateTime bossUtc = DateTime.SpecifyKind(boss.EndTime, DateTimeKind.Local).ToUniversalTime();
        if (bossUtc > link.LastReportUtc)
        {
            link.LastReportUtc = bossUtc;
        }

        try
        {
            _raidLinkReport = report.Pack(link.Key);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.Security.Cryptography.CryptographicException)
        {
            RaidLinkNote = $"The report for {boss.TargetName} could not be made: {ex.Message}";
            return;
        }

        _raidLinkPolls.Clear();
        _raidLinkPolls.AddRange(RaidLinkPollsAfterKill.Select(wait => utcNow + wait));
        RequestSave();
    }

    /// <summary>One call to the server: checks in, sends the waiting report, and reads the new reports.</summary>
    private async Task ExchangeRaidLinkAsync(RaidLinkSession link, DateTime utcNow)
    {
        if (_raidLinkClient is not { } client)
        {
            return;
        }

        _raidLinkBusy = true;
        _raidLinkNextCheckIn = utcNow + RaidLinkCheckInEvery;
        string key = link.Key;
        byte[]? report = _raidLinkReport;
        List<string> left = _raidLinkLeft.ToList();
        _raidLinkLeft.Clear();
        string? problem = null;
        try
        {
            List<(string Member, string SealedName)> members = new();
            foreach (string character in link.Characters)
            {
                if (!_raidLinkSealed.TryGetValue(key + "|" + character, out string? sealedName))
                {
                    sealedName = await Task.Run(() => RaidLinkReport.SealName(key, character)).ConfigureAwait(true);
                    _raidLinkSealed[key + "|" + character] = sealedName;
                }

                members.Add((RaidLinkKey.Member(key, character), sealedName));
            }

            (string id, string installKey) = DiscordInstall();
            RaidLinkExchange? answer = await client.ExchangeAsync(RaidLinkKey.Room(key), id, installKey, members,
                left.Select(c => RaidLinkKey.Member(key, c)).ToList(), report, _raidLinkSince, why => problem = why).ConfigureAwait(true);
            if (answer is null)
            {
                _raidLinkLeft.AddRange(left);
                _raidLinkNextCheckIn = DateTime.UtcNow + TimeSpan.FromMinutes(1); // try again soon; the report stays queued
                RaidLinkNote = $"Raid Link: {problem ?? "the Overwatch server could not be reached"}.";
                return;
            }

            if (ReferenceEquals(_raidLinkReport, report))
            {
                _raidLinkReport = null;
                if (report is not null)
                {
                    RaidLinkNote = $"Sent your numbers ({DateTime.Now.ToString("t", CultureInfo.CurrentCulture)}).";
                }
            }

            if (_raidLink?.Key != key)
            {
                return; // left or switched while the call was out
            }

            _raidLinkSince = Math.Max(_raidLinkSince, answer.Next);
            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            List<RaidLinkReport> read = await Task.Run(() =>
            {
                var list = new List<RaidLinkReport>();
                foreach (RaidLinkSealedReport sealedReport in answer.Reports)
                {
                    if (RaidLinkReport.Unpack(key, sealedReport.Data) is { } opened)
                    {
                        list.Add(opened);
                    }
                }

                foreach (RaidLinkMemberSeen member in answer.Members)
                {
                    if (!_raidLinkNames.ContainsKey(member.SealedName) && RaidLinkReport.OpenName(key, member.SealedName) is { } name)
                    {
                        _raidLinkNames[member.SealedName] = name;
                    }
                }

                return list;
            }).ConfigureAwait(true);

            foreach (RaidLinkReport opened in read)
            {
                _raidLinkStore.Add(opened, offset);
            }

            _raidLinkConnected = answer.Members
                .Select(m => _raidLinkNames.TryGetValue(m.SealedName, out string? name) ? name : null)
                .OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            ShowRaidLink();
            if (read.Count > 0)
            {
                RefilterEncounters();
            }
        }
        finally
        {
            _raidLinkBusy = false;
        }
    }

    // ───────────── merged parses ─────────────

    /// <summary>The fight as the linked raid saw it, or the fight itself when no linked app reported it.</summary>
    private EncounterSnapshot RaidLinked(EncounterSnapshot fight)
    {
        if (fight.IsActive || fight.CombinedCount > 0 || _raidLinkStore.Count == 0 || !_raidLinkStore.Mentions(fight.TargetName))
        {
            return fight;
        }

        long version = _raidLinkStore.Version;
        if (_raidLinkMerged.TryGetValue(fight, out Tuple<long, EncounterSnapshot>? cached) && cached.Item1 == version)
        {
            return cached.Item2;
        }

        IReadOnlyList<RaidLinkFight> copies = _raidLinkStore.Find(fight);
        EncounterSnapshot merged = copies.Count == 0 ? fight : RaidLinkMerger.Merge(fight, copies);
        _raidLinkMerged.AddOrUpdate(fight, Tuple.Create(version, merged));
        return merged;
    }

    // ───────────── Discord ─────────────

    /// <summary>True while a kill's Discord post should wait for the raid's reports.</summary>
    private bool RaidLinkHoldsPosts => _raidLink is not null;

    private void QueueRaidLinkPost(EncounterSnapshot fight, DateTime killedUtc) => _raidLinkPendingPosts.Add((fight, killedUtc));

    /// <summary>
    /// Posts a held kill once every linked raider reported it (or 2 minutes passed), and replaces a posted picture when more raiders'
    /// numbers came in within 10 minutes.
    /// </summary>
    private void TickRaidLinkPosts(DateTime utcNow)
    {
        for (int i = _raidLinkPendingPosts.Count - 1; i >= 0; i--)
        {
            (EncounterSnapshot fight, DateTime killed) = _raidLinkPendingPosts[i];
            EncounterSnapshot merged = RaidLinked(fight);
            bool everyone = merged.RaidLinkReported > 0 && merged.RaidLinkReported >= merged.RaidLinkExpected;
            if (everyone || utcNow - killed >= RaidLinkPostWait)
            {
                _raidLinkPendingPosts.RemoveAt(i);
                _raidLinkPosted.Add((fight, utcNow, merged.RaidLinkReported));
                _ = SendKill(merged, manual: false);
            }
        }

        for (int i = _raidLinkPosted.Count - 1; i >= 0; i--)
        {
            (EncounterSnapshot fight, DateTime posted, int reported) = _raidLinkPosted[i];
            if (utcNow - posted > RaidLinkPostUpdateFor)
            {
                _raidLinkPosted.RemoveAt(i);
                continue;
            }

            EncounterSnapshot merged = RaidLinked(fight);
            if (merged.RaidLinkReported > reported)
            {
                _raidLinkPosted[i] = (fight, posted, merged.RaidLinkReported);
                _ = SendKill(merged, manual: false, update: true);
            }
        }
    }
}
