using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Spells;

namespace EQOverwatch.App.ViewModels;

// The spells a character can scribe at its level: listed at the top of Missing Spells, and on the Tells overlay for 30 seconds when
// one of your characters levels. A spell shows when it is not in the character's spellbook and is out on its server (the same rule as
// Missing Spells' "Only spells available" filter).
public sealed partial class MainViewModel
{
    /// <summary>Shows the new spells on the Tells overlay when one of your characters gains a level.</summary>
    [ObservableProperty]
    private bool _levelUpSpellsNotice = true;

    partial void OnLevelUpSpellsNoticeChanged(bool value) => SaveUnlessRestoring();

    /// <summary>The spells <paramref name="character"/> gets at <paramref name="level"/> and can have on its server, with where to get each.</summary>
    internal IReadOnlyList<(string Name, string Where)> NewSpellsAt(string character, string server, int level)
    {
        WatchedLogConfig? log = Logs.FirstOrDefault(l => l.CharacterName.Equals(character, StringComparison.OrdinalIgnoreCase)
                                                         && l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase));
        CharacterData? data = _characterData.All().FirstOrDefault(c => c.Name.Equals(character, StringComparison.OrdinalIgnoreCase)
            && (c.Server.Length == 0 || c.Server.Equals(server, StringComparison.OrdinalIgnoreCase)));
        int cls = ClassSpell.ClassIndex(log?.ClassName is { Length: > 0 } name ? name : data?.ClassCode);
        if (cls < 0 || level <= 0)
        {
            return Array.Empty<(string, string)>();
        }

        var have = new HashSet<string>((data?.Spellbook ?? new List<SpellListEntry>()).Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        IReadOnlyDictionary<string, SpellAvailability> known = SpellAvailabilityOn(server);
        int? current = SpellEras.ExpansionAt(server, DateTime.UtcNow);
        int? cap = EQOverwatch.Core.Tlp.TlpServers.Find(server)?.LevelCap(EQOverwatch.Core.Tlp.TlpServers.Today(DateTime.UtcNow));
        var result = new List<(string, string)>();
        foreach (string spell in _pipeline.Spells.Database.SpellsAt(cls, level).Where(s => !have.Contains(s)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            SpellAvailability? found = known.GetValueOrDefault(SpellEras.Key(spell));
            if (current is not null && (found is null || !CharacterDataViewModel.IsShown(found, level, filter: true, cap, onlyAvailable: true)))
            {
                continue;
            }

            string vendors = VendorsText(spell, server);
            string where = !vendors.StartsWith("No vendor", StringComparison.Ordinal)
                ? vendors.Split(Environment.NewLine)[0].Split(" · ")[0]
                : found?.SourceText(current) ?? string.Empty;
            result.Add((spell, where));
        }

        return result;
    }

    /// <summary>"New at level 52: Spell A (Merchant (Zone)) · Spell B (Quest)" for the character's current level, or empty.</summary>
    private string NewSpellsLineFor(string character, string server)
    {
        int level = Logs.FirstOrDefault(l => l.CharacterName.Equals(character, StringComparison.OrdinalIgnoreCase)
                                             && l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase))?.Level ?? 0;
        IReadOnlyList<(string Name, string Where)> spells = NewSpellsAt(character, server, level);
        return spells.Count == 0 ? string.Empty : $"New at level {level}: {Describe(spells)}";
    }

    private static string Describe(IReadOnlyList<(string Name, string Where)> spells) =>
        string.Join(" · ", spells.Select(s => s.Where.Length > 0 ? $"{s.Name} ({s.Where})" : s.Name));

    /// <summary>On a level-up of one of your characters: the new spells on the Tells overlay for 30 seconds.</summary>
    private void NoticeNewSpells(string character, int level, DateTime now)
    {
        if (!LevelUpSpellsNotice)
        {
            return;
        }

        string server = Logs.FirstOrDefault(l => l.CharacterName.Equals(character, StringComparison.OrdinalIgnoreCase))?.ServerName ?? string.Empty;
        IReadOnlyList<(string Name, string Where)> spells = NewSpellsAt(character, server, level);
        if (spells.Count > 0)
        {
            _pipeline.Notices.Add("spells", $"{character} {level.ToString(System.Globalization.CultureInfo.CurrentCulture)}: {Describe(spells)}", now);
        }
    }

}
