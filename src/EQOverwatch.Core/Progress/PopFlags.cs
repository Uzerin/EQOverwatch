namespace EQOverwatch.Core.Progress;

/// <summary>What one line of a step's walkthrough asks for.</summary>
public enum PopLineKind
{
    /// <summary>Something to get first; its text is the item and where it drops.</summary>
    Loot,
    Hail,
    Say,
    Give,
    Combine,

    /// <summary>Only to read.</summary>
    Note,
}

/// <summary>One line of a walkthrough.</summary>
/// <param name="Key">Saved with the character's ticks: the step's id and a number.</param>
/// <param name="Text">What to do, as shown.</param>
/// <param name="Match">The phrase to say, the items to hand in, the item to loot or the one a combine makes.</param>
/// <param name="From">For loot with the same name from several mobs: the mob.</param>
/// <param name="MayBeSilent">The NPC doesn't always answer, so saying it is enough.</param>
public sealed record PopLine(string Key, PopLineKind Kind, string Text, IReadOnlyList<string> Match, string From = "", bool MayBeSilent = false)
{
    public bool IsTalk => Kind is PopLineKind.Hail or PopLineKind.Say or PopLineKind.Give;

    /// <summary>The text in pieces; the ones that name an item mobs drop also say which ("Mark of " stands for every trial's mark).</summary>
    public IReadOnlyList<PopWords> Words => PopFlags.Split(this);
}

/// <summary>A piece of a line's text, and the dropped item it names, or null.</summary>
public sealed record PopWords(string Text, string? Item = null);

/// <summary>The lines for one NPC (or "Items"), in order.</summary>
/// <param name="Npc">How the NPC's lines start in the log; empty when there is none.</param>
/// <param name="Zone">Part of the name of the zone it happens in; empty for anywhere.</param>
public sealed record PopSection(string Title, string Npc, string Zone, IReadOnlyList<PopLine> Lines)
{
    /// <summary>The NPC's name to hail.</summary>
    public string NpcName { get; init; } = string.Empty;
}

/// <summary>One step of the Planes of Power checklist.</summary>
/// <param name="Title">The heading over the walkthrough.</param>
public sealed record PopStep(string Id, string Plane, string Text, string Where, string Title, IReadOnlyList<PopSection> Sections)
{
    public IEnumerable<PopLine> Lines => Sections.SelectMany(s => s.Lines);
}

/// <summary>The steps that open the Planes of Power, in the order of the planes, with everything to say and hand in.</summary>
public static class PopFlags
{
    private const string Tranquility = "Plane of Tranquility";
    private const string Projection = "hail a planar projection";

    /// <summary>Every step, grouped by plane.</summary>
    public static IReadOnlyList<PopStep> Steps { get; } = Build();

    private static readonly Dictionary<string, PopStep> ById = Steps.ToDictionary(s => s.Id, StringComparer.Ordinal);

    public static PopStep? Find(string id) => ById.GetValueOrDefault(id);

    private static List<PopStep> Build()
    {
        var steps = new List<PopStep>();
        string plane = string.Empty;

        void Step(string id, string text, string where, string title = "", params string[] script) =>
            steps.Add(new PopStep(id, plane, text, where, title.Length > 0 ? title : text, Sections(id, script)));

        // A script: "@Title|npc name|how its lines start|zone" opens a section; "hail", "say X", "say? X" (may stay silent),
        // "loot Item|text|from", "give Text|Item;Item", "combine Text|Item" and "note Text" are its lines.
        plane = "Plane of Disease";
        Step("disease-ward", "Say \"what ward\" to Adler Fuirstel", Tranquility, "", "@Adler Fuirstel, outside Plane of Disease|Adler Fuirstel|Adler|Tranquility", "say what ward");
        Step("disease-grummus", "Kill Grummus and " + Projection, "Plane of Disease", "", Hail("Plane of Disease"));

        plane = "Plane of Justice";
        Step("justice-info", "Say \"information\" to Mavuin", "Plane of Justice", "", "@Mavuin|Mavuin|Mavuin|Justice", "hail", "say information");
        Step("justice-mark", "Win one trial and loot its mark", "Plane of Justice", "", "@Items", "loot Mark of|Loot the mark from the trial's boss (Mark of Execution, for example). Any one of the six trials will do");
        Step("justice-tribunal", "Say \"mavuin sent me\" to The Tribunal", "Plane of Justice", "", "@The Tribunal, in the trial room|The Tribunal|The Tribunal|Justice", "say mavuin sent me");
        Step("justice-done", "Hail Mavuin again", "Plane of Justice", "", "@Mavuin|Mavuin|Mavuin|Justice", "hail");

        plane = "Plane of Innovation";
        Step("innovation-test", "Say \"I will test the machine\" to Giwin Mirakon", "Plane of Innovation", "", "@Giwin Mirakon, inside the factory door|Giwin Mirakon|Giwin|Innovation", "say I will test the machine");
        Step("innovation-behemoth", "Kill Manaetic Behemoth and hail Giwin Mirakon", "Plane of Innovation", "Factory Code and Manaetic Behemoth",
            "@Items: random drops in the whole zone", "loot Intact Power Cell", "loot Copper Node", "loot Bundle of Super Conductive Wires",
            "@Nitram Anizok|Nitram Anizok|Nitram|Innovation", "give Hand in the three items|Intact Power Cell;Copper Node;Bundle of Super Conductive Wires",
            "note Follow him and kill the golem he wakes. The Factory Code achievement then opens the door",
            "@Giwin Mirakon, near the boss room after the kill|Giwin Mirakon|Giwin|Innovation", "hail");

        plane = "Plane of Nightmare";
        Step("nightmare-adroha", "Say \"tortured by nightmares\" to Adroha Jezith", Tranquility, "", "@Adroha Jezith, in the sick bay|Adroha Jezith|Adroha|Tranquility", "say tortured by nightmares");
        Step("nightmare-maze", "Finish the Hedge Maze and hail Thelin Poxbourne", "Plane of Nightmare", "", "@Thelin Poxbourne, after the maze|Thelin Poxbourne|Thelin|", "hail");
        Step("nightmare-terris", "Kill Terris Thule and " + Projection, "Lair of Terris-Thule", "", Hail("Terris"));
        Step("nightmare-elder", "Hail Elder Poxbourne", Tranquility, "", "@Elder Poxbourne, in the sick bay|Elder Poxbourne|Elder Poxbourne|Tranquility", "hail");

        plane = "Crypt of Decay";
        Step("decay-ward", "Hail Elder Fuirstel", Tranquility, "", "@Elder Fuirstel, after Grummus|Elder Fuirstel|Elder Fuirstel|Tranquility", "hail");
        Step("decay-carprin", "Finish the Carprin event and hail Tarkil Adan", "Ruins of Lxanvom", "", "@Tarkil Adan|Tarkil Adan|Tarkil|Lxanvom", "hail");
        Step("decay-bertoxxulous", "Kill Bertoxxulous and " + Projection, "Ruins of Lxanvom", "", Hail("Lxanvom"));
        Step("decay-elder", "Hail Elder Fuirstel again", Tranquility, "", "@Elder Fuirstel, after Bertoxxulous|Elder Fuirstel|Elder Fuirstel|Tranquility", "hail");

        plane = "Plane of Torment";
        Step("torment-go", "Say \"i will go\" to Fahlia Shadyglade", Tranquility, "", "@Fahlia Shadyglade|Fahlia Shadyglade|Fahlia|Tranquility", "say i will go");
        Step("torment-keeper", "Finish the Keeper of Sorrows event and hail Tylis Newleaf", "Plane of Torment", "", "@Tylis Newleaf, after the event|Tylis Newleaf|Tylis|Torment", "hail");
        Step("torment-saryrn", "Kill Saryrn and " + Projection, "Plane of Torment", "Saryrn's Tower",
            "@Items that open the tower door", "loot Orb of Agony|Orb of Agony: The Avatar of Agony, always", "loot Orb of Anguish|Orb of Anguish: The Avatar of Anguish, always",
            "loot Orb of Pain|Orb of Pain: The Avatar of Pain, always", "loot Orb of Suffering|Orb of Suffering: The Avatar of Suffering, always",
            "loot Mouths of Baraguj Szuul|Mouths of Baraguj Szuul: Baraguj Szuul, always, after a small ring event",
            "@A planar projection, after the kill|a planar projection||Torment", "hail");
        Step("torment-fahlia", "Hail Fahlia Shadyglade", Tranquility, "", "@Fahlia Shadyglade, after Saryrn|Fahlia Shadyglade|Fahlia|Tranquility", "hail");
        Step("torment-tylis", "Hail Tylis Newleaf", Tranquility, "", "@Tylis Newleaf, after Saryrn|Tylis Newleaf|Tylis|Tranquility", "hail");

        plane = "Plane of Storms";
        Step("storms-askr", "Finish Askr the Lost's quest", "Plane of Storms", "Talisman of Thunderous Foyer",
            "@Items", "loot Storm Giant Head|Storm Giant Head: any giant in the three camps, common", "loot Storm Volaas Beard|Storm Volaas Beard: giants in the southwest camp, uncommon",
            "loot Storm Satuur Sash|Storm Satuur Sash: giants in the northeast camp, uncommon", "loot Storm Taarid Bone|Storm Taarid Bone: giants in the far west camp, uncommon",
            "loot Esoteric Medallion|First Esoteric Medallion: named giants", "loot Esoteric Medallion|Second Esoteric Medallion: another named giant",
            "note Southwest: Faruek the Bold, Jeplak Lord of Srerendi, Paruek the Strong",
            "note Northeast: Laruken the Rigid, Neffiken Lord of Kelek`Vor",
            "note Far west: Gurebk Lord of Krendic, Pendubk the Turbulent, Solnebk the Unruly",
            "@Askr the Lost (-1250, -2600)|Askr the Lost|Askr|Storms", "give Hand in the Storm Giant Head|Storm Giant Head", "say continue", "say continue",
            "combine Combine the beard, sash and bone in Askr's Bag of Verity|Askr's Sealed Bag of Verity", "give Hand in Askr's Sealed Bag of Verity|Askr's Sealed Bag of Verity",
            "say bastion of thunder", "combine Combine the two medallions in the new bag|Esoteric Meld", "give Hand in the Esoteric Meld|Esoteric Meld");
        Step("storms-bastion", "Click the stone in the middle to enter Bastion of Thunder", "Plane of Storms");

        plane = "Plane of Valor";
        Step("valor-aerindar", "Kill Aerin`Dar and " + Projection, "Plane of Valor", "Crystalline Globe",
            "@Items", "loot Planarian Larvae's Heart|Planarian Larvae's Heart: festering worms and planarian larvae, south", "loot Razorfiend's Heart|Razorfiend's Heart: razorfiends in the southwest caves, uncommon",
            "loot Crystalline Spider's Heart|Crystalline Spider's Heart: crystalline arachnae, north",
            "loot Piece of the Crystalline Globe|Piece of the Crystalline Globe (staff): a gamite frog on the river shore, south|gamite frog",
            "loot Piece of the Crystalline Globe|Piece of the Crystalline Globe (gem): an undead vassal in the ruins, south|undead vassal",
            "loot Piece of the Crystalline Globe|Piece of the Crystalline Globe (orb): a luminii crawler, a named in the north|luminii crawler",
            "note Get all six first. If an NPC doesn't answer, don't hand anything in: say it again, or log out and back in",
            "@Sergeant Johson Popoah (-961, -523)|Sergeant Johson Popoah|Sergeant Johson|Valor", "hail", "hail", "say compound",
            "@Paralin Notion (-961, -523)|Paralin Notion|Paralin|Valor", "hail", "say? brave", "say I will help your company", "say squad", "say razorfiend", "say assistance", "say trials", "say things",
            "@Master Sergeant Aaramis Daryln (446, -50), in the fort: don't hail|Master Sergeant Aaramis Daryln|Master Sergeant Aaramis|Valor", "say I am here to aid the cause", "say Aerin'Dar",
            "@Paralin Notion (-961, -523)|Paralin Notion|Paralin|Valor", "hail", "say prove", "give Hand in the three hearts|Planarian Larvae's Heart;Razorfiend's Heart;Crystalline Spider's Heart",
            "@Master Sergeant Aaramis Daryln (446, -50), in the fort|Master Sergeant Aaramis Daryln|Master Sergeant Aaramis|Valor", "hail", "say glass lair", "say Aerin'Dar", "say company", "say mission",
            "@Captain Ryglot Cupperhide (-1010, -664), in the tents|Captain Ryglot Cupperhide|Captain Ryglot|Valor", "hail", "say busy", "say help", "say mission", "say war", "say willing",
            "give Hand in the three pieces for the Crystalline Globe|Piece of the Crystalline Globe;Piece of the Crystalline Globe;Piece of the Crystalline Globe",
            "@A planar projection, after Aerin`Dar|a planar projection||Valor", "hail");
        Step("valor-honor", "Enter Halls of Honor through the underground tunnel", "Plane of Valor");

        plane = "Bastion of Thunder";
        Step("bastion-karana", "Finish the Agnarr event and say \"I will follow the path of the Fallen.\" to Karana", "Bastion of Thunder", "Agnarr's Tower",
            "@Items: one set lets the whole raid up", "loot Blizzard Sphere|Blizzard Sphere: ice wing, uncommon", "loot Lightning Sphere|Lightning Sphere: fire wing, uncommon",
            "loot Sandstorm Sphere|Sandstorm Sphere: earth wing, uncommon", "loot Tornado Sphere|Tornado Sphere: air wing, uncommon",
            "loot Unadorned Symbol of Torden|Unadorned Symbol of Torden: always on Auliffe Chaoswind, Brynju Thunderclap, Eindride Icestorm and Kuanbyr Hailstorm; one is enough",
            "combine Combine the four spheres in the Unadorned Symbol|Symbol of Torden",
            "@Karana, after the event|Karana|Karana|Bastion of Thunder", "hail", "say I will follow the path of the Fallen.");

        plane = "Halls of Honor";
        Step("honor-trydan", "Finish the northeast trial (dragon) and hail Trydan Faye", "Halls of Honor", "", "@Trydan Faye|Trydan Faye|Trydan|Honor", "hail");
        Step("honor-rhaliq", "Finish the northwest trial (villagers) and hail Rhaliq Trell", "Halls of Honor", "", "@Rhaliq Trell|Rhaliq Trell|Rhaliq|Honor", "hail");
        Step("honor-alekson", "Finish the southeast trial (one villager) and hail Alekson Garn", "Halls of Honor", "", "@Alekson Garn|Alekson Garn|Alekson|Honor", "hail");
        Step("honor-marr", "Kill Lord Mithaniel Marr and " + Projection, "Temple of Marr", "", Hail("Temple of Marr"));

        plane = "Plane of Knowledge";
        Step("knowledge-maelin", "Say \"what lore\" to Grand Librarian Maelin, after Karana and Marr", "Plane of Knowledge", "", "@Grand Librarian Maelin, in the library|Grand Librarian Maelin|Grand Librarian|Knowledge", "hail", "say what lore", "say what information");

        plane = "Plane of Tactics";
        Step("tactics-vallon", "Kill Vallon Zek and " + Projection, "Drunder", "", Hail("Drunder"));
        Step("tactics-tallon", "Kill Tallon Zek and " + Projection, "Drunder", "", Hail("Drunder"));
        Step("tactics-rallos", "Kill Rallos Zek and " + Projection, "Drunder", "", Hail("Drunder"));

        plane = "Solusek Ro's Tower";
        Step("solusek-miak", "Say \"portal's destination\" to Miak the Searedsoul", Tranquility, "", "@Miak the Searedsoul, outside Plane of Fire|Miak the Searedsoul|Miak|Tranquility", "hail", "say Plane of Fire.", "say your demise.", "say portal's destination");
        foreach ((string id, string boss) in new[] { ("xuzl", "Xuzl"), ("arlyxir", "Arlyxir"), ("jiva", "Jiva"), ("rizlona", "Rizlona"), ("dresolik", "The Protector of Dresolik") })
        {
            Step("solusek-" + id, $"Kill {boss} and click through the stone", "Solusek Ro's Tower");
        }

        Step("solusek-ro", "Kill Solusek Ro and " + Projection, "Solusek Ro's Tower", "", Hail("Solusek Ro"));
        Step("solusek-fire", "Drop into the lava pit to enter Plane of Fire", "Solusek Ro's Tower");

        plane = "Elemental Planes";
        Step("fire-fennin", "Kill Fennin Ro and " + Projection + ": Globe of Dancing Flame", "Plane of Fire", "", Hail("Doomfire"));
        Step("air-xegony", "Kill Xegony and " + Projection + ": Amorphous Cloud of Air", "Plane of Air", "Wind Etched Key",
            "@Sarhya the Dawnbreeze: you need the elemental flags|Sarhya the Dawnbreeze|Sarhya|Eryslai", "say Plane of Air", "note She gives you the Pouch of Swirling Winds. One key takes the whole raid up",
            "@Items", "loot Mystical Essence of Wind|Mystical Essence of Wind: Avatar of Wind, after the stormrider ring", "loot Mystical Essence of Smoke|Mystical Essence of Smoke: Avatar of Smoke, after the elemental ring",
            "loot Mystical Essence of Mist|Mystical Essence of Mist: Avatar of Mist, after the phoenix ring", "loot Mystical Essence of Dust|Mystical Essence of Dust: Avatar of Dust, after the spider ring",
            "combine Combine the four essences in the pouch|Wind Etched Key",
            "@A planar projection, after Xegony|a planar projection||Eryslai", "hail");
        Step("water-coirnav", "Kill Coirnav and " + Projection + ": Sphere of Coalesced Water", "Plane of Water", "", Hail("Coirnav"));
        Step("earth-arbitor", "Finish the four rings, kill A Mystical Arbitor of Earth and " + Projection + ": Passkey of the Twelve", "Plane of Earth", "",
            "@A planar projection, after the kill|a planar projection||Vegarlson", "hail", "note The passkey goes on your key ring and opens the door to the Rathe Council");
        Step("earth-rathe", "Kill the Rathe Council and " + Projection + ": Mound of Living Stone", "Stronghold of the Twelve", "", Hail("Ragrax"));

        plane = "Plane of Time";
        Step("time-quintessence", "Combine the four elemental items in an Odylic Vial: Quintessence of Elements", "Anywhere", "Odylic Vial (Pottery)",
            "@Glazes, in a Glaze Mortar (trivial 15)", "combine Aqua Glaze: Glaze Lacquer, Emerald Colored Mephit Scales, Oil of a Frog|Aqua Glaze", "combine Earthen Glaze: Glaze Lacquer, Liquefied Earth, Shattered Crystal|Earthen Glaze",
            "combine Magma Glaze: Glaze Lacquer, Fiery Granite, Solidified Magma|Magma Glaze", "combine Windy Glaze: Glaze Lacquer, Alabaster Beak, Ivory Stormrider Canine|Windy Glaze",
            "combine Multielement Glaze: the four glazes|Multielement Glaze",
            "@Vial", "combine Unfired Medium Container, on a Pottery Wheel (trivial 36): Block of Clay, Medium Jar Sketch, Water Flask|Unfired Medium Container",
            "combine Odylic Vial, in a Tanaan Kiln (trivial 15): 2 High Quality Firing Sheet, Multielement Glaze, Unfired Medium Container|Odylic Vial",
            "@Quintessence", "combine Combine the Globe of Dancing Flame, Amorphous Cloud of Air, Sphere of Coalesced Water and Mound of Living Stone in the vial|Quintessence of Elements");
        return steps;
    }

    /// <summary>Stands for the mark of any of the Plane of Justice's trials.</summary>
    public const string AnyMark = "Mark of ";

    /// <summary>Is this dropped item the one a line names? The trials' marks only count in the Plane of Justice.</summary>
    public static bool IsItem(string wanted, string item, string zone) => wanted == AnyMark
        ? item.StartsWith(AnyMark, StringComparison.OrdinalIgnoreCase) && zone.Contains("Justice", StringComparison.OrdinalIgnoreCase)
        : item.Equals(wanted, StringComparison.OrdinalIgnoreCase);

    /// <summary>What mobs drop for the glazes of the Odylic Vial.</summary>
    private static readonly string[] GlazeDrops =
    {
        "Emerald Colored Mephit Scales", "Oil of a Frog", "Liquefied Earth", "Shattered Crystal", "Fiery Granite", "Solidified Magma", "Alabaster Beak", "Ivory Stormrider Canine",
    };

    internal static IReadOnlyList<PopWords> Split(PopLine line)
    {
        var found = new List<(int At, string Text, string Item)>();
        void Look(string text, string item)
        {
            int at = line.Text.IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
            {
                found.Add((at, text, item));
            }
        }

        if (line.Kind == PopLineKind.Loot)
        {
            Look(line.Match[0] == AnyMark.Trim() ? "mark" : line.Match[0], line.Match[0] == AnyMark.Trim() ? AnyMark : line.Match[0]);
        }
        else if (line.Kind == PopLineKind.Combine)
        {
            foreach (string item in GlazeDrops)
            {
                Look(item, item);
            }
        }

        var words = new List<PopWords>();
        int from = 0;
        foreach ((int at, string text, string item) in found.OrderBy(f => f.At))
        {
            if (at > from)
            {
                words.Add(new PopWords(line.Text[from..at]));
            }

            words.Add(new PopWords(text, item));
            from = at + text.Length;
        }

        if (from < line.Text.Length)
        {
            words.Add(new PopWords(line.Text[from..]));
        }

        return words;
    }

    private static string[] Hail(string zone) => new[] { "@A planar projection, after the kill|a planar projection||" + zone, "hail" };

    private static List<PopSection> Sections(string id, string[] script)
    {
        var sections = new List<PopSection>();
        List<PopLine> lines = new();
        int number = 0;
        foreach (string entry in script)
        {
            if (entry[0] == '@')
            {
                string[] head = entry[1..].Split('|');
                lines = new List<PopLine>();
                sections.Add(new PopSection(head[0], head.ElementAtOrDefault(2) ?? string.Empty, head.ElementAtOrDefault(3) ?? string.Empty, lines) { NpcName = head.ElementAtOrDefault(1) ?? string.Empty });
                continue;
            }

            string kind = entry.Split(' ')[0];
            string[] parts = entry[kind.Length..].TrimStart().Split('|');
            string key = id + ":" + ++number;
            lines.Add(kind switch
            {
                "hail" => new PopLine(key, PopLineKind.Hail, "Hail", new[] { "Hail, " + sections[^1].NpcName }),
                "say" or "say?" => new PopLine(key, PopLineKind.Say, $"Say \"{parts[0]}\"", new[] { parts[0] }, MayBeSilent: kind == "say?"),
                "loot" => new PopLine(key, PopLineKind.Loot, parts.Length > 1 ? parts[1] : parts[0], new[] { parts[0] }, parts.ElementAtOrDefault(2) ?? string.Empty),
                "give" => new PopLine(key, PopLineKind.Give, parts[0], parts[1].Split(';')),
                "combine" => new PopLine(key, PopLineKind.Combine, parts[0], new[] { parts[1] }),
                _ => new PopLine(key, PopLineKind.Note, parts[0], Array.Empty<string>()),
            });
        }

        return sections;
    }

    // ───────────────────────── reading log lines ─────────────────────────

    private static readonly string[] NpcStarts = Steps.SelectMany(s => s.Sections).Select(s => s.Npc).Where(n => n.Length > 0)
        .Concat(new[] { "The drunken stupor that Askr", "The mystical medallion given to you by Askr", "Milyk Fuirstel's thoughts", "The Planar Projection's thoughts" })
        .Distinct(StringComparer.Ordinal).ToArray();

    private static readonly string NpcFirst = new(NpcStarts.Select(n => n[0]).Distinct().ToArray());

    private static readonly string[] Trials = { "honor-trydan", "honor-rhaliq", "honor-alekson" };
    private static readonly string[] Marr = { "honor-marr", "honor-trydan", "honor-rhaliq", "honor-alekson" };
    private static readonly string[] Zeks = { "innovation-test", "innovation-behemoth", "tactics-vallon", "tactics-tallon" };
    private static readonly string[] History = Marr.Concat(new[] { "storms-askr", "bastion-karana", "knowledge-maelin" }).ToArray();
    private static readonly string[] Elements = History.Concat(Zeks).Concat(new[] { "tactics-rallos", "torment-go", "torment-keeper", "torment-saryrn", PopNext.Machine }).ToArray();
    private static readonly string[] SolusekRo = { "solusek-miak", "solusek-xuzl", "solusek-arlyxir", "solusek-jiva", "solusek-rizlona", "solusek-dresolik", "solusek-ro" };

    /// <summary>
    /// What Seer Mal Nae`Shi lists for "Guide my meditation.", and the steps each line proves: its own and the ones it can't be had without.
    /// Lines for a flag that came out of order only prove that one.
    /// </summary>
    private static readonly (string Start, string[] Steps)[] SeerLines =
    {
        ("The evidence of Mavuin is the only thing", new[] { "justice-info" }),
        ("Having endured the trials, the Tribunal", new[] { "justice-info", "justice-tribunal" }),
        ("Mavuin is grateful to you for taking his case", new[] { "justice-info", "justice-mark", "justice-tribunal", "justice-done" }),
        ("Adler Fuirstel wishes you to obtain the Ward", new[] { "disease-ward" }),
        ("Alder Fuirstel wishes you to obtain the Ward", new[] { "disease-ward" }),
        ("For a moment you pause, sticking your hand into your pocket", new[] { "disease-grummus" }),
        ("Grummus has been destroyed, about his corpse", new[] { "disease-ward", "disease-grummus" }),
        ("Now that Grummus has been destroyed, the entrance", new[] { "disease-ward", "disease-grummus", "decay-ward" }),
        ("Thelin being tormented by the imagery of", new[] { "nightmare-adroha" }),
        ("Thelin has completed his pact with", new[] { "nightmare-adroha", "nightmare-maze" }),
        ("Terris still haunts your nightmares", new[] { "nightmare-terris" }),
        ("Terris-Thule still haunts your nightmares", new[] { "nightmare-terris" }),
        ("Terris-Thule's grasp over Thelin has been released", new[] { "nightmare-adroha", "nightmare-maze", "nightmare-terris" }),
        ("Terris Thule's grasp over Thelin has been released", new[] { "nightmare-adroha", "nightmare-maze", "nightmare-terris" }),
        ("Saved from a world of eternal nightmares, Thelin", new[] { "nightmare-adroha", "nightmare-maze", "nightmare-terris", "nightmare-elder" }),
        ("You remember Nitram's words", new[] { PopNext.Factory }),
        ("Giwin would like you to find him in Drunder", new[] { "innovation-test", "innovation-behemoth" }),
        ("You have defeated Aerin`Dar but have yet to learn", new[] { "valor-aerindar" }),
        ("You have bested Aerin`Dar and proven yourself", new[] { "valor-aerindar" }),
        ("You have shown your prowess in battle to Askr", Array.Empty<string>()), // halfway through his quest
        ("You have obtained the Talisman of Thunderous Foyer from Askr", new[] { "storms-askr" }),
        ("Milyk has been saved from certain death, but", new[] { "disease-ward", "disease-grummus", "decay-ward" }),
        ("Bertoxxulous has been slain, the curse", new[] { "disease-ward", "disease-grummus", "decay-ward", "decay-bertoxxulous" }),
        ("Bertoxxulous has been slain. The curse", new[] { "disease-ward", "disease-grummus", "decay-ward", "decay-bertoxxulous" }),
        ("As you recall your memory of your battle against the Plaguebringer", new[] { "decay-bertoxxulous" }),
        ("Saved from certain doom, Milyk", new[] { "disease-ward", "disease-grummus", "decay-ward", "decay-bertoxxulous", "decay-elder" }),
        ("Tylis is being tortured by Saryrn", new[] { "torment-go" }),
        ("Although it was kind of you to help him, Tylis", new[] { "torment-keeper" }),
        ("Tylis has been removed from his agony", new[] { "torment-go", "torment-keeper" }),
        ("You attempt to recall your defeat of Saryrn", new[] { "torment-saryrn" }),
        ("You feel the searing pain of torment as half", new[] { "torment-go", "torment-keeper", "torment-saryrn" }),
        ("Saryrn been destroyed", new[] { "torment-go", "torment-keeper", "torment-saryrn", "torment-fahlia", "torment-tylis" }),
        ("Saryrn has been destroyed", new[] { "torment-go", "torment-keeper", "torment-saryrn", "torment-fahlia", "torment-tylis" }),
        ("Vallon fell before you", new[] { "tactics-vallon" }),
        ("The pack of notes from Vallon", new[] { "innovation-test", "innovation-behemoth", "tactics-vallon" }),
        ("Tallon fell before you", new[] { "tactics-tallon" }),
        ("The pack of notes from Tallon", new[] { "innovation-test", "innovation-behemoth", "tactics-tallon" }),
        ("The parchments of Rallos", Zeks.Append("tactics-rallos").ToArray()),
        ("Your heart beat speeds as you recall the Warlord", new[] { "tactics-rallos" }),
        ("Your heartbeat speeds as you recall the Warlord", new[] { "tactics-rallos" }),
        ("You recall meeting with Karana, but", new[] { "bastion-karana" }),
        ("The information obtained from Karana", new[] { "storms-askr", "bastion-karana" }),
        ("As you think back to your meeting with Karana", new[] { "storms-askr", "bastion-karana" }),
        ("You have beaten Rydda`Dar in the first of Honor", new[] { "honor-trydan" }),
        ("You have saved the villagers in the second of Honor", new[] { "honor-rhaliq" }),
        ("You have defeated the nomads in the third of Honor", new[] { "honor-alekson" }),
        ("You have completed all of Honor's Trials", Trials),
        ("An image of Mithaniel flashes before you", new[] { "honor-marr" }),
        ("The information obtained from Mithaniel", Marr),
        ("Mithaniel has been bested", Marr),
        ("The History translated for you", History),
        ("The Cipher of the Divine Language", Marr.Concat(new[] { "torment-go", "torment-keeper", "torment-saryrn", PopNext.Cipher }).ToArray()),
        ("The words of Maelin echo in your mind", Marr.Concat(Zeks).Concat(new[] { "torment-go", "torment-keeper", "torment-saryrn" }).ToArray()),
        ("The portal into the Plane of Fire has been altered", new[] { "solusek-miak" }),
        ("Arlyxir's wealth of knowledge", new[] { "solusek-arlyxir" }),
        ("Jiva's strength fills", new[] { "solusek-jiva" }),
        ("The power of Dresolik surges", new[] { "solusek-dresolik" }),
        ("Xuzl's arcane wisdom", new[] { "solusek-xuzl" }),
        ("Rizlona's song slips", new[] { "solusek-rizlona" }),
        ("Besting the Burning Prince", SolusekRo),
        ("Learning of Zebuxoruk's fate", Elements),
        ("The true route to the Plane of Fire", SolusekRo.Concat(Zeks).Concat(new[] { "tactics-rallos", PopNext.Fire }).ToArray()),
        ("Your soul has formed a bond with the Plane of Time", new[] { PopNext.Time }),
    };

    private static readonly Dictionary<char, (string Start, string[] Steps)[]> SeerByLetter = SeerLines.GroupBy(l => l.Start[0]).ToDictionary(g => g.Key, g => g.ToArray());

    /// <summary>The steps a line of the seer's list says are done (empty for one that proves none), or null for any other line.</summary>
    internal static string[]? SeerSteps(string text)
    {
        if (text.Length < 20 || !SeerByLetter.TryGetValue(text[0], out (string Start, string[] Steps)[]? lines))
        {
            return null;
        }

        foreach ((string start, string[] steps) in lines)
        {
            if (text.StartsWith(start, StringComparison.OrdinalIgnoreCase))
            {
                return steps;
            }
        }

        return null;
    }

    /// <summary>True for a line the checklist reads besides the ones the progress store already does (a cheap test).</summary>
    public static bool Wanted(string text)
    {
        if (text.Length < 12)
        {
            return false;
        }

        if (text[0] == 'Y')
        {
            return text.StartsWith("You say, '", StringComparison.Ordinal) || text.StartsWith("You offered ", StringComparison.Ordinal)
                || text.StartsWith("You have entered ", StringComparison.Ordinal) || text.StartsWith("You recognize the ", StringComparison.Ordinal)
                || SeerSteps(text) is not null;
        }

        return text.StartsWith("An ethereal mist descends", StringComparison.Ordinal) || NpcOf(text) is not null || SeerSteps(text) is not null;
    }

    /// <summary>The NPC of the checklist whose words or emote this line is ("Askr"), or null. Its fights, /con and tracking lines don't count.</summary>
    internal static string? NpcOf(string text)
    {
        if (!NpcFirst.Contains(text[0]) || !text.Contains(" '", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (string start in NpcStarts)
        {
            if (text.StartsWith(start, StringComparison.Ordinal))
            {
                return start.EndsWith("Askr", StringComparison.Ordinal) ? "Askr" : start;
            }
        }

        return null;
    }

    /// <summary>Letters and digits only, lower case: "Aerin'Dar", "Aerin`Dar" and "aerindar" are the same.</summary>
    internal static string Squash(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Whether what was said means a phrase: it is in there, or it is the phrase with a small typo or its end cut off.</summary>
    internal static bool Means(string saidSquashed, string phrase)
    {
        string want = Squash(phrase);
        return saidSquashed.Contains(want, StringComparison.Ordinal)
            || (saidSquashed.Length >= 6 && want.StartsWith(saidSquashed, StringComparison.Ordinal))
            || (want.Length >= 8 && Math.Abs(want.Length - saidSquashed.Length) <= 2 && Distance(saidSquashed, want) <= 2);
    }

    private static int Distance(string a, string b)
    {
        int[] row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                corner = row[j];
                row[j] = cost;
            }
        }

        return row[b.Length];
    }
}
