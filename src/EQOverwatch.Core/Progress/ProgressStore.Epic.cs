using EQOverwatch.Core.Epics;

namespace EQOverwatch.Core.Progress;

/// <summary>
/// Epic quest items: the ones a character's log saw it loot or forage (read again from the logs like the rest), and, kept whatever the
/// file format, the most copies of each seen in its /outputfile inventory and the steps ticked or unticked by hand.
/// </summary>
public sealed partial class ProgressStore
{
    private readonly Dictionary<string, EpicSaved> _epics = new(StringComparer.OrdinalIgnoreCase);

    private static bool WantedEpic(string message) =>
        message.StartsWith("--You have looted ", StringComparison.Ordinal) || message.StartsWith("You have scrounged up ", StringComparison.Ordinal);

    /// <summary>Counts an epic item a loot or forage line got. True when it counted.</summary>
    private static bool ReadEpic(CharacterState state, string text)
    {
        if (!WantedEpic(text) || EpicCatalog.Gained(text) is not { } got || !EpicCatalog.IsEpicItem(got.Item))
        {
            return false;
        }

        state.EpicLoot ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        state.EpicLoot[got.Item] = state.EpicLoot.GetValueOrDefault(got.Item) + got.Count;
        return true;
    }

    /// <summary>Epic items the character's log saw it loot or forage, with how many.</summary>
    public IReadOnlyDictionary<string, int> EpicLooted(string character, string server)
    {
        lock (_gate)
        {
            return _characters.TryGetValue(Key(character, server), out CharacterState? state) && state.EpicLoot is { } loot
                ? new Dictionary<string, int>(loot, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Epic items seen in the character's inventory files: the most copies seen at once.</summary>
    public IReadOnlyDictionary<string, int> EpicSeen(string character, string server)
    {
        lock (_gate)
        {
            return new Dictionary<string, int>(_epics.GetValueOrDefault(Key(character, server))?.Seen ?? new(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Steps ticked (true) or unticked (false) by hand, by <see cref="EpicProgress.Key"/>.</summary>
    public IReadOnlyDictionary<string, bool> EpicHand(string character, string server)
    {
        lock (_gate)
        {
            return new Dictionary<string, bool>(_epics.GetValueOrDefault(Key(character, server))?.Hand ?? new(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Ticks (true) or unticks (false) a step by hand; null forgets the hand choice.</summary>
    public void SetEpicHand(string character, string server, string stepKey, bool? on)
    {
        lock (_gate)
        {
            EpicSaved saved = EpicOf(Key(character, server));
            if (on is { } value)
            {
                saved.Hand[stepKey] = value;
            }
            else
            {
                saved.Hand.Remove(stepKey);
            }

            Changed();
        }
    }

    /// <summary>Notes the epic items in an inventory file (item and count per row). True when something new was seen.</summary>
    public bool NoteEpicInventory(string character, string server, IEnumerable<(string Item, int Count)> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach ((string item, int count) in rows)
        {
            if (EpicCatalog.IsEpicItem(item))
            {
                counts[item] = counts.GetValueOrDefault(item) + Math.Max(1, count);
            }
        }

        lock (_gate)
        {
            bool changed = false;
            foreach ((string item, int count) in counts)
            {
                EpicSaved saved = EpicOf(Key(character, server));
                if (saved.Seen.GetValueOrDefault(item) < count)
                {
                    saved.Seen[item] = count;
                    changed = true;
                }
            }

            if (changed)
            {
                Changed();
            }

            return changed;
        }
    }

    private EpicSaved EpicOf(string key)
    {
        if (!_epics.TryGetValue(key, out EpicSaved? saved))
        {
            _epics[key] = saved = new EpicSaved();
        }

        return saved;
    }

    private void LoadEpics(Dictionary<string, EpicSaved>? saved)
    {
        foreach ((string key, EpicSaved value) in saved ?? new())
        {
            _epics[key] = new EpicSaved
            {
                Seen = new Dictionary<string, int>(value.Seen ?? new(), StringComparer.OrdinalIgnoreCase),
                Hand = new Dictionary<string, bool>(value.Hand ?? new(), StringComparer.OrdinalIgnoreCase),
            };
        }
    }

    public sealed class EpicSaved
    {
        public Dictionary<string, int> Seen { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, bool> Hand { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
