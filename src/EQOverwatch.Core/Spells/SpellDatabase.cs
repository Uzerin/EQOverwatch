using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.Spells;

/// <summary>
/// One spell, song or damage-over-time that has a real duration. Instant and permanent spells are never loaded here
/// (see <see cref="SpellDefinition"/> for the list that keeps them).
/// </summary>
/// <param name="CastOnYou">Message shown when the spell lands on you (exact log text).</param>
/// <param name="CastOnOther">Message appended to a target's name when the spell lands on someone else (e.g. " looks faster.").</param>
/// <param name="SpellFades">Message shown when the spell wears off.</param>
/// <param name="CastTimeMs">Cast time in milliseconds.</param>
/// <param name="BaseDurationSeconds">Duration at the database's caster level: ticks x 6, with no focus or AA extensions.</param>
/// <param name="Category">Overlay the spell's timer belongs to: Songs for bard songs, Debuffs for detrimental spells, otherwise Buffs.</param>
/// <param name="IgnoresFocus">True when the spell file says focus effects don't work on it (Lesson of the Devoted, Divine Aura, many AAs).</param>
public sealed record SpellInfo(
    int SpellId,
    string Name,
    string CastOnYou,
    string CastOnOther,
    string SpellFades,
    int CastTimeMs,
    int DurationFormula,
    int MaxDurationTicks,
    int BaseDurationSeconds,
    TimerOverlayCategory Category = TimerOverlayCategory.Buffs,
    IReadOnlyList<int>? ClassLevels = null,
    IReadOnlyList<int>? EffectIds = null,
    SpellCounters? Counters = null,
    int SpellGroup = 0,
    int SpellLine = 0,
    bool IgnoresFocus = false)
{
    /// <summary><see cref="CastOnOther"/> without surrounding whitespace: the text a log line ends with.</summary>
    public string CastOnOtherSuffix => CastOnOther.Trim();

    /// <summary>"3 disease", "3 disease, 2 poison", or empty when the spell has no counters.</summary>
    public string CountersText => Counters?.Label ?? string.Empty;
}

/// <summary>
/// The counters a detrimental spell puts on its target, from its effects in the spell file: effect 35 disease, 36 poison,
/// 116 curse and 369 corruption (a cure removes them with negative values; only positive ones are counted here).
/// </summary>
public sealed record SpellCounters(int Disease, int Poison, int Curse, int Corruption)
{
    public const int DiseaseEffect = 35;
    public const int PoisonEffect = 36;
    public const int CurseEffect = 116;
    public const int CorruptionEffect = 369;

    /// <summary>"3 disease, 2 poison" (in that order: disease, poison, curse, corruption).</summary>
    public string Label
    {
        get
        {
            var parts = new List<string>(4);
            Add(Disease, "disease");
            Add(Poison, "poison");
            Add(Curse, "curse");
            Add(Corruption, "corruption");
            return string.Join(", ", parts);

            void Add(int count, string kind)
            {
                if (count > 0)
                {
                    parts.Add($"{count} {kind}");
                }
            }
        }
    }

    /// <summary>The counters in a spell's effects, or null when it has none.</summary>
    public static SpellCounters? From(IEnumerable<SpellEffects.Effect>? effects)
    {
        if (effects is null)
        {
            return null;
        }

        int disease = 0, poison = 0, curse = 0, corruption = 0;
        foreach (SpellEffects.Effect effect in effects)
        {
            if (effect.Base <= 0)
            {
                continue;
            }

            switch (effect.Spa)
            {
                case DiseaseEffect: disease += effect.Base; break;
                case PoisonEffect: poison += effect.Base; break;
                case CurseEffect: curse += effect.Base; break;
                case CorruptionEffect: corruption += effect.Base; break;
            }
        }

        return disease + poison + curse + corruption > 0 ? new SpellCounters(disease, poison, curse, corruption) : null;
    }
}

/// <summary>
/// A spell as the raid-boss picker sees it: any named spell, including instant casts such as boss AE nukes and knockbacks
/// that <see cref="SpellInfo"/> leaves out. A raid rule starts on the cast ("begins to cast"), so a spell needs no landing message.
/// </summary>
/// <param name="ResistType">The resist the spell checks (see <see cref="SpellResist"/>): 0 unresistable or unknown, 1 magic, 2 fire, 3 cold, 4 poison, 5 disease, 6 chromatic, 7 prismatic, 8 physical, 9 corruption.</param>
/// <param name="CastTimeMs">Cast time in milliseconds.</param>
/// <param name="IsDetrimental">True when the spell file marks it detrimental (it can be resisted by a mob).</param>
/// <param name="ResistAdjust">The spell's resist adjustment: below 0 is harder to resist (−1000 is all but certain to land), above 0 easier.</param>
public sealed record SpellDefinition(int SpellId, string Name, string CastOnYou, string CastOnOther, int ResistType = 0, int CastTimeMs = 0, bool IsDetrimental = false, int ResistAdjust = 0)
{
    /// <summary><see cref="CastOnOther"/> without surrounding whitespace: the text a log line ends with.</summary>
    public string CastOnOtherSuffix => CastOnOther.Trim();

    /// <summary>"Dragon Roar  (#1234)".</summary>
    public string Label => $"{Name}  (#{SpellId})";
}

/// <summary>
/// A spell-file row with a real recast time (a discipline, or any spell that cannot be recast right away) or an alternate ability that
/// lasts, as the AAs &amp; Discs picker sees it. <see cref="ActiveSeconds"/> is how long it lasts (0 when it has no duration);
/// <see cref="RecastSeconds"/> is 0 when the file doesn't say (most AAs).
/// </summary>
public sealed record AbilityInfo(int SpellId, string Name, int RecastSeconds, int ActiveSeconds)
{
    /// <summary>"Defensive Discipline  (#4499)".</summary>
    public string Label => $"{Name}  (#{SpellId})";
}

/// <summary>Immutable, indexed set of duration spells. Indexes that can match several spells list the longest-lasting first.</summary>
/// <summary>A spell some class can scribe: its name and the level each class gets it at (index 0 = Warrior … 15 = Berserker; 0 = never).</summary>
public sealed record ClassSpell(string Name, byte[] Levels)
{
    /// <summary>The classes in spell file order.</summary>
    public static IReadOnlyList<string> ClassCodes { get; } =
        new[] { "WAR", "CLR", "PAL", "RNG", "SHD", "DRU", "MNK", "BRD", "ROG", "SHM", "NEC", "WIZ", "MAG", "ENC", "BST", "BER" };

    /// <summary>The spell's class levels from <paramref name="level"/> (by class index), or null when no class gets it.</summary>
    public static ClassSpell? Read(string name, Func<int, int> level)
    {
        byte[]? levels = null;
        for (int c = 0; c < 16; c++)
        {
            if (level(c) is var l and > 0 and < 255)
            {
                levels ??= new byte[16];
                levels[c] = (byte)l;
            }
        }

        return levels is null ? null : new ClassSpell(name, levels);
    }

    /// <summary>The class's index from "RNG" or "Ranger" (-1: unknown).</summary>
    public static int ClassIndex(string? classCodeOrName)
    {
        if (string.IsNullOrWhiteSpace(classCodeOrName))
        {
            return -1;
        }

        string code = EQOverwatch.Core.Characters.HotbarButtons.ClassCode(classCodeOrName) is { Length: 3 } c ? c : classCodeOrName.Trim();
        for (int i = 0; i < ClassCodes.Count; i++)
        {
            if (ClassCodes[i].Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}

public sealed class SpellDatabase
{
    /// <summary>Every spell some class can scribe, with its class levels.</summary>
    public IReadOnlyList<ClassSpell> ClassSpells { get; init; } = Array.Empty<ClassSpell>();

    /// <summary>The spells <paramref name="classIndex"/> gets at exactly <paramref name="level"/>.</summary>
    public IEnumerable<string> SpellsAt(int classIndex, int level) =>
        classIndex is < 0 or > 15 ? Enumerable.Empty<string>()
        : ClassSpells.Where(s => s.Levels[classIndex] == level).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase);

    public static readonly SpellDatabase Empty = new(Array.Empty<SpellInfo>(), SpellDatabaseService.DefaultCasterLevel);

    private static readonly SpellInfo[] NoSpells = Array.Empty<SpellInfo>();

    private readonly Dictionary<int, SpellInfo> _byId = new();
    private readonly Dictionary<int, SpellDefinition> _definitionsById = new();
    private readonly Dictionary<string, SpellDefinition> _definitionsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, DurationFocus> _fociById = new();
    private readonly Dictionary<string, SpellInfo> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SpellInfo[]> _byCastOnYou;
    private readonly Dictionary<string, SpellInfo[]> _byCastOnOther;
    private readonly Dictionary<string, SpellInfo[]> _bySpellFades;

    /// <param name="definitions">
    /// Every named spell, duration or not. When null they are derived from <paramref name="spells"/>.
    /// </param>
    public SpellDatabase(
        IEnumerable<SpellInfo> spells,
        int casterLevel,
        IEnumerable<SpellDefinition>? definitions = null,
        IEnumerable<AbilityInfo>? abilities = null,
        IEnumerable<DurationFocus>? foci = null,
        IEnumerable<ItemFocus>? itemFoci = null)
    {
        CasterLevel = casterLevel;
        ItemFoci = (itemFoci ?? Enumerable.Empty<ItemFocus>())
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.SpellId)
            .GroupBy(f => f.Kind)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ItemFocus>)g.ToList());

        var fociList = new List<DurationFocus>(foci ?? Enumerable.Empty<DurationFocus>());
        fociList.Sort(static (a, b) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : a.SpellId.CompareTo(b.SpellId);
        });
        DurationFoci = fociList;
        foreach (DurationFocus focus in fociList)
        {
            _fociById[focus.SpellId] = focus;
        }

        // One entry per name (several ranks share one): the one with the longest recast, then the lowest id. An alternate ability that
        // shares its name with a spell that has a recast (Infusion of the Faithful) is listed next to it.
        var abilityByName = new Dictionary<string, AbilityInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (AbilityInfo ability in abilities ?? Enumerable.Empty<AbilityInfo>())
        {
            string key = ability.RecastSeconds > 0 ? ability.Name : ability.Name + "|AA";
            if (!abilityByName.TryGetValue(key, out AbilityInfo? existing)
                || ability.RecastSeconds > existing.RecastSeconds
                || (ability.RecastSeconds == existing.RecastSeconds && ability.SpellId < existing.SpellId))
            {
                abilityByName[key] = ability;
            }
        }

        var abilityList = new List<AbilityInfo>(abilityByName.Values);
        abilityList.Sort(static (a, b) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : b.RecastSeconds.CompareTo(a.RecastSeconds);
        });
        Abilities = abilityList;

        foreach (SpellInfo spell in spells)
        {
            _byId[spell.SpellId] = spell;
        }

        var list = new List<SpellInfo>(_byId.Values);
        list.Sort(static (a, b) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : a.SpellId.CompareTo(b.SpellId);
        });
        Spells = list;

        foreach (SpellInfo spell in list)
        {
            // Several ranks can share a name; keep the longest-lasting one.
            if (!_byName.TryGetValue(spell.Name, out SpellInfo? existing) || IsLonger(spell, existing))
            {
                _byName[spell.Name] = spell;
            }
        }

        IEnumerable<SpellDefinition> source = definitions
            ?? list.Select(s => new SpellDefinition(s.SpellId, s.Name, s.CastOnYou, s.CastOnOther));
        foreach (SpellDefinition definition in source)
        {
            if (!string.IsNullOrWhiteSpace(definition.Name))
            {
                _definitionsById[definition.SpellId] = definition;
            }
        }

        var all = new List<SpellDefinition>(_definitionsById.Values);
        all.Sort(static (a, b) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : a.SpellId.CompareTo(b.SpellId);
        });
        AllSpellDefinitions = all;
        foreach (SpellDefinition definition in all)
        {
            // Several ranks share a name: prefer a detrimental, resistable one with a landing message (what resist tracking needs).
            if (!_definitionsByName.TryGetValue(definition.Name, out SpellDefinition? known) || Rank(definition) > Rank(known))
            {
                _definitionsByName[definition.Name] = definition;
            }
        }

        _byCastOnYou = Index(list, s => s.CastOnYou);
        _byCastOnOther = Index(list, s => s.CastOnOtherSuffix);
        _bySpellFades = Index(list, s => s.SpellFades);
    }

    /// <summary>The caster level the durations were calculated for.</summary>
    public int CasterLevel { get; }

    /// <summary>Every loaded duration spell, ordered by name then id.</summary>
    public IReadOnlyList<SpellInfo> Spells { get; }

    /// <summary>
    /// Every named spell (including instant and permanent ones, with or without a landing message), ordered by name then id.
    /// Feeds the raid boss spell picker.
    /// </summary>
    public IReadOnlyList<SpellDefinition> AllSpellDefinitions { get; }

    /// <summary>
    /// Every row with a recast time of at least <see cref="SpellDatabaseService.MinAbilityRecastSeconds"/> seconds and every alternate
    /// ability that lasts, one per name, ordered by name. Only the split spell-file layout carries the recast time; the list is empty otherwise.
    /// </summary>
    public IReadOnlyList<AbilityInfo> Abilities { get; }

    /// <summary>Every spell-duration focus in the file, ordered by name. Empty unless the split layout (which carries effects) was loaded.</summary>
    public IReadOnlyList<DurationFocus> DurationFoci { get; }

    public DurationFocus? FindFocus(int spellId) => _fociById.GetValueOrDefault(spellId);

    /// <summary>Every focus effect in the spell file, by kind, A to Z.</summary>
    public IReadOnlyDictionary<FocusKind, IReadOnlyList<ItemFocus>> ItemFoci { get; }

    /// <summary>The focus of <paramref name="kind"/> with spell id <paramref name="spellId"/>, or null.</summary>
    public ItemFocus? FindItemFocus(FocusKind kind, int spellId) =>
        ItemFoci.TryGetValue(kind, out IReadOnlyList<ItemFocus>? list) ? list.FirstOrDefault(f => f.SpellId == spellId) : null;

    public int Count => Spells.Count;

    public SpellInfo? FindById(int spellId) => _byId.GetValueOrDefault(spellId);

    /// <summary>Case-insensitive.</summary>
    public AbilityInfo? FindAbility(string name) =>
        name is null ? null : Abilities.FirstOrDefault(a => a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public SpellDefinition? FindDefinitionById(int spellId) => _definitionsById.GetValueOrDefault(spellId);

    /// <summary>Case-insensitive.</summary>
    public SpellInfo? FindByName(string name) => name is null ? null : _byName.GetValueOrDefault(name);

    /// <summary>Any named spell (duration or not) by name, capitals ignored; null when the file has none.</summary>
    public SpellDefinition? FindDefinitionByName(string name) => name is null ? null : _definitionsByName.GetValueOrDefault(name);

    private static int Rank(SpellDefinition d) =>
        (d.IsDetrimental ? 4 : 0) + (SpellResist.IsResistable(d.ResistType) ? 2 : 0) + (d.CastOnOtherSuffix.Length > 0 ? 1 : 0);

    /// <summary>Spells whose landing-on-you text is exactly <paramref name="text"/>, longest duration first.</summary>
    public IReadOnlyList<SpellInfo> FindByCastOnYou(string text) => Lookup(_byCastOnYou, text);

    /// <summary>Spells whose landing-on-other suffix equals <paramref name="suffix"/> (whitespace-trimmed), longest duration first.</summary>
    public IReadOnlyList<SpellInfo> FindByCastOnOther(string suffix) => Lookup(_byCastOnOther, suffix?.Trim());

    /// <summary>Spells whose wear-off text is exactly <paramref name="text"/>, longest duration first.</summary>
    public IReadOnlyList<SpellInfo> FindBySpellFades(string text) => Lookup(_bySpellFades, text);

    private static bool IsLonger(SpellInfo candidate, SpellInfo existing) =>
        candidate.BaseDurationSeconds > existing.BaseDurationSeconds;

    private static IReadOnlyList<SpellInfo> Lookup(Dictionary<string, SpellInfo[]> index, string? key) =>
        key is not null && index.TryGetValue(key, out SpellInfo[]? spells) ? spells : NoSpells;

    private static Dictionary<string, SpellInfo[]> Index(IEnumerable<SpellInfo> spells, Func<SpellInfo, string> key)
    {
        return spells
            .Where(s => !string.IsNullOrEmpty(key(s)))
            .GroupBy(key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(s => s.BaseDurationSeconds).ThenBy(s => s.SpellId).ToArray(),
                StringComparer.Ordinal);
    }
}
