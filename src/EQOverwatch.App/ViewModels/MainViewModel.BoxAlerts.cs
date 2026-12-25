using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.App.Services;
using EQOverwatch.Core.Drops;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Resists;
using EQOverwatch.Core.Spells;

namespace EQOverwatch.App.ViewModels;

/// <summary>What the mob card shows for a mob you /con: a heading and the lines the app has something for.</summary>
public sealed record MobCardInfo(string Mob, string Heading, IReadOnlyList<string> Lines, IReadOnlyList<MobCardSpell>? Spells = null,
    IReadOnlyList<MobCardTag>? Tags = null)
{
    /// <summary>What kind of mob it is (empty for a normal one).</summary>
    public IReadOnlyList<MobCardTag> TagRows => Tags ?? Array.Empty<MobCardTag>();

    /// <summary>A raid boss's spells (empty for other mobs).</summary>
    public IReadOnlyList<MobCardSpell> SpellRows => Spells ?? Array.Empty<MobCardSpell>();
}

/// <summary>A mob's type next to its name on the mob card, with its background color.</summary>
public sealed record MobCardTag(string Text, string Color)
{
    public static readonly MobCardTag Weak = new("Weak", "#FF4B5563");
    public static readonly MobCardTag Rare = new("Rare", "#FF1D6FD1");
    public static readonly MobCardTag RaidMob = new("Raid Mob", "#FFB45309");
    public static readonly MobCardTag RaidBoss = new("Raid Boss", "#FFB91C1C");

    /// <summary>One list per combination, so an unchanged type is the same object.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(bool Boss, MobTraits Traits), IReadOnlyList<MobCardTag>> Lists = new();

    /// <summary>A mob's labels: raid boss, else raid mob, else weak; rare is added to any of them. Empty for a normal mob.</summary>
    public static IReadOnlyList<MobCardTag> For(bool raidBoss, MobTraits traits) => Lists.GetOrAdd((raidBoss, traits), static key =>
    {
        var tags = new List<MobCardTag>();
        if (key.Boss)
        {
            tags.Add(RaidBoss);
        }
        else if (key.Traits.HasFlag(MobTraits.Raid))
        {
            tags.Add(RaidMob);
        }
        else if (key.Traits.HasFlag(MobTraits.Weak))
        {
            tags.Add(Weak);
        }

        if (key.Traits.HasFlag(MobTraits.Rare))
        {
            tags.Add(Rare);
        }

        return tags;
    });

    /// <summary>Raid Boss, Raid Mob, Rare, Weak, then none; a rare one comes first within its kind.</summary>
    public static int Order(IReadOnlyList<MobCardTag> tags) =>
        (tags.Contains(RaidBoss) ? 0 : tags.Contains(RaidMob) ? 2 : tags.Contains(Weak) ? 6 : tags.Count > 0 ? 4 : 8) + (tags.Contains(Rare) ? 0 : 1);
}

/// <summary>
/// One row of a raid boss's spells on the mob card: the spell, its resist type and adjustment (from the spell file), the shortest time
/// between two casts and how many casts were seen. <see cref="IsHard"/> marks an adjustment of −100 or lower (very hard to resist).
/// </summary>
public sealed record MobCardSpell(string Spell, string Resist, string Adjust, bool IsHard, string MinGap, string Seen);

// Alerts for your boxes (a mob attacking a character that is not a tank, a character that can't reach its target) and the mob card shown
// when you /con a mob.
public partial class MainViewModel
{
    /// <summary>The source of the box alerts' banners and speech in the trigger engine.</summary>
    public static readonly Guid BoxAlertSourceId = new("7d1f0a3c-5b2e-4c86-9e4a-0b6f3d8c2a71");

    private const string BoxAlertSourceName = "Box alerts";

    /// <summary>The same character's aggro alert is not repeated sooner than this.</summary>
    public static readonly TimeSpan AggroQuiet = TimeSpan.FromSeconds(15);

    /// <summary>The same character's range alert is not repeated sooner than this.</summary>
    public static readonly TimeSpan RangeQuiet = TimeSpan.FromSeconds(20);

    private const double AggroBannerSeconds = 6;

    private readonly object _boxAlertGate = new();
    private readonly Dictionary<string, DateTime> _lastBoxAlert = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyDictionary<string, IReadOnlyList<(string Server, bool Tank)>> _ownCharacters =
        new Dictionary<string, IReadOnlyList<(string, bool)>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The clock the box alerts use (replaceable in tests).</summary>
    public Func<DateTime> BoxAlertClock { get; set; } = () => DateTime.UtcNow;

    /// <summary>Speak and show "X is being attacked by Y" when a mob attacks one of your characters that is not a tank.</summary>
    [ObservableProperty]
    private bool _aggroAlert = true;

    /// <summary>Speak "X out of range" or "X can't see the target" when one of your characters can't reach its target in a fight.</summary>
    [ObservableProperty]
    private bool _rangeAlert = true;

    /// <summary>The mob card overlay: shows what the app knows about a mob when you /con it.</summary>
    [ObservableProperty]
    private bool _isMobCardOverlayVisible = true;

    /// <summary>Raised (on the tailing thread) with the card for a mob one of your characters just /con'd.</summary>
    public event Action<MobCardInfo>? MobCardReady;

    partial void OnAggroAlertChanged(bool value) => SaveUnlessRestoring();

    partial void OnRangeAlertChanged(bool value) => SaveUnlessRestoring();

    partial void OnIsMobCardOverlayVisibleChanged(bool value) => OnOverlayVisibilityChanged(OverlayKind.MobCard, value);

    /// <summary>The Norrath clock overlay (in-game time and day or night).</summary>
    [ObservableProperty]
    private bool _isClockOverlayVisible;

    partial void OnIsClockOverlayVisibleChanged(bool value) => OnOverlayVisibilityChanged(OverlayKind.Clock, value);

    private void SaveUnlessRestoring()
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    private void InitializeBoxAlerts()
    {
        _pipeline.LiveDps.PlayerAttacked += OnPlayerAttacked;
        _pipeline.LiveDps.TargetOutOfReach += OnTargetOutOfReach;
        _pipeline.LiveDps.MobConsidered += OnMobConsidered;
        RefreshOwnCharacters();
    }

    /// <summary>The estimate shown on the DPS overlay for a fight in progress, or null (too few recorded kills).</summary>
    public FightEstimate? FightProgressFor(EncounterSnapshot encounter) =>
        FightProgress.Estimate(FightsInZone(encounter.TargetName, encounter.Zone), encounter.TargetName, server: null, encounter.TotalDamage, encounter.DurationSeconds);

    /// <summary>Your recorded fights of the mob in the zone (kills with no zone count when the mob has no fights known to be there).</summary>
    private IReadOnlyList<BossFight> FightsInZone(string mob, string? zone)
    {
        List<BossFight> fights = _bossHistory.Fights().Where(f => f.Boss.Equals(mob, StringComparison.OrdinalIgnoreCase)).ToList();
        if (string.IsNullOrWhiteSpace(zone))
        {
            return fights;
        }

        List<BossFight> here = fights.Where(f => f.Zone is not null && f.Zone.Equals(zone, StringComparison.OrdinalIgnoreCase)).ToList();
        return here.Count > 0 ? here : fights.Where(f => f.Zone is null).ToList();
    }

    private readonly object _regenGate = new();
    private readonly Dictionary<string, MobRegen?> _regenCache = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<string, BossFight>? _regenFights;
    private bool _regenHooked;

    /// <summary>
    /// The mob's estimated regen and hit points in <paramref name="zone"/>, from its recorded kills there on every server (a mob is the
    /// same on every server, but one name can be different mobs in different zones), then everyone's shared kills there. With no zone, the
    /// zone most of your kills of it were in. Kept until a fight is recorded, since the DPS overlay asks several times a second.
    /// </summary>
    public MobRegen? RegenFor(string mob, string? zone = null)
    {
        if (string.IsNullOrWhiteSpace(mob) || mob == DpsOverlayViewModel.IdleTitle)
        {
            return null;
        }

        string name = mob.Trim();
        lock (_regenGate)
        {
            if (!_regenHooked)
            {
                _regenHooked = true;
                _bossHistory.Changed += () =>
                {
                    lock (_regenGate)
                    {
                        _regenFights = null;
                        _regenCache.Clear();
                    }
                };
            }

            _regenFights ??= _bossHistory.Fights().ToLookup(f => f.Boss.Trim(), StringComparer.OrdinalIgnoreCase);
            BossFight[] kills = _regenFights[name].ToArray();
            string? where = string.IsNullOrWhiteSpace(zone) ? MainZone(kills) : zone.Trim();
            string key = name + "|" + where;
            if (!_regenCache.TryGetValue(key, out MobRegen? regen))
            {
                regen = MobRegenEstimator.EstimateInZone(kills, name, where) ?? PooledRegen(name, where, kills); // your own kills first
                _regenCache[key] = regen;
            }

            return regen;
        }
    }

    /// <summary>The zone most kills of a mob were in, or null when none has a zone.</summary>
    private static string? MainZone(IEnumerable<BossFight> kills) =>
        kills.Where(f => f.Zone is not null).GroupBy(f => f.Zone!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    /// <summary>
    /// Everyone's pooled estimate for the mob in the zone. Kills shared without a zone (older versions) are used only when the mob is
    /// known in just that one zone, so a name used by two different mobs does not mix them.
    /// </summary>
    private MobRegen? PooledRegen(string mob, string? zone, IReadOnlyList<BossFight> ownKills)
    {
        if (SharedMobs() is not { } shared)
        {
            return null;
        }

        if (zone is not null && shared.Regen(mob, zone) is { } here)
        {
            return here;
        }

        var zones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BossFight f in ownKills.Where(f => f.Zone is not null))
        {
            zones.Add(f.Zone!);
        }

        foreach (string z in shared.ZonesOf(mob))
        {
            zones.Add(z);
        }

        if (zone is not null)
        {
            zones.Add(zone);
        }

        return zones.Count <= 1 ? shared.Regen(mob, null) : null;
    }

    /// <summary>Forgets the worked-out regen (after shared mob stats arrive).</summary>
    private void ClearRegenCache()
    {
        lock (_regenGate)
        {
            _regenCache.Clear();
        }
    }

    /// <summary>The fight with its mob's estimated regen and hit points attached, for the Discord picture.</summary>
    private EncounterSnapshot WithRegen(EncounterSnapshot encounter) =>
        RegenFor(encounter.TargetName, encounter.Zone) is { } regen
            ? encounter with { RegenText = regen.Describe(), Timeline = encounter.Timeline?.WithBossHp(regen.HitPoints, regen.RegenPerSecond) }
            : encounter;

    /// <summary>Your characters (the watched logs) with each server they are on and whether they tank there, kept for the tailing thread.</summary>
    private void RefreshOwnCharacters()
    {
        _ownCharacters = Logs.GroupBy(l => l.CharacterName, StringComparer.OrdinalIgnoreCase).ToDictionary(
            g => g.Key, g => (IReadOnlyList<(string, bool)>)g.Select(l => (l.ServerName, l.IsTank)).ToList(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>One of your characters on a server (names repeat across servers; an unknown server takes the first).</summary>
    private (string Server, bool Tank)? OwnOn(string character, string? server)
    {
        if (!_ownCharacters.TryGetValue(character, out IReadOnlyList<(string Server, bool Tank)>? own))
        {
            return null;
        }

        foreach ((string Server, bool Tank) one in own)
        {
            if (string.IsNullOrEmpty(server) || one.Server.Length == 0 || one.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
            {
                return one;
            }
        }

        return null;
    }

    /// <summary>True when this alert for this character went off less than <paramref name="quiet"/> ago; otherwise notes it as going off now.</summary>
    private bool RecentlyAlerted(string key, DateTime now, TimeSpan quiet)
    {
        lock (_boxAlertGate)
        {
            if (_lastBoxAlert.TryGetValue(key, out DateTime last) && now - last < quiet && now >= last)
            {
                return true;
            }

            _lastBoxAlert[key] = now;
            return false;
        }
    }

    private void OnPlayerAttacked(string player, string mob, string server)
    {
        if (!AggroAlert || OwnOn(player, server) is not { Tank: false })
        {
            return;
        }

        DateTime now = BoxAlertClock();
        if (RecentlyAlerted("aggro|" + player, now, AggroQuiet))
        {
            return;
        }

        string text = $"{player} is being attacked by {mob}";
        _pipeline.Triggers.StartAlert(BoxAlertSourceId, BoxAlertSourceName, player, text, AggroBannerSeconds, now);
        _pipeline.Triggers.PublishAudio(BoxAlertSourceId, BoxAlertSourceName, player, text, now);
    }

    private void OnTargetOutOfReach(string character, bool unseen)
    {
        if (!RangeAlert || !_ownCharacters.ContainsKey(character))
        {
            return;
        }

        DateTime now = BoxAlertClock();
        if (RecentlyAlerted("range|" + character, now, RangeQuiet))
        {
            return;
        }

        _pipeline.Triggers.PublishAudio(
            BoxAlertSourceId, BoxAlertSourceName, character, unseen ? $"{character} can't see the target" : $"{character} out of range", now);
    }

    private void OnMobConsidered(EQOverwatch.Core.Services.MobConsideration con)
    {
        if (!IsMobCardOverlayVisible || MobCardReady is null)
        {
            return;
        }

        // The zone and server of the log the con came from: one character name can play on several servers.
        if (BuildMobCard(con.Mob, con.Level, con.Server, con.Zone) is { } card)
        {
            MobCardReady(card);
        }
    }

    /// <summary>
    /// The mob's type: a raid boss only when an achievement or the service's list says so (a tick alone doesn't count), else a raid mob
    /// or weak by your last /consider in the zone, else by what most players' /cons there said; rare is added to any of them. Empty for a
    /// normal mob.
    /// </summary>
    public IReadOnlyList<MobCardTag> MobTags(string mob, string? zone = null)
    {
        (MobTraits Traits, bool Typed) own = _mobLevels.TypeOf(mob, zone) ?? default;
        MobTraits traits = own.Typed ? own.Traits : own.Traits | (SharedMobs()?.TypeOf(mob, zone) ?? MobTraits.None);
        return MobCardTag.For(AlwaysRaidBoss(mob, zone), traits);
    }

    /// <summary>"HP ~1.2M · Regen ~45/s", or "HP ~1.2M" when the regen is not known.</summary>
    public static string MobCardHpLine(long hitPoints, MobRegen? regen = null) =>
        $"HP ~{MobRegen.Compact(hitPoints)}" + (regen is { RegenKnown: true } ? $" · Regen {regen.RegenText}" : string.Empty);

    /// <summary>
    /// The mob card for <paramref name="mob"/>: your kills of it, its HP and regen, its biggest hit, the server first on <paramref name="server"/>,
    /// the resist rates, its drops on <paramref name="server"/>, a raid boss's spells and the mob's type. Null when the app has none of these for the mob. The level range seen is the one for
    /// <paramref name="zone"/> (the zone the character is in), since one mob name can have other levels in other zones.
    /// </summary>
    public MobCardInfo? BuildMobCard(string mob, int level, string? server, string? zone = null)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        var lines = new List<string>();

        // A mob is the same on every server, so kills, HP and regen count your kills of it everywhere (in this zone: one name can be
        // different mobs in different zones). Drops follow the server's loot rules, and the server first is the server's own.
        int kills = FightsInZone(mob, zone).Count(f => f.Killed);
        if (kills > 0)
        {
            lines.Add($"{kills.ToString("N0", culture)} kill{(kills == 1 ? string.Empty : "s")}");
        }

        if (RegenFor(mob, zone) is { } regen)
        {
            lines.Add(MobCardHpLine(regen.HitPoints, regen));
        }
        else if (FightProgress.Usual(FightsInZone(mob, zone), mob, server: null) is { } usual)
        {
            lines.Add(MobCardHpLine((long)Math.Round(usual.Damage))); // the damage a usual kill takes, as on the DPS overlay
        }

        if (_pipeline.MobHits.MaxHit(mob) is > 0 and int maxHit)
        {
            lines.Add($"Max hit: {maxHit.ToString("N0", culture)}");
        }

        if (ServerFirstLine(mob, server) is { } first)
        {
            lines.Add(first);
        }

        MobResistReport report = _pipeline.ResistStore.Report(mob, raid: true);
        string[] resists = SpellResist.Main
            .Where(t => report.ByType.TryGetValue(t, out ResistCount c) && c.Total > 0)
            .Select(t => $"{SpellResist.Name(t)} {report.ByType[t].Percent.ToString("0", culture)}%")
            .ToArray();
        if (resists.Length > 0)
        {
            lines.Add("Resisted: " + string.Join(" · ", resists));
        }
        else if (SharedResistLine(mob) is { } everyone)
        {
            lines.Add(everyone);
        }

        if (!string.IsNullOrEmpty(server)
            && CachedDropTable(server)
                .Where(r => r.Mob.Equals(mob, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Kills)
                .FirstOrDefault() is { } drops)
        {
            string[] top = drops.Items
                .Where(i => i.Drops > 0 || i.NormalRate is not null)
                .OrderByDescending(i => i.Drops).ThenByDescending(i => i.NormalRate ?? 0)
                .Take(3)
                .Select(i => i.Drops > 0
                    ? $"{i.Item} {i.Drops.ToString(culture)} in {drops.Kills.ToString(culture)} kill{(drops.Kills == 1 ? string.Empty : "s")}"
                    : $"{i.Item} {(100 * i.NormalRate!.Value).ToString("0.0", culture)}% on normal servers")
                .ToArray();
            if (top.Length > 0)
            {
                lines.Add("Drops: " + string.Join(" · ", top));
            }
        }

        IReadOnlyList<MobCardSpell> spells = IsRaidBoss(mob) || RaidRules.Any(r => r.MobText.Trim().Equals(mob.Trim(), StringComparison.OrdinalIgnoreCase))
            ? BossSpellRows(mob, culture) : Array.Empty<MobCardSpell>();
        IReadOnlyList<MobCardTag> tags = MobTags(mob, zone);
        if (lines.Count == 0 && spells.Count == 0 && tags.Count == 0)
        {
            return null;
        }

        string heading = $"{mob} · level {level.ToString(culture)}";
        if ((_mobLevels.Find(mob, zone) ?? SharedMobs(server)?.LevelRange(mob, zone)) is { } seen && seen.Lowest != seen.Highest)
        {
            heading += $" (seen {seen.Lowest.ToString(culture)}–{seen.Highest.ToString(culture)})";
        }

        return new MobCardInfo(mob, heading, lines, spells, tags);
    }

    /// <summary>How many spells a raid boss's mob card lists.</summary>
    public const int MobCardSpellLimit = 6;

    /// <summary>
    /// A raid boss's spells for its mob card: the ones it cast in the fights the app has (most-cast first), then its raid trigger spells
    /// not seen yet, at most <see cref="MobCardSpellLimit"/>.
    /// </summary>
    public IReadOnlyList<MobCardSpell> BossSpellRows(string mob, CultureInfo culture)
    {
        IReadOnlyList<BossSpellSeen> seen = BossSpellSummary.For(
            _pipeline.LiveDps.Snapshot.All.Concat(_pipeline.HistoricalDps.Snapshot.All), mob);
        var rows = new List<(string Spell, BossSpellSeen? Seen)>(seen.Select(s => (s.Spell, (BossSpellSeen?)s)));
        foreach (RaidTimerRuleViewModel rule in RaidRules.Where(r => r.MobText.Trim().Equals(mob.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            string spell = rule.SpellName.Trim();
            if (spell.Length > 0 && !rows.Any(r => r.Spell.Equals(spell, StringComparison.OrdinalIgnoreCase)))
            {
                rows.Add((spell, null));
            }
        }

        SpellDatabase database = _pipeline.Spells.Database;
        return rows.Take(MobCardSpellLimit).Select(r =>
        {
            SpellDefinition? definition = database.FindDefinitionByName(r.Spell);
            string resist = definition is null ? "—" : !definition.IsDetrimental ? "Beneficial" : SpellResist.Name(definition.ResistType);
            bool shows = definition is { IsDetrimental: true };
            string adjust = shows ? definition!.ResistAdjust.ToString("0;−0;0", culture) : "—";
            string gap = r.Seen?.MinGapSeconds is int seconds ? TimeSpan.FromSeconds(seconds).ToString(@"m\:ss", culture) : "—";
            string count = r.Seen is { } s ? $"{s.Casts.ToString("N0", culture)} cast{(s.Casts == 1 ? string.Empty : "s")}" : "trigger";
            return new MobCardSpell(r.Spell, resist, adjust, shows && definition!.ResistAdjust <= -100, gap, count);
        }).ToList();
    }
}
