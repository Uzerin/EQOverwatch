namespace EQOverwatch.Core.Characters;

/// <summary>An item found in someone's bags or banks, or in the shared bank.</summary>
public sealed record ItemHit(string Character, string Where, string Item, int Count);

/// <summary>A scroll that someone carries and another character still needs.</summary>
public sealed record ScrollPlanRow(string Spell, string HeldBy, string NeededBy);

/// <summary>A spell that a character is missing and no scroll for is carried by anyone on the server.</summary>
public sealed record ShoppingRow(int Level, string Spell, string NeededBy);

/// <summary>Looks across all of the characters whose <c>/outputfile</c> files have been read.</summary>
public static class CharacterPlanner
{
    private const string ScrollPrefix = "Spell: ";

    /// <summary>
    /// Every item whose name contains <paramref name="text"/> (case-insensitive) on any character, plus the shared banks.
    /// Items are listed once per character, shared bank items once per server (as character "Shared bank (server)").
    /// With <paramref name="server"/> only that server's characters and shared bank are searched.
    /// </summary>
    public static IReadOnlyList<ItemHit> FindItems(
        IEnumerable<CharacterData> characters, IEnumerable<SharedBankData> sharedBanks, string text, string? server = null)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(sharedBanks);

        string needle = (text ?? string.Empty).Trim();
        if (needle.Length == 0)
        {
            return Array.Empty<ItemHit>();
        }

        return Collect(characters, sharedBanks, name => name.Contains(needle, StringComparison.OrdinalIgnoreCase), server).Select(h => h.Hit).ToList();
    }

    /// <summary>Every item on every character and in every shared bank, with its server (for the phone page).</summary>
    public static IReadOnlyList<(string Server, ItemHit Hit)> AllItems(IEnumerable<CharacterData> characters, IEnumerable<SharedBankData> sharedBanks)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(sharedBanks);
        return Collect(characters, sharedBanks, _ => true, null).ToList();
    }

    private static IEnumerable<(string Server, ItemHit Hit)> Collect(
        IEnumerable<CharacterData> characters, IEnumerable<SharedBankData> sharedBanks, Func<string, bool> match, string? server)
    {
        if (!string.IsNullOrWhiteSpace(server))
        {
            characters = characters.Where(c => c.Server.Equals(server, StringComparison.OrdinalIgnoreCase));
            sharedBanks = sharedBanks.Where(b => b.Server.Equals(server, StringComparison.OrdinalIgnoreCase));
        }

        foreach (CharacterData character in characters.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            string who = character.FromPc.Length > 0 ? $"{character.Name} ({character.FromPc})" : character.Name;
            bool byPersona = character.Worn.Count > 0; // each persona's worn gear, then the bags and bank every persona shares
            foreach (InventoryItem item in character.Inventory.Where(i => match(i.Name) && !(byPersona && InventoryLayout.IsWornRow(i.Location))))
            {
                yield return (character.Server, new ItemHit(who, item.Where, item.Name, item.Count));
            }

            foreach ((string code, PersonaWorn worn) in character.Worn.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase))
            {
                string persona = Roster.EqClass.TryNormalize(code, out string name) ? name : code;
                foreach (InventoryItem item in worn.Rows.Where(i => !i.Name.Equals("Empty", StringComparison.OrdinalIgnoreCase) && match(i.Name)))
                {
                    yield return (character.Server, new ItemHit(who, $"Worn ({persona}) · {item.Where}", item.Name, item.Count));
                }
            }
        }

        foreach (SharedBankData bank in sharedBanks.OrderBy(b => b.Server, StringComparer.OrdinalIgnoreCase))
        {
            foreach (InventoryItem item in bank.Items.Where(i => match(i.Name)))
            {
                yield return (bank.Server, new ItemHit(bank.Label, item.Where, item.Name, item.Count));
            }
        }
    }

    /// <summary>
    /// For one server: which scrolls are carried by a character other than the one that needs them, and which missing spells have no
    /// scroll anywhere on the server (the shopping list). A character's own scroll counts as carried by that character.
    /// </summary>
    public static (IReadOnlyList<ScrollPlanRow> Scrolls, IReadOnlyList<ShoppingRow> Shopping) Plan(
        IEnumerable<CharacterData> characters, IEnumerable<SharedBankData> sharedBanks, string server)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(sharedBanks);

        List<CharacterData> onServer = characters
            .Where(c => c.Server.Equals(server, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // spell -> who carries a scroll of it, e.g. "Ream: General 2 · slot 3"
        var holders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void Add(string spell, string owner, InventoryItem item)
        {
            if (!holders.TryGetValue(spell, out List<string>? list))
            {
                holders[spell] = list = new List<string>();
            }

            list.Add($"{owner}: {item.Where}");
        }

        foreach (CharacterData character in onServer)
        {
            foreach (InventoryItem item in character.Inventory.Where(IsScroll))
            {
                Add(SpellOf(item), character.Name, item);
            }
        }

        foreach (SharedBankData shared in sharedBanks.Where(b => b.Server.Equals(server, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (InventoryItem item in shared.Items.Where(IsScroll))
            {
                Add(SpellOf(item), shared.Characters.Count > 0 ? $"Shared bank ({shared.Label})" : "Shared bank", item);
            }
        }

        // spell -> (level, who is missing it)
        var needs = new Dictionary<string, (int Level, List<string> Who)>(StringComparer.OrdinalIgnoreCase);
        foreach (CharacterData character in onServer)
        {
            foreach (SpellListEntry missing in character.Missing)
            {
                if (!needs.TryGetValue(missing.Name, out (int Level, List<string> Who) entry))
                {
                    needs[missing.Name] = entry = (missing.Level, new List<string>());
                }

                entry.Who.Add(character.Name);
            }
        }

        var scrolls = new List<ScrollPlanRow>();
        var shopping = new List<ShoppingRow>();
        foreach (KeyValuePair<string, (int Level, List<string> Who)> need in needs
                     .OrderByDescending(p => p.Value.Level).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            string neededBy = string.Join(", ", need.Value.Who);
            if (holders.TryGetValue(need.Key, out List<string>? held))
            {
                scrolls.Add(new ScrollPlanRow(need.Key, string.Join("; ", held), neededBy));
            }
            else
            {
                shopping.Add(new ShoppingRow(need.Value.Level, need.Key, neededBy));
            }
        }

        return (scrolls, shopping);
    }

    private static bool IsScroll(InventoryItem item) =>
        item.Name.StartsWith(ScrollPrefix, StringComparison.OrdinalIgnoreCase) && item.Name.Length > ScrollPrefix.Length;

    private static string SpellOf(InventoryItem item) => item.Name[ScrollPrefix.Length..].Trim();
}
