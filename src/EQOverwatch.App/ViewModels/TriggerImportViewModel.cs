using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core;
using EQOverwatch.Core.Settings;
using EQOverwatch.Core.Sharing.Import;

namespace EQOverwatch.App.ViewModels;

/// <summary>A place on this PC another app keeps its triggers.</summary>
public sealed record TriggerImportSource(string Label, string Path, ForeignApp App);

/// <summary>A folder or a trigger in the import window's tree, with its tick box (a folder's is ticked when all of it is).</summary>
public sealed partial class TriggerImportNode : ObservableObject
{
    private bool _updating;

    public TriggerImportNode(string name, TriggerImportNode? parent, ForeignTrigger? trigger = null, bool duplicate = false)
    {
        Name = name;
        Parent = parent;
        Trigger = trigger;
        IsDuplicate = duplicate;
        _isChecked = !duplicate;
    }

    public string Name { get; }

    public TriggerImportNode? Parent { get; }

    public ForeignTrigger? Trigger { get; }

    public ObservableCollection<TriggerImportNode> Children { get; } = new();

    public bool IsFolder => Trigger is null;

    public bool IsDuplicate { get; }

    /// <summary>"12 triggers" for a folder; "timer 30s · text · speech" for a trigger.</summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>"Already in the app", "2 notes" or empty.</summary>
    public string Tag => IsDuplicate ? "already in the app" : Trigger is { Notes.Count: > 0 } t ? (t.Notes.Count == 1 ? "1 note" : $"{t.Notes.Count} notes") : string.Empty;

    public bool HasTag => Tag.Length > 0;

    /// <summary>The pattern and anything that could not be carried over, for the tooltip.</summary>
    public string? Tip => Trigger is { } t
        ? "Matches: " + t.Rule.Pattern + (t.Notes.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, t.Notes.Select(n => "• " + n)) : string.Empty)
        : null;

    [ObservableProperty]
    private bool? _isChecked;

    [ObservableProperty]
    private bool _isExpanded;

    partial void OnIsCheckedChanged(bool? value)
    {
        if (_updating)
        {
            return;
        }

        if (value is { } on)
        {
            foreach (TriggerImportNode child in Children)
            {
                child.SetFromParent(on);
            }
        }

        Parent?.Recount();
    }

    private void SetFromParent(bool on)
    {
        _updating = true;
        IsChecked = on;
        _updating = false;
        foreach (TriggerImportNode child in Children)
        {
            child.SetFromParent(on);
        }
    }

    /// <summary>Sets a folder's tick from its children: ticked, unticked or partly.</summary>
    internal void Recount()
    {
        bool? state = Children.Count == 0 ? IsChecked
            : Children.All(c => c.IsChecked == true) ? true
            : Children.All(c => c.IsChecked == false) ? false
            : null;
        _updating = true;
        IsChecked = state;
        _updating = false;
        Parent?.Recount();
    }

    public IEnumerable<TriggerImportNode> Triggers() =>
        Trigger is not null ? new[] { this } : Children.SelectMany(c => c.Triggers());
}

/// <summary>The Import triggers window: reads GINA, EQLogParser or NAG triggers and adds the ticked ones.</summary>
public sealed partial class TriggerImportViewModel : ObservableObject
{
    private readonly HashSet<string> _existing;
    private readonly Action<IReadOnlyList<TriggerRule>, string> _add;

    public TriggerImportViewModel(IEnumerable<TriggerRule> existing, Action<IReadOnlyList<TriggerRule>, string> add)
    {
        _existing = existing.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _add = add;
        foreach (TriggerImportSource source in FindSources())
        {
            Sources.Add(source);
        }

        Status = Sources.Count == 0
            ? "No GINA, EQLogParser or NAG triggers were found on this PC. Open a file one of them exported or shared."
            : "Pick where to import from.";
    }

    /// <summary>The other apps' trigger stores found on this PC.</summary>
    public ObservableCollection<TriggerImportSource> Sources { get; } = new();

    public ObservableCollection<TriggerImportNode> Tree { get; } = new();

    [ObservableProperty]
    private TriggerImportSource? _selectedSource;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _skipDuplicates = true;

    [ObservableProperty]
    private bool _copySounds = true;

    [ObservableProperty]
    private bool _importTurnedOff;

    public bool HasTree => Tree.Count > 0;

    /// <summary>Raised after the ticked triggers were added, so the window can close.</summary>
    public event Action? Done;

    public static IEnumerable<TriggerImportSource> FindSources()
    {
        if (File.Exists(GinaTriggerReader.DefaultConfigPath))
        {
            yield return new TriggerImportSource("GINA", GinaTriggerReader.DefaultConfigPath, ForeignApp.Gina);
        }

        if (File.Exists(EqlpTriggerReader.DefaultDatabasePath))
        {
            yield return new TriggerImportSource("EQLogParser", EqlpTriggerReader.DefaultDatabasePath, ForeignApp.EqLogParser);
        }

        if (File.Exists(NagTriggerReader.DefaultDatabasePath))
        {
            yield return new TriggerImportSource("NAG", NagTriggerReader.DefaultDatabasePath, ForeignApp.Nag);
        }
    }

    partial void OnSelectedSourceChanged(TriggerImportSource? value)
    {
        if (value is not null)
        {
            _ = LoadAsync(() => Read(value.App, value.Path));
        }
    }

    /// <summary>A file picked by hand: GINA .gtp or .xml, EQLogParser .tgf.gz or .db, NAG .json.</summary>
    public Task LoadFileAsync(string path)
    {
        SelectedSource = null;
        return LoadAsync(() => Read(AppOf(path), path));
    }

    /// <summary>Triggers already read, such as a share key someone posted in chat.</summary>
    public void Show(ForeignTriggerSet set) => Fill(set);

    private static ForeignApp AppOf(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name.EndsWith(".gtp", StringComparison.Ordinal) || name.EndsWith(".xml", StringComparison.Ordinal))
        {
            return ForeignApp.Gina;
        }

        if (name.EndsWith(".json", StringComparison.Ordinal))
        {
            // NAG's database and EQLogParser's plain export are both JSON: NAG's is an object with "triggers".
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int first = stream.ReadByte();
            while (first is ' ' or '\r' or '\n' or '\t' or 0xEF or 0xBB or 0xBF)
            {
                first = stream.ReadByte();
            }

            return first == '{' ? ForeignApp.Nag : ForeignApp.EqLogParser;
        }

        return ForeignApp.EqLogParser;
    }

    private static ForeignTriggerSet Read(ForeignApp app, string path) => app switch
    {
        ForeignApp.Gina => GinaTriggerReader.ReadFile(path),
        ForeignApp.Nag => NagTriggerReader.ReadFile(path),
        _ => EqlpTriggerReader.ReadFile(path),
    };

    private async Task LoadAsync(Func<ForeignTriggerSet> read)
    {
        IsBusy = true;
        Status = "Reading…";
        try
        {
            Fill(await Task.Run(read));
        }
        catch (Exception ex)
        {
            Tree.Clear();
            OnPropertyChanged(nameof(HasTree));
            Summary = string.Empty;
            Status = $"That file could not be read: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Fill(ForeignTriggerSet set)
    {
        Tree.Clear();
        var folders = new Dictionary<string, TriggerImportNode>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<TriggerImportNode>();
        foreach (ForeignTrigger t in set.Triggers)
        {
            // "GINA / Raids / Velious": the app name is left out of the tree.
            string[] path = t.Rule.Folder.Split(" / ").Skip(1).ToArray();
            TriggerImportNode? parent = null;
            string key = string.Empty;
            foreach (string part in path)
            {
                key += "/" + part;
                if (!folders.TryGetValue(key, out TriggerImportNode? folder))
                {
                    folder = new TriggerImportNode(part, parent);
                    (parent?.Children ?? (IList<TriggerImportNode>)roots).Add(folder);
                    folders[key] = folder;
                }

                parent = folder;
            }

            var node = new TriggerImportNode(t.Rule.Name, parent, t, _existing.Contains(Key(t.Rule))) { Detail = Describe(t.Rule) };
            (parent?.Children ?? (IList<TriggerImportNode>)roots).Add(node);
        }

        foreach (TriggerImportNode folder in folders.Values)
        {
            int count = folder.Triggers().Count();
            folder.Detail = count == 1 ? "1 trigger" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} triggers";
        }

        // Folders' ticks follow their triggers (duplicates start unticked), deepest first.
        foreach (TriggerImportNode folder in folders.Values.OrderByDescending(f => Depth(f)))
        {
            folder.Recount();
        }

        foreach (TriggerImportNode root in roots)
        {
            Tree.Add(root);
        }

        if (Tree.Count == 1)
        {
            Tree[0].IsExpanded = true;
        }

        OnPropertyChanged(nameof(HasTree));
        int duplicates = set.Triggers.Count(t => _existing.Contains(Key(t.Rule)));
        int notes = set.Triggers.Count(t => t.Notes.Count > 0);
        Summary = $"{set.Triggers.Count.ToString("N0", CultureInfo.CurrentCulture)} triggers in {folders.Count.ToString("N0", CultureInfo.CurrentCulture)} groups"
            + (duplicates > 0 ? $" · {duplicates.ToString("N0", CultureInfo.CurrentCulture)} already in the app" : string.Empty)
            + (notes > 0 ? $" · {notes.ToString("N0", CultureInfo.CurrentCulture)} with notes" : string.Empty)
            + (set.Skipped > 0 ? $" · {set.Skipped.ToString("N0", CultureInfo.CurrentCulture)} skipped (no usable pattern)" : string.Empty);
        Status = set.Triggers.Count == 0
            ? $"No triggers in {set.Source}."
            : $"From {set.Name} ({set.Source}). Tick what to import. Hover a trigger to see its pattern and any notes on what could not be carried over.";
    }

    private static int Depth(TriggerImportNode node)
    {
        int depth = 0;
        for (TriggerImportNode? p = node.Parent; p is not null; p = p.Parent)
        {
            depth++;
        }

        return depth;
    }

    private static string Describe(TriggerRule rule)
    {
        var parts = new List<string>();
        if (rule.TimerDurationSeconds > 0)
        {
            parts.Add("timer " + FormatSeconds(rule.TimerDurationSeconds));
        }

        if (rule.AlertTextTemplate.Length > 0)
        {
            parts.Add("text");
        }

        if (rule.AudioText.Length > 0)
        {
            parts.Add("speech");
        }

        parts.Add(rule.IsEnabled ? "on" : "off");
        return string.Join(" · ", parts);
    }

    private static string FormatSeconds(double seconds) =>
        seconds >= 60 && seconds % 60 == 0 ? $"{(seconds / 60).ToString(CultureInfo.CurrentCulture)}m" : $"{Math.Round(seconds, 1).ToString(CultureInfo.CurrentCulture)}s";

    private static string Key(TriggerRule rule) => rule.Name.Trim() + "\n" + rule.Pattern.Trim();

    [RelayCommand]
    private void Import()
    {
        var picked = Tree.SelectMany(n => n.Triggers()).Where(n => n.IsChecked == true && !(SkipDuplicates && n.IsDuplicate)).ToList();
        if (picked.Count == 0)
        {
            Status = "Tick at least one trigger to import.";
            return;
        }

        int soundsMissing = 0;
        var rules = new List<TriggerRule>(picked.Count);
        foreach (TriggerImportNode node in picked)
        {
            TriggerRule rule = node.Trigger!.Rule.Clone();
            rule.Id = Guid.NewGuid();
            if (ImportTurnedOff)
            {
                rule.IsEnabled = false;
            }

            if (CopySounds && node.Trigger.SoundFile.Length > 0)
            {
                if (CopySound(node.Trigger.SoundFile) is { } copied)
                {
                    rule.AudioFilePath = copied;
                }
                else
                {
                    soundsMissing++;
                }
            }

            rules.Add(rule);
        }

        string note = soundsMissing > 0
            ? $" {soundsMissing} sound file{(soundsMissing == 1 ? " was" : "s were")} not found or not .wav, so {(soundsMissing == 1 ? "that trigger uses" : "those use")} speech or text only."
            : string.Empty;
        _add(rules, note);
        Done?.Invoke();
    }

    /// <summary>Copies a .wav the other app played into our Sounds folder; null when it is missing or not a .wav.</summary>
    private static string? CopySound(string reference)
    {
        try
        {
            string? found = File.Exists(reference) ? reference
                : EqlpTriggerReader.SoundFolders().Select(f => Path.Combine(f, Path.GetFileName(reference))).FirstOrDefault(File.Exists);
            if (found is null || !found.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.SettingsFolderName, "Sounds");
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, Path.GetFileName(found));
            if (!File.Exists(target))
            {
                File.Copy(found, target);
            }

            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
