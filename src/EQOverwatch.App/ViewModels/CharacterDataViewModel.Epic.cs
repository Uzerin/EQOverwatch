using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Epics;

namespace EQOverwatch.App.ViewModels;

/// <summary>
/// Where the Epic tab gets a character's epic items: the ones its log saw looted or foraged, the most of each seen in its inventory
/// files, the steps ticked by hand, a way to tick one (null forgets the hand tick) and a way to note an inventory file's items.
/// </summary>
public sealed record EpicSource(
    Func<IReadOnlyDictionary<string, int>> Looted,
    Func<IReadOnlyDictionary<string, int>> Seen,
    Func<IReadOnlyDictionary<string, bool>> Hand,
    Action<string, bool?> SetHand,
    Action<IEnumerable<(string Item, int Count)>> NoteInventory);

/// <summary>A stage in the Epic tab's picker: "1.5 ✓" when done, with its progress.</summary>
public sealed record EpicStageView(string Name, string Label, string Reward, int Done, int Total)
{
    public bool IsDone => Total > 0 && Done == Total;

    public double Percent => Total == 0 ? 0 : 100.0 * Done / Total;

    public string Progress => $"{Done} / {Total}";
}

/// <summary>One step on the Epic tab, with its tick box.</summary>
public sealed partial class EpicStepView : ObservableObject
{
    private readonly Action<EpicStepView, bool> _ticked;
    private bool _loading;

    public EpicStepView(EpicStep step, string key, EpicTick tick, Action<EpicStepView, bool> ticked)
    {
        Step = step;
        Key = key;
        _ticked = ticked;
        _loading = true;
        IsDone = tick != EpicTick.None;
        _loading = false;
        Why = tick switch
        {
            EpicTick.Looted => "looted",
            EpicTick.Inventory => "in inventory",
            EpicTick.Hand => "ticked",
            _ => string.Empty,
        };
    }

    public EpicStep Step { get; }

    public string Key { get; }

    public int Number => Step.Number;

    public string Text => Step.Text;

    /// <summary>"Korbuk Brimblade · Dranik's Scar · /loc -1050, -1350", leaving out what is not known.</summary>
    public string Where => string.Join(" · ", new[] { Step.Npc, Step.Zone, Step.Loc.Length > 0 ? "/loc " + Step.Loc : string.Empty }.Where(s => s.Length > 0));

    public bool HasWhere => Where.Length > 0;

    public string Item => Step.Item;

    public bool HasItem => Step.HasItem;

    /// <summary>One line per mob the item drops from: "Lord Nagafen — Nagafen's Lair".</summary>
    public IReadOnlyList<string> Drops => Step.Drops.Select(d => d.Zone.Length > 0 ? $"{d.Mob} — {d.Zone}" : d.Mob).ToList();

    public bool HasDrops => Step.Drops.Count > 0;

    /// <summary>Why the step shows done: "looted", "in inventory" or "ticked".</summary>
    public string Why { get; }

    [ObservableProperty]
    private bool _isDone;

    partial void OnIsDoneChanged(bool value)
    {
        if (!_loading)
        {
            _ticked(this, value);
        }
    }
}

public sealed partial class CharacterDataViewModel
{
    public const int EpicTab = 13;

    private bool _epicClassPicked;
    private bool _loadingEpic;

    /// <summary>The classes the Epic tab can show.</summary>
    public IReadOnlyList<string> EpicClasses => EpicCatalog.Classes;

    [ObservableProperty]
    private string _epicClass = string.Empty;

    public ObservableCollection<EpicStageView> EpicStages { get; } = new();

    [ObservableProperty]
    private EpicStageView? _selectedEpicStage;

    public ObservableCollection<EpicStepView> EpicSteps { get; } = new();

    [ObservableProperty]
    private string _epicSummary = string.Empty;

    partial void OnEpicClassChanged(string value)
    {
        if (!_loadingEpic)
        {
            _epicClassPicked = true;
            LoadEpic(keepStage: false);
        }
    }

    partial void OnSelectedEpicStageChanged(EpicStageView? value)
    {
        if (!_loadingEpic)
        {
            LoadEpic(keepStage: true);
        }
    }

    /// <summary>Notes the character's own inventory file items as had (bags, bank and worn).</summary>
    private void NoteEpicInventory(CharacterData? data)
    {
        if (data is not null && _progress?.Epic is { } epic)
        {
            epic.NoteInventory(data.Inventory.Select(i => (i.Name, i.Count)));
        }
    }

    /// <summary>Fills the Epic tab: the class's stages (opening on the first one not done) and that stage's steps.</summary>
    private void LoadEpic(bool keepStage = true)
    {
        _loadingEpic = true;
        try
        {
            if (!_epicClassPicked)
            {
                string label = PersonaName.Length > 0 ? PersonaName : _classLabel();
                if (EQOverwatch.Core.Roster.EqClass.TryNormalize(label, out string cls) || EQOverwatch.Core.Roster.EqClass.TryNormalize(_store.Find(CharacterName, ServerName)?.ClassCode, out cls))
                {
                    EpicClass = cls;
                }
            }

            EpicQuest? quest = EpicCatalog.For(EpicClass);
            string? stageName = keepStage ? SelectedEpicStage?.Name : null;
            EpicStages.Clear();
            EpicSteps.Clear();
            if (quest is null)
            {
                SelectedEpicStage = null;
                EpicSummary = "Pick a class to see its epic.";
                return;
            }

            EpicSource? source = _progress?.Epic;
            IReadOnlyList<EpicStepState> states = EpicProgress.Of(
                quest,
                source?.Looted() ?? new Dictionary<string, int>(),
                source?.Seen() ?? new Dictionary<string, int>(),
                source?.Hand() ?? new Dictionary<string, bool>());
            var byId = states.ToDictionary(s => s.Step.Id);
            foreach (EpicStage stage in quest.Stages)
            {
                int done = stage.Steps.Count(s => byId[s.Id].Done);
                bool all = stage.Steps.Count > 0 && done == stage.Steps.Count;
                EpicStages.Add(new EpicStageView(stage.Name, all ? stage.Name + " ✓" : stage.Name, stage.Reward, done, stage.Steps.Count));
            }

            EpicStageView pick = EpicStages.FirstOrDefault(s => s.Name == stageName)
                ?? EpicStages.FirstOrDefault(s => !s.IsDone) ?? EpicStages[^1];
            SelectedEpicStage = pick;
            EpicStage shown = quest.Stages.First(s => s.Name == pick.Name);
            foreach (EpicStep step in shown.Steps)
            {
                EpicSteps.Add(new EpicStepView(step, EpicProgress.Key(quest, step), byId[step.Id].Tick, OnEpicTicked));
            }

            EpicSummary = $"{quest.Class} {pick.Name}" + (pick.Reward.Length > 0 ? $": {pick.Reward}" : string.Empty)
                + $" · {pick.Done.ToString(CultureInfo.CurrentCulture)} of {pick.Total.ToString(CultureInfo.CurrentCulture)} steps done";
        }
        finally
        {
            _loadingEpic = false;
        }
    }

    private void OnEpicTicked(EpicStepView step, bool on)
    {
        _progress?.Epic?.SetHand(step.Key, on);
        LoadEpic(keepStage: true);
    }
}
