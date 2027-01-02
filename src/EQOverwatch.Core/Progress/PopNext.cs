namespace EQOverwatch.Core.Progress;

/// <summary>Who it takes to do a step.</summary>
public enum PopEffort
{
    Solo,
    Group,
    Raid,
}

/// <summary>A step a character still needs.</summary>
/// <param name="Needs">What it lacks to do it now, in short names; empty when it can.</param>
public sealed record PopTodo(PopStep Step, PopEffort Effort, IReadOnlyList<string> Needs);

/// <summary>What a character still lacks for a place.</summary>
/// <param name="Missing">Short names, in the order of the checklist; empty when it has every flag.</param>
public sealed record PopAccess(string Place, IReadOnlyList<string> Missing);

/// <summary>What to do next for the Planes of Power: which steps a character can do now, which need another first, and what each place takes.</summary>
public static class PopNext
{
    // What only the seer tells; saved with the steps.
    internal const string Cipher = "seer-cipher";
    internal const string Machine = "seer-machine";
    internal const string Fire = "seer-fire";
    internal const string Time = "seer-time";
    internal const string Factory = "seer-factory";

    private const string Tower = "Solusek Ro's Tower";
    private const string Elemental = "Planes of Earth, Air and Water";
    private const string FirePlane = "Plane of Fire";
    private const string TimePlane = "Plane of Time";

    private static readonly string[] TowerFlags =
    {
        "justice-done", "disease-grummus", "decay-ward", "nightmare-terris", "nightmare-elder", "decay-bertoxxulous", "decay-elder", "torment-saryrn", "innovation-behemoth",
        "valor-aerindar", "honor-trydan", "honor-rhaliq", "honor-alekson", "honor-marr", "tactics-vallon", "tactics-tallon",
    };

    private static readonly string[] Minis = { "solusek-miak", "solusek-xuzl", "solusek-arlyxir", "solusek-jiva", "solusek-rizlona", "solusek-dresolik" };
    private static readonly string[] ElementalFlags = TowerFlags.Concat(new[] { "storms-askr", "bastion-karana", "knowledge-maelin", "tactics-rallos" }).ToArray();
    private static readonly string[] FireFlags = TowerFlags.Append("tactics-rallos").Concat(Minis).Append("solusek-ro").ToArray();
    private static readonly string[] TimeFlags = ElementalFlags.Concat(Minis).Concat(new[] { "solusek-ro", "fire-fennin", "air-xegony", "water-coirnav", "earth-arbitor", "earth-rathe", "time-quintessence" }).ToArray();

    /// <summary>The places that take flags from many planes, with the step the seer names once they are open.</summary>
    private static readonly (string Place, string[] Flags, string[] Open)[] Places =
    {
        (Tower, TowerFlags, new[] { Fire, Machine, "solusek-ro" }), (Elemental, ElementalFlags, new[] { Machine }), (FirePlane, FireFlags, new[] { Fire }), (TimePlane, TimeFlags, new[] { Time }),
    };

    /// <summary>For each step: its short name, who it takes, and the steps (or the place) it needs first.</summary>
    private static readonly Dictionary<string, (string Short, PopEffort Effort, string[] Needs)> Info = new(StringComparer.Ordinal)
    {
        ["disease-ward"] = ("Adler's ward", PopEffort.Solo, N()),
        ["disease-grummus"] = ("Grummus", PopEffort.Raid, N("disease-ward")),
        ["justice-info"] = ("Mavuin", PopEffort.Solo, N()),
        ["justice-mark"] = ("a trial's mark", PopEffort.Group, N("justice-info")),
        ["justice-tribunal"] = ("The Tribunal", PopEffort.Solo, N("justice-mark")),
        ["justice-done"] = ("Plane of Justice trial", PopEffort.Solo, N("justice-tribunal")),
        ["innovation-test"] = ("Giwin's test", PopEffort.Solo, N()),
        ["innovation-behemoth"] = ("Manaetic Behemoth", PopEffort.Raid, N("innovation-test")),
        ["nightmare-adroha"] = ("Adroha Jezith", PopEffort.Solo, N()),
        ["nightmare-maze"] = ("Hedge Maze", PopEffort.Raid, N("nightmare-adroha")),
        ["nightmare-terris"] = ("Terris Thule", PopEffort.Raid, N("nightmare-maze")),
        ["nightmare-elder"] = ("Elder Poxbourne", PopEffort.Solo, N("nightmare-maze", "nightmare-terris")),
        ["decay-ward"] = ("Elder Fuirstel", PopEffort.Solo, N("disease-grummus")),
        ["decay-carprin"] = ("Carprin event", PopEffort.Raid, N("decay-ward")),
        ["decay-bertoxxulous"] = ("Bertoxxulous", PopEffort.Raid, N("decay-ward")),
        ["decay-elder"] = ("Elder Fuirstel after Bertoxxulous", PopEffort.Solo, N("decay-ward", "decay-bertoxxulous")),
        ["torment-go"] = ("Fahlia Shadyglade", PopEffort.Solo, N("nightmare-elder", "decay-elder")),
        ["torment-keeper"] = ("Keeper of Sorrows", PopEffort.Raid, N("torment-go")),
        ["torment-saryrn"] = ("Saryrn", PopEffort.Raid, N("torment-keeper")),
        ["torment-fahlia"] = ("Fahlia Shadyglade after Saryrn", PopEffort.Solo, N("torment-keeper", "torment-saryrn")),
        ["torment-tylis"] = ("Tylis Newleaf after Saryrn", PopEffort.Solo, N("torment-keeper", "torment-saryrn")),
        ["storms-askr"] = ("Askr's quest", PopEffort.Group, N("justice-done")),
        ["storms-bastion"] = ("Bastion of Thunder stone", PopEffort.Solo, N("storms-askr")),
        ["valor-aerindar"] = ("Aerin`Dar", PopEffort.Raid, N("justice-done")),
        ["valor-honor"] = ("Halls of Honor tunnel", PopEffort.Solo, N("valor-aerindar")),
        ["bastion-karana"] = ("Karana", PopEffort.Raid, N("storms-askr")),
        ["honor-trydan"] = ("dragon trial", PopEffort.Raid, N("valor-aerindar")),
        ["honor-rhaliq"] = ("villagers trial", PopEffort.Raid, N("valor-aerindar")),
        ["honor-alekson"] = ("one villager trial", PopEffort.Raid, N("valor-aerindar")),
        ["honor-marr"] = ("Lord Mithaniel Marr", PopEffort.Raid, N("honor-trydan", "honor-rhaliq", "honor-alekson")),
        ["knowledge-maelin"] = ("Grand Librarian Maelin", PopEffort.Solo, N("bastion-karana", "honor-marr")),
        ["tactics-vallon"] = ("Vallon Zek", PopEffort.Raid, N("innovation-behemoth")),
        ["tactics-tallon"] = ("Tallon Zek", PopEffort.Raid, N("innovation-behemoth")),
        ["tactics-rallos"] = ("Rallos Zek", PopEffort.Raid, N("innovation-behemoth")),
        ["solusek-miak"] = ("Miak the Searedsoul", PopEffort.Solo, N()),
        ["solusek-xuzl"] = ("Xuzl", PopEffort.Raid, N(Tower)),
        ["solusek-arlyxir"] = ("Arlyxir", PopEffort.Raid, N(Tower)),
        ["solusek-jiva"] = ("Jiva", PopEffort.Raid, N(Tower)),
        ["solusek-rizlona"] = ("Rizlona", PopEffort.Raid, N(Tower)),
        ["solusek-dresolik"] = ("The Protector of Dresolik", PopEffort.Raid, N(Tower)),
        ["solusek-ro"] = ("Solusek Ro", PopEffort.Raid, N(Tower, "tactics-rallos", "solusek-miak", "solusek-xuzl", "solusek-arlyxir", "solusek-jiva", "solusek-rizlona", "solusek-dresolik")),
        ["solusek-fire"] = ("lava pit", PopEffort.Solo, N(FirePlane)),
        ["fire-fennin"] = ("Fennin Ro", PopEffort.Raid, N(FirePlane)),
        ["air-xegony"] = ("Xegony", PopEffort.Raid, N(Elemental)),
        ["water-coirnav"] = ("Coirnav", PopEffort.Raid, N(Elemental)),
        ["earth-arbitor"] = ("Arbitor of Earth", PopEffort.Raid, N(Elemental)),
        ["earth-rathe"] = ("Rathe Council", PopEffort.Raid, N("earth-arbitor")),
        ["time-quintessence"] = ("Quintessence of Elements", PopEffort.Solo, N("fire-fennin", "air-xegony", "water-coirnav", "earth-rathe")),
    };

    /// <summary>Steps that only opened a way in: once what lies behind is done, they aren't needed any more.</summary>
    private static readonly Dictionary<string, string[]> Behind = new(StringComparer.Ordinal)
    {
        ["decay-carprin"] = N("decay-bertoxxulous"), ["storms-bastion"] = N("bastion-karana"), ["valor-honor"] = N("honor-trydan", "honor-rhaliq", "honor-alekson", "honor-marr"),
        ["solusek-fire"] = N("fire-fennin"), ["earth-arbitor"] = N("earth-rathe"),
    };

    private static string[] N(params string[] steps) => steps;

    public static string ShortName(string step) => Info[step].Short;

    /// <summary>The steps a character still needs, in the order of the checklist.</summary>
    public static IReadOnlyList<PopTodo> Todo(PopProgress p) => PopFlags.Steps
        .Where(s => !p.IsDone(s.Id) && !(Behind.TryGetValue(s.Id, out string[]? past) && past.Any(p.IsDone)))
        .Select(s => new PopTodo(s, Info[s.Id].Effort, Info[s.Id].Needs.Where(n => !Has(p, n)).Select(NeedName).ToList()))
        .ToList();

    /// <summary>What a character lacks for each place that takes flags from many planes.</summary>
    public static IReadOnlyList<PopAccess> Access(PopProgress p) => Places
        .Select(a => new PopAccess(a.Place, a.Open.Any(p.IsDone) ? Array.Empty<string>() : a.Flags.Where(f => !p.IsDone(f)).Select(ShortName).ToList()))
        .ToList();

    private static bool Has(PopProgress p, string need) =>
        Info.ContainsKey(need) ? p.IsDone(need) : Access(p).First(a => a.Place == need).Missing.Count == 0;

    private static string NeedName(string need) => Info.ContainsKey(need) ? ShortName(need) : "the flags for " + (need == Elemental ? "the " + need : need);
}
