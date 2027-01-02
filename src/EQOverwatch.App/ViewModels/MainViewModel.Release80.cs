using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Leveling;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Resists;
using EQOverwatch.Core.Spells;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.App.ViewModels;

// Release 1.0.80: shared mob stats (regen/HP, levels, resists, best kills), the Leveling tab's AA mode, time to level, best mobs, plat per
// hour and mob levels, the Experience tab's zone median, the DPS overlay's regen warning, the Mob Card's kill time, level history, and
// server boxes that follow the character you are playing.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan MobStatsDownloadEvery = TimeSpan.FromHours(6);

    private readonly Dictionary<string, SharedMobStats> _sharedMobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _nextMobStatsUpload = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _nextMobStatsDownload = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _sharedLevelingAt = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, long> _mobStatsSharedThrough = new(StringComparer.OrdinalIgnoreCase);
    private IMobStatsService? _mobStatsService;
    private bool _mobStatsBusy;
    private long _loginsFollowed;

    public ObservableCollection<BestMobView> LevelingBestMobs { get; } = new();

    /// <summary>The Leveling tab ranks by AA points instead of experience.</summary>
    [ObservableProperty]
    private bool _levelingAa;

    [ObservableProperty]
    private LevelingZoneView? _selectedLevelingZone;

    [ObservableProperty]
    private string _levelingBestMobsTitle = string.Empty;

    /// <summary>"Next level in ~1:20 · end of band in ~6:40 (at Chardok's 42.0%/hour)", or empty.</summary>
    [ObservableProperty]
    private string _levelingEtaText = string.Empty;

    [ObservableProperty]
    private bool _useSharedMobStats = true;

    [ObservableProperty]
    private bool _shareMyMobStats = true;

    [ObservableProperty]
    private string _mobStatsShareSummary = string.Empty;

    /// <summary>"Shared mob stats from 2 h ago", or empty.</summary>
    [ObservableProperty]
    private string _mobStatsFreshness = string.Empty;

    /// <summary>The last mob stats upload or download (for tests).</summary>
    public Task MobStatsTask { get; private set; } = Task.CompletedTask;

    private LevelingMode LevelingMode_ => LevelingAa ? LevelingMode.Aa : LevelingMode.Exp;

    partial void OnLevelingAaChanged(bool value)
    {
        OnPropertyChanged(nameof(LevelingExp));
        if (!_restoring)
        {
            RequestSave();
        }

        ShowLeveling();
    }

    partial void OnSelectedLevelingZoneChanged(LevelingZoneView? value) => ShowBestMobs();

    partial void OnUseSharedMobStatsChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
            _nextMobStatsDownload.Clear();
            ClearRegenCache();
            if (value)
            {
                SharingSwitchedOn();
            }
        }
    }

    partial void OnShareMyMobStatsChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
            _nextMobStatsUpload.Clear();
            if (value)
            {
                SharingSwitchedOn();
            }
        }
    }

    public void ConfigureMobStats(IMobStatsService service)
    {
        _mobStatsService = service;
        _nextMobStatsDownload.Clear();
        _nextMobStatsUpload.Clear();
    }

    private void RestoreRelease80(Core.Settings.AppSettings settings)
    {
        UseSharedMobStats = settings.UseSharedMobStats;
        ShareMyMobStats = settings.ShareMyMobStats;
        _mobStatsSharedThrough = new Dictionary<string, long>(settings.MobStatsSharedThrough ?? new(), StringComparer.OrdinalIgnoreCase);
        _killZonesScanned = settings.KillZonesScanned;
        _historySightingsRead = settings.HistorySightingsRead && settings.ClassHistoryUncapped; // read again once in 1.17.1
        _whatsNewSeenVersion = settings.WhatsNewSeenVersion ?? string.Empty;
        ShowWhatsNewAfterUpdates = settings.ShowWhatsNew;
        ServerStatusAlerts = settings.ServerStatusAlerts;
    }

    // ───────────── shared mob stats ─────────────

    /// <summary>Every tick: shares mob stats once a day per server and downloads everyone's every few hours.</summary>
    private void RefreshMobStats(DateTime nowUtc)
    {
        if (_mobStatsService is not { } service || _mobStatsBusy || (!UseSharedMobStats && !ShareMyMobStats))
        {
            return;
        }

        List<string> servers = Logs.Select(l => l.ServerName).Where(LogFileName.IsServerName).Select(s => s.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> upload = ShareMyMobStats && SharedUploadsOpen ? servers.Where(s => nowUtc >= _nextMobStatsUpload.GetValueOrDefault(s)).ToList() : new();
        List<string> download = UseSharedMobStats ? DownloadServers(servers).Where(s => nowUtc >= _nextMobStatsDownload.GetValueOrDefault(s)).ToList() : new();
        if (upload.Count == 0 && download.Count == 0)
        {
            return;
        }

        MobStatsTask = SyncMobStatsAsync(service, upload, download, nowUtc);
    }

    private async Task SyncMobStatsAsync(IMobStatsService service, List<string> upload, List<string> download, DateTime nowUtc)
    {
        _mobStatsBusy = true;
        try
        {
            foreach (string server in upload)
            {
                _nextMobStatsUpload[server] = Core.Settings.PacificDay.NextMidnightUtc(nowUtc); // once a Pacific day
                (MobStatsUpload body, long through) = await Task.Run(() => BuildMobStatsUpload(server));
                if (body.Kills.Count + body.Levels.Count + body.Resists.Count + (body.Buys?.Count ?? 0) == 0)
                {
                    continue;
                }

                EnsureAnonymousId();
                if (await service.UploadAsync(server, AnonymousId, AnonymousKey, body))
                {
                    _mobStatsSharedThrough[server] = through;
                    RequestSave();
                }
            }

            foreach (string server in download)
            {
                _nextMobStatsDownload[server] = nowUtc + MobStatsDownloadEvery;
                _sharedMobs[server] = await service.DownloadAsync(server);
            }

            ClearRegenCache();
            _mobTypesDirty = true;
            ReportSharing("Mob stats", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            ReportSharing("Mob stats", ex.Message, ex);
        }
        finally
        {
            _mobStatsBusy = false;
        }

        UpdateMobStatsSummary();
        _bossHistoryDirty = true;
    }

    /// <summary>This PC's kills on a server since the last share, and its current /con level ranges and resist counts. No names.</summary>
    private (MobStatsUpload Body, long Through) BuildMobStatsUpload(string server)
    {
        long since = _mobStatsSharedThrough.GetValueOrDefault(server);
        List<SharedKill> kills = _bossHistory.Fights()
            .Where(f => f.Killed && f.Seconds > 0 && f.Damage > 0 && string.Equals(f.Server, server, StringComparison.OrdinalIgnoreCase))
            .Where(f => !IsPlayerOrPet(f.Boss))
            .Select(f => new SharedKill(f.Boss, Math.Round(f.Seconds, 1), f.Damage, Math.Max(1, f.Players),
                new DateTimeOffset(DateTime.SpecifyKind(f.Start, DateTimeKind.Local)).ToUnixTimeSeconds(), f.Zone))
            .Where(k => k.Start > since)
            .OrderBy(k => k.Start)
            .Take(50_000)
            .ToList();
        // Only mobs the raid killed that are no known player or pet: /con works on players too, and no player names are shared.
        HashSet<string> killed = KilledMobs();
        bool IsMob(string name) => IsShareableMob(name, killed);
        List<SharedLevel> levels = _mobLevels.All().Where(l => !string.IsNullOrEmpty(l.Zone) && IsMob(l.Mob))
            .Select(l => new SharedLevel(l.Mob, l.Zone!, l.Lowest, l.Highest, l.Typed ? (int)l.Traits : null)).Take(20_000).ToList();
        var resists = new List<SharedResist>();
        foreach (string mob in _pipeline.ResistStore.Mobs().Where(IsMob))
        {
            foreach ((int type, ResistCount count) in _pipeline.ResistStore.Report(mob, raid: false).ByType)
            {
                if (count.Landed + count.Resisted > 0)
                {
                    resists.Add(new SharedResist(mob, type, count.Landed, count.Resisted));
                }
            }
        }

        return (new MobStatsUpload(kills, levels, resists.Take(20_000).ToList(), SharedBuys(server), SharedEras(server)), kills.Count > 0 ? kills[^1].Start : since);
    }

    /// <summary>Everyone's pooled stats (the same on every server but for best kills); null before any download.</summary>
    private SharedMobStats? SharedMobs(string? server = null)
    {
        if (!UseSharedMobStats)
        {
            return null;
        }

        return server is not null && _sharedMobs.TryGetValue(server, out SharedMobStats? on) ? on : _sharedMobs.Values.FirstOrDefault();
    }

    private void UpdateMobStatsSummary()
    {
        MobStatsShareSummary = ShareMyMobStats
            ? "Shared once a day: your kills (time, damage, attackers), /con levels by zone and resist counts."
            : "Not sharing mob stats.";
        long updated = SharedMobs()?.Updated ?? 0;
        MobStatsFreshness = updated > 0
            ? "Shared mob stats from " + AgoText(DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(updated).UtcDateTime) + "."
            : string.Empty;
    }


    /// <summary>The Mob Card's resist line from everyone's shared counts, when your own logs have none.</summary>
    internal string? SharedResistLine(string mob)
    {
        IReadOnlyDictionary<int, (int Landed, int Resisted)>? counts = SharedMobs()?.Resists(mob);
        if (counts is null || counts.Count == 0)
        {
            return null;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        string[] parts = SpellResist.Main
            .Where(t => counts.TryGetValue(t, out var c) && c.Landed + c.Resisted > 0)
            .Select(t => $"{SpellResist.Name(t)} {(100.0 * counts[t].Resisted / (counts[t].Landed + counts[t].Resisted)).ToString("0", culture)}%")
            .ToArray();
        return parts.Length == 0 ? null : "Resisted (everyone): " + string.Join(" · ", parts);
    }

    /// <summary>"~0:55 to kill" from the mob's HP and regen and the median DPS of your raid's kills of it, or empty.</summary>
    internal string KillTimeText(string mob, MobRegen regen)
    {
        double[] dps = _bossHistory.Fights().Where(f => f.Killed && f.Seconds > 0 && f.Boss.Equals(mob, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Dps).OrderBy(d => d).ToArray();
        if (dps.Length == 0)
        {
            return string.Empty;
        }

        double median = dps[dps.Length / 2];
        double net = median - regen.RegenPerSecond;
        return net <= 0 ? " · out-heals your usual DPS" : " · ~" + Core.History.BossHistoryStore.FormatDuration(regen.HitPoints / net) + " to kill";
    }

    /// <summary>The fastest kill and best DPS anyone logged on the mob on this server, as "0:48 · 9,840 DPS", or empty.</summary>
    internal string ServerBestText(string mob, string? server)
    {
        ServerBest? best = server is null ? null : SharedMobs(server)?.Best(mob);
        return best is null ? string.Empty
            : $"{Core.History.BossHistoryStore.FormatDuration(best.FastestSeconds)} · {best.BestDps.ToString("N0", CultureInfo.CurrentCulture)} DPS";
    }

    // ───────────── Leveling ─────────────

    /// <summary>Your own leveling rows on a server, plus everyone's when shared leveling is on.</summary>
    private List<LevelingRow> LevelingRowsFor(string server)
    {
        SharedLeveling? shared = UseSharedLeveling ? _sharedLeveling.GetValueOrDefault(server) : null;
        return LevelingRanking.Rows(ScaledStretches(server, _levelingAdjustedZones), "you").Concat(shared?.Rows ?? Array.Empty<LevelingRow>()).ToList();
    }

    /// <summary>Every mob the raid has killed (the names that are surely mobs even without "a" or "the").</summary>
    private HashSet<string> KilledMobs() =>
        new(_bossHistory.Fights().Where(f => f.Killed).Select(f => f.Boss), StringComparer.OrdinalIgnoreCase);

    /// <summary>True for a name that is surely a mob: it starts with "a", "an" or "the", or was killed, and is no player or pet.</summary>
    private bool IsSureMob(string name, HashSet<string> killed) =>
        !IsPlayerOrPet(name)
        && (name.StartsWith("a ", StringComparison.Ordinal) || name.StartsWith("an ", StringComparison.Ordinal)
            || name.StartsWith("the ", StringComparison.Ordinal) || killed.Contains(name));

    /// <summary>True for a name that may be shared: a mob your raid killed that is no known player, pet or character of yours.</summary>
    public bool IsShareableMob(string name, HashSet<string> killed) => killed.Contains(name) && !IsPlayerOrPet(name);

    /// <summary>True for a name that is a player or a pet, not a mob (pets and players are /con'd too).</summary>
    private bool IsPlayerOrPet(string name) =>
        name.Contains('`') || _pipeline.Roster.IsPet(name) || _pipeline.Roster.IsVerifiedPlayer(name)
        || Logs.Any(l => name.Contains(l.CharacterName, StringComparison.OrdinalIgnoreCase));

    /// <summary>"45–52": the levels of mobs seen in a zone, from your /cons and everyone's.</summary>
    private string ZoneMobLevels(string zone) =>
        ZoneMobRange(zone, KilledMobs()) is { } range
            ? $"{range.Lowest.ToString(CultureInfo.CurrentCulture)}–{range.Highest.ToString(CultureInfo.CurrentCulture)}"
            : "—";

    /// <summary>The levels of mobs seen in a zone (your /cons and everyone's), or null when none were seen.</summary>
    private (int Lowest, int Highest)? ZoneMobRange(string zone, HashSet<string> killed)
    {
        var mine = _mobLevels.All().Where(l => l.Zone is not null && l.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase) && IsSureMob(l.Mob, killed)).ToList();
        (int Lowest, int Highest)? shared = SharedMobs()?.ZoneRange(zone);
        int lo = Math.Min(mine.Count > 0 ? mine.Min(l => l.Lowest) : int.MaxValue, shared?.Lowest ?? int.MaxValue);
        int hi = Math.Max(mine.Count > 0 ? mine.Max(l => l.Highest) : 0, shared?.Highest ?? 0);
        return lo == int.MaxValue || hi == 0 ? null : (lo, hi);
    }

    private string? _levelingTopZone; // the best zone listed, for the estimate while nobody is logged in
    private DateTime _nextLevelingEta;

    /// <summary>While the Leveling tab shows, its estimate follows the zone you are in.</summary>
    private void RefreshLevelingEta(DateTime nowUtc)
    {
        if (nowUtc < _nextLevelingEta || SelectedMainTab != ProgressTab || SelectedProgressTab != LevelingProgressTab || SelectedLevelingServer is not { } server)
        {
            return;
        }

        _nextLevelingEta = nowUtc + TableRefreshEvery;
        LevelingEtaText = LevelingEta(server, LevelingMode_, nowUtc);
    }

    /// <summary>
    /// Time to the next level (or AA) of the lowest of your characters logged in on the server, in the zone it is in: at its rate there
    /// this session, else at your past rate there, else at your usual rate. With nobody logged in, see <see cref="LevelingEtaAway"/>.
    /// </summary>
    private string LevelingEta(string server, LevelingMode mode, DateTime nowUtc)
    {
        (string Name, int Level) who = _pipeline.Activity.InGameOn(server, nowUtc).Where(c => !IsRetired(c, server))
            .Select(c => (Name: c, Level: _pipeline.Roster.GetLevel(c, server))).Where(c => c.Level > 0)
            .OrderBy(c => c.Level).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (who.Level <= 0 || _pipeline.Experience.ZoneOf(who.Name, server) is not { Length: > 0 } zone)
        {
            return LevelingEtaAway(server, mode, _levelingTopZone);
        }

        string name = Logs.FirstOrDefault(l => l.CharacterName.Equals(who.Name, StringComparison.OrdinalIgnoreCase))?.CharacterName ?? who.Name;
        bool aa = mode == LevelingMode.Aa;
        int bandEnd = LevelingRanking.BandOf(who.Level) + LevelingRanking.BandSize - 1;
        ExperienceRow? row = _pipeline.Experience.Rows(nowUtc, (n, s) => _pipeline.Roster.GetLevel(n, s))
            .FirstOrDefault(r => r.Character.Equals(name, StringComparison.OrdinalIgnoreCase) && r.Server.Equals(server, StringComparison.OrdinalIgnoreCase));
        double rate = row is { HasRate: true } ? aa ? row.AaPerHour : row.XpPerHour : 0;
        string where = $"in {zone} at your current rate";
        bool live = rate > 0;
        if (!live)
        {
            (rate, bool there) = PastLevelingRate(server, mode, LevelingRanking.BandOf(who.Level), zone);
            where = there ? $"in {zone} at your past rate there" : "at your usual rate";
        }

        if (rate <= 0)
        {
            return string.Empty;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        if (aa)
        {
            TimeSpan next = live && row?.NextAaIn is { } left ? left : TimeSpan.FromHours(1 / rate);
            return $"{name}: next AA in ~{FormatSpan(next)} {where} ({rate.ToString("0.0", culture)} AA/hour).";
        }

        // How far into the level isn't always known (after the Priest of Discord): then it is at most the whole level.
        double toLevel = Math.Max(0, 100 - (row?.ProgressPercent ?? 0));
        double toBand = toLevel + (100.0 * Math.Max(0, bandEnd - who.Level));
        string about = row?.ProgressPercent is null ? "up to ~" : "~";
        return $"{name}: next level in {about}{FormatSpan(TimeSpan.FromHours(toLevel / rate))} · end of band in {about}{FormatSpan(TimeSpan.FromHours(toBand / rate))} " +
               $"{where} ({rate.ToString("0.0", culture)}%/hour).";
    }

    /// <summary>Your own rate on a server in a band: in <paramref name="zone"/> when you have a quarter hour there, else over all your zones.</summary>
    private (double Rate, bool InZone) PastLevelingRate(string server, LevelingMode mode, int band, string? zone)
    {
        var mine = LevelingRanking.Rows(ScaledStretches(server), "you")
            .Where(r => r.Band == band && r.AaOnly == (mode == LevelingMode.Aa) && r.Seconds > 0).ToList();
        var inZone = mine.Where(r => zone is not null && r.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase)).ToList();
        bool useZone = inZone.Sum(r => r.Seconds) >= 900;
        var used = useZone ? inZone : mine;
        double hours = used.Sum(r => r.Seconds) / 3600;
        return (hours <= 0 ? 0 : used.Sum(r => mode == LevelingMode.Aa ? r.Aa : r.Xp) / hours, useZone);
    }

    /// <summary>With nobody logged in: time to the next level and to the end of the band (or to the next AA) at the best zone's rate.</summary>
    private string LevelingEtaAway(string server, LevelingMode mode, string? zone)
    {
        (double rate, bool useZone) = PastLevelingRate(server, mode, LevelingRanking.BandOf(LevelingLevel), zone);
        if (rate <= 0)
        {
            return string.Empty;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        string where = useZone ? $"your {zone} rate" : "your usual rate";
        if (mode == LevelingMode.Aa)
        {
            return $"Next AA in ~{FormatSpan(TimeSpan.FromHours(1 / rate))} at {where} ({rate.ToString("0.0", culture)} AA/hour).";
        }

        // How far into the level the character on this server you played last is (0 when not known).
        string? character = Logs.Where(l => !l.IsRetired && string.Equals(l.ServerName, server, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(l => _pipeline.Activity.LastLineOn(l.CharacterName, l.ServerName))
            .Select(l => l.CharacterName).FirstOrDefault();
        double progress = _pipeline.Experience.Rows(DateTime.UtcNow, (n, s) => _pipeline.Roster.GetLevel(n, s))
            .FirstOrDefault(r => r.Character.Equals(character, StringComparison.OrdinalIgnoreCase) && r.Server.Equals(server, StringComparison.OrdinalIgnoreCase))?.ProgressPercent ?? 0;
        double toLevel = Math.Max(0, 100 - progress);
        int bandEnd = LevelingRanking.BandOf(LevelingLevel) + LevelingRanking.BandSize - 1;
        double toBand = toLevel + (100.0 * Math.Max(0, bandEnd - LevelingLevel));
        return $"Next level in ~{FormatSpan(TimeSpan.FromHours(toLevel / rate))} · end of band in ~{FormatSpan(TimeSpan.FromHours(toBand / rate))} " +
               $"at {where} ({rate.ToString("0.0", culture)}%/hour).";
    }

    /// <summary>The mobs seen in a zone and their level ranges, from your /cons and everyone's.</summary>
    private Dictionary<string, (int Lo, int Hi)> ZoneMobs(string zone, HashSet<string> killed)
    {
        var levels = new Dictionary<string, (int Lo, int Hi)>(StringComparer.OrdinalIgnoreCase);
        void Add(string mob, int lo, int hi) =>
            levels[mob] = levels.TryGetValue(mob, out var had) ? (Math.Min(had.Lo, lo), Math.Max(had.Hi, hi)) : (lo, hi);
        foreach (MobLevels l in _mobLevels.All().Where(l => l.Zone is not null && l.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase) && IsSureMob(l.Mob, killed)))
        {
            Add(l.Mob, l.Lowest, l.Highest);
        }

        foreach (SharedLevel l in SharedMobs()?.Levels.Where(l => l.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase) && !IsPlayerOrPet(l.Mob)) ?? Enumerable.Empty<SharedLevel>())
        {
            Add(l.Mob, l.Lowest, l.Highest);
        }

        return levels;
    }

    /// <summary>
    /// The median hit points of a zone's mobs in the level band (each mob once, from everyone's kills); the zone's other mobs when none
    /// in the band has known hit points. "—" when none is known.
    /// </summary>
    private string ZoneMedianHp(string zone, int bandLow, int bandHigh, HashSet<string> killed)
    {
        return MedianHpText(ZoneMobs(zone, killed)
            .Select(p => (RegenFor(p.Key, zone)?.HitPoints ?? 0, p.Value.Hi >= bandLow && p.Value.Lo <= bandHigh)));
    }

    /// <summary>The median of the mobs' known hit points in the band (or of them all when none in the band is known), or "—".</summary>
    public static string MedianHpText(IEnumerable<(long Hp, bool InBand)> mobs)
    {
        var known = mobs.Where(m => m.Hp > 0).ToList();
        List<long> hp = known.Where(m => m.InBand).Select(m => m.Hp).ToList();
        if (hp.Count == 0)
        {
            hp = known.Select(m => m.Hp).ToList();
        }

        if (hp.Count == 0)
        {
            return "—";
        }

        hp.Sort();
        long median = hp.Count % 2 == 1 ? hp[hp.Count / 2] : (hp[hp.Count / 2 - 1] + hp[hp.Count / 2]) / 2;
        return HpText(median);
    }

    private static string HpText(long? hp) => hp is > 0 ? hp.Value.ToString("N0", CultureInfo.CurrentCulture) : "—";

    /// <summary>How many mobs the best mobs table shows.</summary>
    public const int BestMobCount = 20;

    /// <summary>
    /// The selected zone's mobs, least hit points for the experience first: from your kills in that zone near your level, as in a full
    /// group. Then those whose hit points are not known by experience, then the rest, closest to your level first.
    /// </summary>
    private void ShowBestMobs()
    {
        LevelingBestMobs.Clear();
        if (SelectedLevelingZone is not { } zoneRow || SelectedLevelingServer is not { } server)
        {
            LevelingBestMobsTitle = string.Empty;
            return;
        }

        string zone = zoneRow.Zone;
        Dictionary<string, (int Lo, int Hi)> levels = ZoneMobs(zone, KilledMobs());

        // What your characters on this server got per kill in this zone at these levels, as in a full group.
        int band = LevelingRanking.BandOf(LevelingLevel);
        int middle = band + (LevelingRanking.BandSize / 2);
        var kills = new Dictionary<string, List<MobZoneExperienceRow>>(StringComparer.OrdinalIgnoreCase);
        foreach (WatchedLogConfig log in Logs.Where(l => string.Equals(l.ServerName, server, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (MobZoneExperienceRow row in _pipeline.MobExperience.ZoneRows(log.CharacterName, log.ServerName)
                         .Where(r => LevelingRanking.BandOf(r.Level) == band && levels.ContainsKey(r.Mob) && Core.Maps.ZoneVersions.CanBe(r.Zone, zone)))
            {
                if (!kills.TryGetValue(row.Mob, out List<MobZoneExperienceRow>? rows))
                {
                    kills[row.Mob] = rows = new List<MobZoneExperienceRow>();
                }

                rows.Add(row);
            }
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        foreach (var row in levels
                     .Select(p =>
                     {
                         List<MobZoneExperienceRow>? rows = kills.GetValueOrDefault(p.Key);
                         double? xp = rows is null ? null : MobZoneExperienceRow.Median(rows);
                         long? hp = RegenFor(p.Key, zone)?.HitPoints;
                         return (Mob: p.Key, p.Value.Lo, p.Value.Hi, Xp: xp, Hp: hp, PerPercent: xp > 0 && hp > 0 ? hp.Value / xp.Value : (double?)null,
                             Kills: rows?.Sum(r => r.Kills) ?? 0);
                     })
                     .OrderBy(m => m.PerPercent ?? double.MaxValue)
                     .ThenByDescending(m => m.Xp ?? -1)
                     .ThenBy(m => Math.Abs(((m.Lo + m.Hi) / 2) - middle))
                     .Take(BestMobCount))
        {
            LevelingBestMobs.Add(new BestMobView(row.Mob, row.Lo == row.Hi ? row.Lo.ToString(culture) : $"{row.Lo.ToString(culture)}–{row.Hi.ToString(culture)}",
                row.Xp is { } xp ? xp.ToString("0.00", culture) + "%" : "—", row.Kills, HpText(row.Hp),
                HpText(row.PerPercent is { } per ? (long)Math.Round(per) : null)));
        }

        LevelingBestMobsTitle = LevelingBestMobs.Count == 0
            ? $"No mobs seen in {zone} yet (/con them to learn their levels)."
            : $"Best mobs in {zone} at levels {LevelingRanking.BandText(band)}";
    }

    /// <summary>The Experience tab's zone median: everyone's XP per hour in the character's zone and level band, or "—".</summary>
    private string ZoneMedianFor(ExperienceRow row)
    {
        WatchedLogConfig? log = LogNamed(row.Character, row.Server);
        if (log is null || row.Level <= 0 || _pipeline.Zones.Get(log.CharacterName, log.ServerName)?.Zone is not { } zone)
        {
            return "—";
        }

        ZoneRank? rank = LevelingRanking.Rank(LevelingRowsFor(log.ServerName.ToLowerInvariant()), LevelingRanking.BandOf(row.Level), LevelingMode.Exp)
            .FirstOrDefault(r => r.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase));
        return rank is null ? "—" : rank.XpPerHour.ToString("0.0", CultureInfo.CurrentCulture) + "%";
    }

    // ───────────── level history and following the played character ─────────────

    /// <summary>The levels a character reached, from its log.</summary>
    private IReadOnlyList<LevelEvent> LevelHistoryFor(string character, string server)
    {
        WatchedLogConfig? log = Logs.FirstOrDefault(l => l.CharacterName.Equals(character, StringComparison.OrdinalIgnoreCase)
                                                         && string.Equals(l.ServerName, server, StringComparison.OrdinalIgnoreCase));
        return log is null ? Array.Empty<LevelEvent>() : _leveling.Levels(log.FilePath);
    }

    /// <summary>
    /// When a character logs in, the top bar's Server box switches to its server (the tabs' boxes follow it) and the Leveling tab takes the
    /// lowest level among your characters in the game. Anything picked by hand stays, and nothing changes between logins: not in combat,
    /// not when boxed characters take turns, not when one levels up.
    /// </summary>
    private void FollowLogins()
    {
        (long count, (string Character, string Server)? last) = _pipeline.Activity.Logins;
        if (count == _loginsFollowed || last is not { } login)
        {
            return;
        }

        _loginsFollowed = count;
        if (!_toolsServerPickedByUser
            && ToolsServers.FirstOrDefault(s => s.Equals(login.Server, StringComparison.OrdinalIgnoreCase)) is { } tools && tools != SelectedToolsServer)
        {
            _settingToolsServer = true;
            try
            {
                SelectedToolsServer = tools;
            }
            finally
            {
                _settingToolsServer = false;
            }

            ApplyServerFilter();
        }

        FollowTopServer();
        if (SelectedLevelingServer is { } shown && shown.Equals(login.Server, StringComparison.OrdinalIgnoreCase))
        {
            SetLevelFor(shown);
        }
    }

    /// <summary>The server of the character that logged in last; before any login, of the one played last.</summary>
    private string? LastLoginServer() => _pipeline.Activity.Logins.Last?.Server ?? LastPlayedLog()?.ServerName;
}
