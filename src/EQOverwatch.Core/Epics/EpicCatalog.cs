using System.Text.Json;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Epics;

/// <summary>A mob an epic item drops from, and its zone.</summary>
public sealed record EpicDrop(string Mob, string Zone);

/// <summary>
/// One step of an epic quest: what to do, the NPC, zone and /loc when known, the item the step gets (empty when it gets none) and the
/// mobs that item drops from.
/// </summary>
public sealed record EpicStep(string Id, int Number, string Text, string Npc, string Zone, string Loc, string Item, IReadOnlyList<EpicDrop> Drops)
{
    public bool HasItem => Item.Length > 0;

    /// <summary>True for a step that only says to farm an item before starting ("Pre-farm 8x Dragorn Blood ...").</summary>
    public bool IsPreFarm => Text.StartsWith("Pre-farm", StringComparison.OrdinalIgnoreCase);

    /// <summary>How many of <see cref="Item"/> the step needs: the "8x" in its text, else 1.</summary>
    public int Count { get; init; } = 1;
}

/// <summary>One stage of a class's epic: "1.0", "1.5 pre-quest", "1.5" or "2.0", with the item it ends in.</summary>
public sealed record EpicStage(string Name, string Reward, IReadOnlyList<EpicStep> Steps);

/// <summary>A class's epic quests, stage by stage.</summary>
public sealed record EpicQuest(string Class, IReadOnlyList<EpicStage> Stages);

/// <summary>The epic quests of all 16 classes, shipped with the app.</summary>
public static partial class EpicCatalog
{
    private static readonly Lazy<IReadOnlyList<EpicQuest>> Quests = new(Load);
    private static readonly Lazy<HashSet<string>> Items = new(() =>
        new HashSet<string>(
            Quests.Value.SelectMany(q => q.Stages).SelectMany(s => s.Steps).Where(s => s.HasItem).Select(s => s.Item)
                .Concat(Quests.Value.SelectMany(q => q.Stages).Select(s => s.Reward).Where(r => r.Length > 0)),
            StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<EpicQuest> All => Quests.Value;

    /// <summary>The class names, A to Z.</summary>
    public static IReadOnlyList<string> Classes => Quests.Value.Select(q => q.Class).ToList();

    /// <summary>The epic of a class ("Shadow Knight", "Shadowknight" and "shadow knight" all work), or null.</summary>
    public static EpicQuest? For(string? className)
    {
        string wanted = Squash(className);
        return wanted.Length == 0 ? null : Quests.Value.FirstOrDefault(q => Squash(q.Class) == wanted);
    }

    /// <summary>True when some epic step gets this item, or it is a stage's epic.</summary>
    public static bool IsEpicItem(string item) => Items.Value.Contains(item);

    // "--You have looted a Heart of Frost from a goblin wizard's corpse.--", "--You have looted 2 Crushed Nephrite from ...--"
    [GeneratedRegex(@"^--You have looted (?:\(via [^)]*\) )?(?:(?<count>\d+) |an? |some |the )?(?<item>.+?) from .+\.--$", RegexOptions.CultureInvariant)]
    private static partial Regex LootedRegex();

    // "You have scrounged up a Rose of Firiona."
    [GeneratedRegex(@"^You have scrounged up (?:an? |some )?(?<item>.+?)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex ForagedRegex();

    /// <summary>The item and count a "You have looted" or "You have scrounged up" line got, or null.</summary>
    public static (string Item, int Count)? Gained(string message)
    {
        Match m = message.StartsWith("--You have looted ", StringComparison.Ordinal) ? LootedRegex().Match(message)
            : message.StartsWith("You have scrounged up ", StringComparison.Ordinal) ? ForagedRegex().Match(message)
            : Match.Empty;
        if (!m.Success)
        {
            return null;
        }

        int count = m.Groups["count"].Success && int.TryParse(m.Groups["count"].Value, out int n) && n > 0 ? n : 1;
        return (m.Groups["item"].Value.Trim(), count);
    }

    // "Pre-farm 8x Dragorn Blood from ...", "Collect 4x Crushed Topaz"
    [GeneratedRegex(@"\b(?<n>\d+)x (?<item>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CountRegex();

    private static string Squash(string? name) =>
        new string((name ?? string.Empty).Where(char.IsLetter).ToArray()).ToLowerInvariant();

    private static IReadOnlyList<EpicQuest> Load()
    {
        using Stream? stream = typeof(EpicCatalog).Assembly.GetManifestResourceStream("EQOverwatch.Core.Epics.Epics.json");
        if (stream is null)
        {
            return Array.Empty<EpicQuest>();
        }

        using JsonDocument doc = JsonDocument.Parse(stream);
        var quests = new List<EpicQuest>();
        foreach (JsonElement q in doc.RootElement.EnumerateArray())
        {
            var stages = new List<EpicStage>();
            foreach (JsonElement s in q.GetProperty("stages").EnumerateArray())
            {
                string stage = s.GetProperty("stage").GetString() ?? string.Empty;
                var steps = new List<EpicStep>();
                foreach (JsonElement st in s.GetProperty("steps").EnumerateArray())
                {
                    var drops = new List<EpicDrop>();
                    if (st.TryGetProperty("d", out JsonElement d))
                    {
                        foreach (JsonElement pair in d.EnumerateArray())
                        {
                            drops.Add(new EpicDrop(pair[0].GetString() ?? string.Empty, pair[1].GetString() ?? string.Empty));
                        }
                    }

                    int number = steps.Count + 1;
                    string text = Text(st, "t"), item = Text(st, "i");
                    Match many = item.Length > 0 ? CountRegex().Match(text) : Match.Empty;
                    int count = many.Success && many.Groups["item"].Value.Trim().StartsWith(item, StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(many.Groups["n"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int c) && c > 1 ? c : 1;
                    steps.Add(new EpicStep(stage + "#" + number, number, text, Text(st, "n"), Text(st, "z"), Text(st, "l"), item, drops) { Count = count });
                }

                stages.Add(new EpicStage(stage, s.GetProperty("reward").GetString() ?? string.Empty, steps));
            }

            quests.Add(new EpicQuest(q.GetProperty("class").GetString() ?? string.Empty, stages));
        }

        return quests;

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) ? v.GetString() ?? string.Empty : string.Empty;
    }
}

/// <summary>Why a step shows as done.</summary>
public enum EpicTick
{
    None,
    Hand,
    Looted,
    Inventory,

    /// <summary>The character has this stage's epic, or a later one.</summary>
    Epic,
}

/// <summary>
/// An item to farm for a stage, with every step that gets it: how many the stage needs, how many the character has had (looted,
/// foraged or in its inventory), the mobs it drops from and whether all its steps are done.
/// </summary>
public sealed record EpicFarmItem(string Item, int Need, int Have, IReadOnlyList<EpicDrop> Drops, bool Done, IReadOnlyList<EpicStep> Steps);

/// <summary>A step and whether it is done, and why.</summary>
public sealed record EpicStepState(EpicStep Step, EpicTick Tick)
{
    public bool Done => Tick != EpicTick.None;
}

public static class EpicProgress
{
    /// <summary>
    /// Which steps of <paramref name="stage"/> are done. A tick or untick by hand wins; otherwise a step that gets an item is done when
    /// the character has had that item: each copy looted, foraged or seen in its inventory ticks one step that gets it, first step first.
    /// </summary>
    public static IReadOnlyList<EpicStepState> Of(
        EpicQuest quest, IReadOnlyDictionary<string, int> looted, IReadOnlyDictionary<string, int> seen, IReadOnlyDictionary<string, bool> hand)
    {
        int held = -1;
        for (int i = 0; i < quest.Stages.Count; i++)
        {
            string reward = quest.Stages[i].Reward;
            if (reward.Length > 0 && (looted.GetValueOrDefault(reward) > 0 || seen.GetValueOrDefault(reward) > 0))
            {
                held = i;
            }
        }

        var left = new Dictionary<string, (int Looted, int Seen)>(StringComparer.OrdinalIgnoreCase);
        var result = new List<EpicStepState>();
        for (int i = 0; i < quest.Stages.Count; i++)
        {
            foreach (EpicStep step in quest.Stages[i].Steps)
            {
                EpicTick tick = EpicTick.None;
                if (step.HasItem)
                {
                    if (!left.TryGetValue(step.Item, out (int Looted, int Seen) have))
                    {
                        have = (looted.GetValueOrDefault(step.Item), seen.GetValueOrDefault(step.Item));
                    }

                    if (have.Looted >= step.Count)
                    {
                        tick = EpicTick.Looted;
                        have = (have.Looted - step.Count, have.Seen - step.Count);
                    }
                    else if (have.Seen >= step.Count)
                    {
                        tick = EpicTick.Inventory;
                        have = (have.Looted - step.Count, have.Seen - step.Count);
                    }

                    left[step.Item] = have;
                }

                if (i <= held)
                {
                    tick = EpicTick.Epic;
                }

                if (hand.TryGetValue(Key(quest, step), out bool on))
                {
                    tick = on ? EpicTick.Hand : EpicTick.None;
                }

                result.Add(new EpicStepState(step, tick));
            }
        }

        return result;
    }

    /// <summary>
    /// The items to farm for <paramref name="stage"/>: every item a step gets that drops from mobs, and the "Pre-farm" steps. Items not
    /// done yet come first.
    /// </summary>
    public static IReadOnlyList<EpicFarmItem> Farm(
        EpicStage stage, IReadOnlyList<EpicStepState> states, IReadOnlyDictionary<string, int> looted, IReadOnlyDictionary<string, int> seen)
    {
        var byId = states.ToDictionary(s => s.Step.Id);
        return stage.Steps
            .Where(s => s.HasItem && (s.Drops.Count > 0 || s.IsPreFarm))
            .GroupBy(s => s.Item, StringComparer.OrdinalIgnoreCase)
            .Select(g => new EpicFarmItem(
                g.First().Item,
                g.Sum(s => s.Count),
                Math.Max(looted.GetValueOrDefault(g.Key), seen.GetValueOrDefault(g.Key)),
                g.SelectMany(s => s.Drops).Distinct().ToList(),
                g.All(s => byId.TryGetValue(s.Id, out EpicStepState? st) && st.Done),
                g.ToList()))
            .OrderBy(f => f.Done)
            .ToList();
    }

    /// <summary>The key a step's hand tick is saved under: "Warrior|1.5#12".</summary>
    public static string Key(EpicQuest quest, EpicStep step) => quest.Class + "|" + step.Id;
}
