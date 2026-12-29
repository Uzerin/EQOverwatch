using System.Globalization;

namespace EQOverwatch.Core.Maps;

/// <summary>
/// A zone the game has twice under one name: the original and the version a later expansion added.
/// </summary>
/// <param name="Original">The original zone, as the game writes it.</param>
/// <param name="Newer">What the app calls the newer version.</param>
/// <param name="Expansion">The expansion number of the newer version.</param>
/// <param name="From">Mobs at this level or higher are in the newer version (the two versions' levels are far apart).</param>
/// <param name="To">The highest level the newer version's mobs have; anything higher says nothing.</param>
/// <param name="NewerRaw">How the game writes the newer version, when that differs ("Maiden's Eye", without the "The"); empty when it doesn't.</param>
/// <param name="NewerChannel">The chat channel the game joins in the newer version (channels follow the zone's expansion); empty when not known.</param>
/// <param name="OriginalChannel">The chat channel of the original; empty when it may be the same.</param>
/// <param name="NewerMobs">Mobs found only in the newer version (lower case).</param>
public sealed record ZoneTwin(string Original, string Newer, int Expansion, int From, int To, string NewerRaw, string NewerChannel,
    string OriginalChannel, IReadOnlySet<string> NewerMobs);

/// <summary>The zones with an old and a newer version, and what tells the two apart. The drops service has the same list (zones.js).</summary>
public static class ZoneVersions
{
    public static IReadOnlyList<ZoneTwin> All { get; } = new ZoneTwin[]
    {
        new("Blackburrow", "Blackburrow (Seeds of Destruction)", 16, 50, 90, "", "TheVoid", "Antonica", Mobs("a blackburrow carp;a burly gnarl;a burly guard;a direfang viper;a gnarl ravager;a gnarl shaman;a wrext mal bloodreaper;a wrext mal mesmerist;a wrext mal mundunugu;a wrext mal painbringer;a wrext mal ravager;an enraged gnoll;an enraged gnoll berserker;an enraged gnoll commander;an enraged gnoll high commander;an enraged gnoll mystic;an enraged gnoll reaver;an enraged gnoll slaver;an enraged gnoll thief;an enraged scrawny gnoll;bloodreaper veschtar;gnarl ritualist crezler;gnarl ritualist keroflir;gnarl ritualist norxa;gnarl ritualist pelack;gnarl ritualist yoffler;gnarl ritualist zeayd;gnarl sawbones brankt;grand mystic kegrak;grohlok the tyrant;high channeler jornlati;high channeler rezlter;mundunugu rawl;rottrued the twisted;wrext mal annihilator")),
        new("Kurn's Tower", "Kurn's Tower (Seeds of Destruction)", 16, 50, 90, "", "TheVoid", "Kunark", Mobs("a greentail commander;a greentail slayer;a harried lieutenant;a harried researcher;a hateful oppressor;a malignant dread knight;a malignant reaver;a malignant revenant;a regimental diviner;a regimental prophet;a regimental soothsayer;a risen dead;a scaled guardian;a scaled sentinel;a scaled warder;a stone guardian;a stone sentinel;a tower guardian;a tower protector;a tower sentry;a venal defiler;a venal heretic;a venal warlock;an ironfist cenobite;an ironfist disciple;an ironfist master;champion of the tower;lieutenant tenante;mundunugu rathiss;rallosian goblin shaman;reaver lord thersith;researcher neskuisa;srith the iron fist;torkis the darkscale")),
        new("The Feerrott", "Feerrott, the Dream", 18, 65, 96, "", "HouseOfThule", "Antonica", Mobs("a blighted gorilla;a bloodbathed skeleton;a bloodbone skeleton;a bloody tae ew ritualist;a boogeyman;a convivial gorilla;a corrupt orbweaver;a crazed mercenary;a decaying gorilla;a deceased traveler;a dedicated tae ew;a drowned explorer;a fallen traveler;a fetid fiend;a flesh feeder;a frenzied feeder;a frenzied tae ew;a frightful spirit;a gorilla matron;a gorilla patriarch;a hungry predator;a jungle crawler;a lingering revenant;a lingering spirit;a lizardman brute;a lizardman patroller;a lizardman scrapper;a lizardman visionary;a portal guardian;a restless spirit;a rotdog feartracker;a rotdog scavenger;a samhain;a sinuous adder;a slithering adder;a tae ew aggressor;a tae ew devotee;a tae ew drudge;a tae ew enforcer;a tae ew exalter;a tae ew invoker;a tae ew ritualist;a tae ew scavenger;a tae ew worshiper;a tainted orbweaver;a tanglefang hunter;a tanglefang prowler;a tanglefang stalker;a toxic orbweaver;a turmoil toad;a venomous viper;a waterlogged explorer;a young gorilla;an agitated spirit;an angry gorilla patriarch;an awakened rotdog;an empowered fallen explorer;bouncer captain grak;donna the explorer;enraged gorilla patriarch;expedition leader krupp;fearful specter;huetzin the brute;sentinel quilaztli;shaman ixchell;skal`s waking nightmare;terror unleashed")),
        new("Ruins of Lxanvom", "Ruins of Lxanvom (The Broken Mirror)", 23, 88, 110, "", "", "", Mobs("")),
        new("Chardok", "Chardok (Empires of Kunark)", 24, 88, 112, "", "", "", Mobs("")),
        new("Frontier Mountains", "Frontier Mountains (Empires of Kunark)", 24, 88, 112, "", "", "", Mobs("")),
        new("The Temple of Droga", "The Temple of Droga (Empires of Kunark)", 24, 88, 112, "", "", "", Mobs("")),
        new("Howling Stones", "Howling Stones (Ring of Scale)", 25, 90, 117, "", "", "", Mobs("a mortiferous golem")),
        new("The Overthere", "The Overthere (Ring of Scale)", 25, 90, 117, "", "", "", Mobs("")),
        new("The Skyfire Mountains", "The Skyfire Mountains (Ring of Scale)", 25, 90, 117, "", "", "", Mobs("a krellnakor patroller")),
        new("Veeshan's Peak", "Veeshan's Peak (Ring of Scale)", 25, 90, 117, "", "", "", Mobs("")),
        new("Crystal Caverns", "Crystal Caverns (Torment of Velious)", 27, 92, 122, "", "", "", Mobs("")),
        new("Eastern Wastes", "Eastern Wastes (Torment of Velious)", 27, 92, 122, "The Eastern Wastes", "", "", Mobs("a roaming dust bunny;a swarming snow dervish;a wandering dust bunny")),
        new("The Great Divide", "The Great Divide (Torment of Velious)", 27, 92, 122, "", "", "", Mobs("")),
        new("Kael Drakkel", "Kael Drakkel (Torment of Velious)", 27, 92, 122, "", "", "", Mobs("")),
        new("The Tower of Frozen Shadow", "The Tower of Frozen Shadow (Torment of Velious)", 27, 92, 122, "", "", "", Mobs("")),
        new("Velketor's Labyrinth", "Velketor's Labyrinth (Torment of Velious)", 27, 92, 122, "", "", "", Mobs("a restless ice construct")),
        new("Cobalt Scar", "Cobalt Scar (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("Dragon Necropolis", "Dragon Necropolis (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("Skyshrine", "Skyshrine (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("The Sleeper's Tomb", "The Sleeper's Tomb (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("The Temple of Veeshan", "The Temple of Veeshan (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("The Western Wastes", "The Western Wastes (Claws of Veeshan)", 28, 92, 125, "", "", "", Mobs("")),
        new("The Maiden's Eye", "The Maiden's Eye (Terror of Luclin)", 29, 94, 128, "Maiden's Eye", "", "", Mobs("a broken vampyre;a manifested nightmare;a patrolling scout;a peckish vampyre;centian xi datiar;dabo xi tavuel;diabo xi xakreum;senshali sa rashen")),
        new("The Umbral Plains", "The Umbral Plains (Terror of Luclin)", 29, 94, 128, "Umbral Plains", "", "", Mobs("a syl ren guardian")),
        new("Vex Thal", "Vex Thal (Terror of Luclin)", 29, 94, 128, "", "", "", Mobs("")),
        new("Hollowshade Moor", "Hollowshade Moor (Night of Shadows)", 30, 96, 130, "", "", "", Mobs("")),
    };

    private static readonly Dictionary<string, ZoneTwin> ByName = All.ToDictionary(t => Bare(t.Original), StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ZoneTwin> ByNewer = All.ToDictionary(t => t.Newer, StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> Mobs(string list) => list.Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Bare(string zone) => zone.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? zone[4..] : zone;

    /// <summary>The pair a zone line's name belongs to, or null for a zone with one version (or a name already told apart).</summary>
    public static ZoneTwin? Find(string? zone) => zone is { Length: > 0 } ? ByName.GetValueOrDefault(Bare(zone)) : null;

    /// <summary>The pair whose newer version the app calls <paramref name="zone"/>, or null.</summary>
    public static ZoneTwin? FindNewer(string? zone) => zone is { Length: > 0 } ? ByNewer.GetValueOrDefault(zone) : null;

    /// <summary>
    /// Which version a mob shows: true for the newer, false for the original, null when it says nothing. Only "a", "an" and "the" mobs
    /// count by level, as players, mercenaries and merchants can be any level anywhere.
    /// </summary>
    public static bool? IsNewer(ZoneTwin twin, string mob, int level = 0)
    {
        ArgumentNullException.ThrowIfNull(twin);
        if (twin.NewerMobs.Contains(mob))
        {
            return true;
        }

        bool common = mob.StartsWith("a ", StringComparison.OrdinalIgnoreCase) || mob.StartsWith("an ", StringComparison.OrdinalIgnoreCase)
            || mob.StartsWith("the ", StringComparison.OrdinalIgnoreCase);
        return !common || level <= 0 || level > twin.To ? null : level >= twin.From;
    }

    /// <summary>The zone's name for a mob seen there at a level: the newer version's when the mob shows it, else the name as given.</summary>
    public static string? NameFor(string? zone, string mob, int level = 0) =>
        Find(zone) is { } twin && (IsNewer(twin, mob, level) == true || IsNewerRaw(twin, zone!)) ? twin.Newer : zone;

    /// <summary>True when the game's zone line <paramref name="raw"/> can be for <paramref name="zone"/>, which may be a newer version's name.</summary>
    public static bool CanBe(string raw, string zone)
    {
        if (raw.Length == 0 || zone.Length == 0)
        {
            return false;
        }

        ZoneTwin? twin = FindNewer(zone);
        return Bare(raw).Equals(Bare(zone), StringComparison.OrdinalIgnoreCase)
            || (twin is not null && Bare(raw).Equals(Bare(twin.NewerRaw.Length > 0 ? twin.NewerRaw : twin.Original), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the game's own spelling already says it is the newer version.</summary>
    public static bool IsNewerRaw(ZoneTwin twin, string zone) => twin.NewerRaw.Length > 0 && zone.Equals(twin.NewerRaw, StringComparison.OrdinalIgnoreCase);
}
