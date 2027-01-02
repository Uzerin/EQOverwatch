using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Progress;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App.ViewModels;

/// <summary>What the PoP Flags tab needs from the app.</summary>
public sealed class PopHost
{
    public required ProgressStore Progress { get; init; }

    /// <summary>The own characters, by name and server.</summary>
    public required Func<IReadOnlyList<(string Name, string Server)>> Characters { get; init; }

    public required Func<string, bool> IsActive { get; init; }

    public required Action<string> Copy { get; init; }

    public required Action Save { get; init; }

    /// <summary>The mobs known to drop an item, for a server's loot.</summary>
    public Func<string, string, PopDropsView>? Drops { get; init; }

    /// <summary>Opens an item in the Drop Table, for a server's loot.</summary>
    public Action<string, string>? ShowDrops { get; init; }

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
}

/// <summary>A box of the checklist: a character's tick for a step, or "2 of 4" on a plane's row.</summary>
/// <param name="Kind">"log", "hand", "missing" or "count".</param>
public sealed record PopCellView(string Text, string Kind, string ToolTip, string Character, string Step)
{
    public bool CanClick => Kind != "count";
}

/// <summary>A row of the checklist: a plane, or one of its steps with its walkthrough when it is open.</summary>
public sealed record PopRowView(string Id, bool IsPlane, string Step, string Where, IReadOnlyList<PopCellView> Cells, string StillNeed, bool CanOpen, PopDetailView? Detail)
{
    public bool IsOpen => Detail is not null;

    public string Arrow => !CanOpen ? string.Empty : IsOpen ? "\u25BE" : "\u25B8";
}

/// <summary>A step's walkthrough for one character.</summary>
public sealed record PopDetailView(string Title, string Progress, IReadOnlyList<PopLineView> Lines, string Note)
{
    public bool HasNote => Note.Length > 0;
}

/// <summary>A line of a walkthrough, or the heading over an NPC's lines.</summary>
/// <param name="Kind">"head", "done", "hand", "next", "stop", "todo" or "note".</param>
/// <param name="StatusKind">"good", "wait" or "bad".</param>
public sealed record PopLineView(string Key, string Kind, string Mark, string Text, string Status, string StatusKind, string Copy, bool CanClick)
{
    /// <summary>The text in pieces, so item names can be moused over.</summary>
    public IReadOnlyList<PopWords> Words { get; init; } = new[] { new PopWords(Text) };

    public bool IsHead => Kind == "head";

    public bool HasCopy => Copy.Length > 0;
}

/// <summary>What mousing over an item shows: the mobs known to drop it.</summary>
/// <param name="More">"and 4 more", "No known drops yet" or empty.</param>
public sealed record PopDropsView(string Title, IReadOnlyList<PopDropView> Mobs, string More)
{
    public bool HasMobs => Mobs.Count > 0;

    public bool HasMore => More.Length > 0;
}

/// <summary>A mob that drops an item.</summary>
/// <param name="Mob">The mob; with several different items, the item comes first.</param>
/// <param name="IsSeenHere">False when only other servers have seen the drop.</param>
public sealed record PopDropView(string Mob, string Zone, string Rate, bool IsSeenHere);

/// <summary>A row of What's Next: a heading, or something to do and who can do it.</summary>
/// <param name="Id">The step, to open it in the checklist.</param>
/// <param name="Copy">What to say, for a step that is only that.</param>
public sealed record PopNextView(string Id, bool IsHead, string What, string Where, string Who, string Copy = "")
{
    public bool HasCopy => Copy.Length > 0;
}

/// <summary>A place and what each character lacks for it, or when each last asked the seer.</summary>
public sealed record PopAccessView(string Place, IReadOnlyList<PopCellView> Cells);

/// <summary>A character in the Characters list, to show or hide it.</summary>
public sealed partial class PopCharacterView : ObservableObject
{
    private readonly Action<PopCharacterView> _changed;

    public PopCharacterView(string name, bool shown, Action<PopCharacterView> changed)
    {
        Name = name;
        _isShown = shown;
        _changed = changed;
    }

    public string Name { get; }

    [ObservableProperty]
    private bool _isShown;

    partial void OnIsShownChanged(bool value) => _changed(this);
}

/// <summary>The Planes of Power checklist (Progress, PoP Flags): every step for each of your characters, ticked from their logs.</summary>
public sealed partial class PopFlagsViewModel : ObservableObject
{
    private static readonly TimeSpan NoAnswerAfter = TimeSpan.FromSeconds(5);

    private readonly PopHost _host;
    private HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private string _stamp = string.Empty;
    private string _open = string.Empty;
    private bool _loading;
    private bool _picked;

    /// <summary>What to say to the seer, seated and with her targeted.</summary>
    public const string SeerUnlock = "/say Unlock my memories", SeerList = "/say Guide my meditation";

    public PopFlagsViewModel(PopHost host) => _host = host;

    /// <summary>What's Next is shown in place of the checklist.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChecklist))]
    private bool _showNext;

    public bool ShowChecklist
    {
        get => !ShowNext;
        set => ShowNext = !value;
    }

    [ObservableProperty]
    private IReadOnlyList<PopAccessView> _access = Array.Empty<PopAccessView>();

    [ObservableProperty]
    private IReadOnlyList<PopNextView> _next = Array.Empty<PopNextView>();

    partial void OnShowNextChanged(bool value) => Changed();

    [RelayCommand]
    private void CopySeer(string? line)
    {
        if (!string.IsNullOrEmpty(line))
        {
            _host.Copy(line);
        }
    }

    /// <summary>Opens something to do in the checklist.</summary>
    [RelayCommand]
    private void GoTo(PopNextView? row)
    {
        if (row is not { IsHead: false })
        {
            return;
        }

        ShowNext = false;
        if (Rows.FirstOrDefault(r => r.Id == row.Id) is { CanOpen: true, IsOpen: false } step)
        {
            Open(step);
        }
    }

    /// <summary>The mobs known to drop an item on the picked server.</summary>
    public PopDropsView? DropsOf(string item) => Server is { } server ? _host.Drops?.Invoke(server, item) : null;

    public void ShowDrops(string item)
    {
        if (Server is { } server)
        {
            _host.ShowDrops?.Invoke(server, item);
        }
    }

    [ObservableProperty]
    private IReadOnlyList<string> _servers = Array.Empty<string>();

    [ObservableProperty]
    private string? _server;

    [ObservableProperty]
    private bool _onlyMissing;

    /// <summary>The characters with a column.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _columns = Array.Empty<string>();

    [ObservableProperty]
    private IReadOnlyList<PopCharacterView> _characters = Array.Empty<PopCharacterView>();

    [ObservableProperty]
    private IReadOnlyList<PopRowView> _rows = Array.Empty<PopRowView>();

    /// <summary>The character the open walkthrough is for.</summary>
    [ObservableProperty]
    private string? _walker;

    [ObservableProperty]
    private string _hint = string.Empty;

    public void Restore(AppSettings settings)
    {
        _loading = true;
        Server = settings.PopServer;
        _picked = settings.PopServer is not null;
        OnlyMissing = settings.PopOnlyMissing;
        ShowNext = settings.PopNext;
        _hidden = new HashSet<string>(settings.PopHidden ?? new(), StringComparer.OrdinalIgnoreCase);
        _loading = false;
        _stamp = string.Empty;
    }

    public void Save(AppSettings settings)
    {
        settings.PopServer = _picked ? Server : null;
        settings.PopOnlyMissing = OnlyMissing;
        settings.PopNext = ShowNext;
        settings.PopHidden = _hidden.Count == 0 ? null : _hidden.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToList();
    }

    partial void OnServerChanged(string? value)
    {
        if (!_loading && value is not null)
        {
            _picked = true;
            Changed();
        }
    }

    partial void OnOnlyMissingChanged(bool value) => Changed();

    partial void OnWalkerChanged(string? value)
    {
        if (!_loading)
        {
            Rebuild();
        }
    }

    private void Changed()
    {
        if (!_loading)
        {
            _host.Save();
            Rebuild();
        }
    }

    /// <summary>Called on the app's timer while the tab is open: redraws only when a log showed something new, or an answer is overdue.</summary>
    public void OnTimer()
    {
        IReadOnlyList<(string Name, string Server)> own = _host.Characters();
        bool overdue = Walker is { } w && Server is { } s && _open.Length > 0 && _host.Progress.Pop(w, s).Waiting.Values.Any(t => _host.UtcNow() - t >= NoAnswerAfter);
        string stamp = $"{_host.Progress.PopVersion}|{overdue}|{string.Join(",", own.Select(c => c.Name + "|" + c.Server))}";
        if (stamp != _stamp)
        {
            Rebuild();
            _stamp = stamp;
        }
    }

    [RelayCommand]
    private void Toggle(PopCellView? cell)
    {
        if (cell is not { CanClick: true } || Server is not { } server)
        {
            return;
        }

        PopProgress p = _host.Progress.Pop(cell.Character, server);
        bool log = p.Steps.ContainsKey(cell.Step), on = !p.IsDone(cell.Step);
        _host.Progress.SetPopHand(cell.Character, server, cell.Step, on == log ? null : on); // back to what the log says, when that is the same
        Rebuild();
    }

    [RelayCommand]
    private void Open(PopRowView? row)
    {
        if (row is not { CanOpen: true })
        {
            return;
        }

        _open = _open == row.Id ? string.Empty : row.Id;
        if (_open.Length > 0 && Server is { } server)
        {
            // The one who is playing and still needs it, else anyone who does.
            List<string> need = Columns.Where(c => !_host.Progress.Pop(c, server).IsDone(row.Id)).ToList();
            _loading = true;
            Walker = need.Where(_host.IsActive).OrderByDescending(c => PopFlags.Find(row.Id)!.Sections.Any(s => s.Zone.Length > 0 && _host.Progress.Pop(c, server).InZone(s.Zone))).FirstOrDefault()
                ?? need.FirstOrDefault() ?? Columns.FirstOrDefault(_host.IsActive) ?? Columns.FirstOrDefault();
            _loading = false;
        }

        Rebuild();
    }

    [RelayCommand]
    private void ToggleLine(PopLineView? line)
    {
        if (line is { CanClick: true } && Server is { } server && Walker is { } who)
        {
            _host.Progress.SetPopHand(who, server, line.Key, !_host.Progress.Pop(who, server).IsDone(line.Key));
            Rebuild();
        }
    }

    [RelayCommand]
    private void CopyLine(PopLineView? line)
    {
        if (line is { HasCopy: true })
        {
            _host.Copy(line.Copy);
        }
    }

    public void Rebuild()
    {
        IReadOnlyList<(string Name, string Server)> own = _host.Characters();
        _loading = true;
        Servers = own.Select(c => c.Server).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        if (!_picked || Server is null || !Servers.Contains(Server, StringComparer.OrdinalIgnoreCase))
        {
            _picked = false;
            Server = own.Where(c => _host.IsActive(c.Name)).Select(c => c.Server).FirstOrDefault()
                ?? own.GroupBy(c => c.Server, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        }

        string server = Server ?? string.Empty;
        List<string> names = own.Where(c => c.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        string Hide(string name) => name + "|" + server;
        if (!names.SequenceEqual(Characters.Select(c => c.Name)) || Characters.Any(c => c.IsShown == _hidden.Contains(Hide(c.Name))))
        {
            Characters = names.Select(n => new PopCharacterView(n, !_hidden.Contains(Hide(n)), c =>
            {
                bool change = c.IsShown ? _hidden.Remove(Hide(c.Name)) : _hidden.Add(Hide(c.Name));
                if (change)
                {
                    Changed();
                }
            })).ToList();
        }

        List<string> shown = names.Where(n => !_hidden.Contains(Hide(n))).ToList();
        if (!shown.SequenceEqual(Columns))
        {
            Columns = shown;
        }

        if (Walker is null || !shown.Contains(Walker))
        {
            Walker = shown.FirstOrDefault();
        }

        _loading = false;
        Dictionary<string, PopProgress> all = shown.ToDictionary(n => n, n => _host.Progress.Pop(n, server), StringComparer.OrdinalIgnoreCase);
        var rows = new List<PopRowView>();
        foreach (IGrouping<string, PopStep> plane in PopFlags.Steps.GroupBy(s => s.Plane))
        {
            List<PopStep> steps = plane.Where(s => !OnlyMissing || s.Id == _open || all.Values.Any(p => !p.IsDone(s.Id))).ToList();
            if (steps.Count == 0)
            {
                continue;
            }

            rows.Add(new PopRowView(plane.Key, true, plane.Key, string.Empty,
                shown.Select(n => new PopCellView($"{plane.Count(s => all[n].IsDone(s.Id))} of {plane.Count()}", "count", string.Empty, n, string.Empty)).ToList(), string.Empty, false, null));
            foreach (PopStep step in steps)
            {
                rows.Add(new PopRowView(step.Id, false, step.Text, step.Where, shown.Select(n => Cell(all[n], n, step.Id)).ToList(),
                    string.Join(", ", shown.Where(n => !all[n].IsDone(step.Id))), step.Sections.Count > 0,
                    step.Id == _open && Walker is { } who && all.TryGetValue(who, out PopProgress? walk) ? Detail(step, walk) : null));
            }
        }

        Rows = rows;
        BuildNext(shown, all);
        Hint = names.Count == 0 ? "Add your characters' logs on the Characters tab first."
            : shown.Count == 0 ? "Tick a character under Characters." : (ShowNext ? Next.Count : rows.Count) == 0 ? "Every step is done." : string.Empty;
    }

    private void BuildNext(List<string> shown, Dictionary<string, PopProgress> all)
    {
        if (!ShowNext || shown.Count == 0)
        {
            Access = Array.Empty<PopAccessView>();
            Next = Array.Empty<PopNextView>();
            return;
        }

        Dictionary<string, IReadOnlyList<PopAccess>> flags = shown.ToDictionary(n => n, n => PopNext.Access(all[n]), StringComparer.OrdinalIgnoreCase);
        List<PopAccessView> access = flags[shown[0]].Select((a, i) => new PopAccessView(a.Place, shown.Select(n => Lacks(n, flags[n][i].Missing)).ToList())).ToList();
        access.Add(new PopAccessView("Flags checked with the Seer", shown.Select(n => all[n].SeerAt is { } at
            ? new PopCellView(at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), "plain", string.Empty, n, string.Empty)
            : new PopCellView("Never", "hand", "See Ask the Seer below", n, string.Empty)).ToList()));
        Access = access;

        List<(string Name, PopTodo Todo)> todo = shown.SelectMany(n => PopNext.Todo(all[n]).Select(t => (n, t))).ToList();
        var rows = new List<PopNextView>();
        foreach ((string head, Func<PopTodo, bool> wanted) in new (string, Func<PopTodo, bool>)[]
        {
            ("On your own", t => t.Needs.Count == 0 && t.Effort == PopEffort.Solo), ("With a group", t => t.Needs.Count == 0 && t.Effort == PopEffort.Group),
            ("Raids that give a flag now", t => t.Needs.Count == 0 && t.Effort == PopEffort.Raid), ("Raids that need another flag first", t => t.Needs.Count > 0 && t.Effort == PopEffort.Raid),
        })
        {
            List<PopNextView> lines = PopFlags.Steps.Select(s => (Step: s, Who: todo.Where(t => t.Todo.Step == s && wanted(t.Todo)).ToList())).Where(s => s.Who.Count > 0)
                .Select(s => new PopNextView(s.Step.Id, false, s.Step.Text, s.Step.Where, string.Join("; ", s.Who.GroupBy(w => string.Join(", ", w.Todo.Needs))
                    .Select(g => string.Join(", ", g.Select(w => w.Name)) + (g.Key.Length > 0 ? $" (needs {Needs(g.First().Todo.Needs)})" : string.Empty))), ToSay(s.Step.Text)))
                .ToList();
            if (lines.Count > 0)
            {
                rows.Add(new PopNextView(string.Empty, true, head, string.Empty, string.Empty));
                rows.AddRange(lines);
            }
        }

        Next = rows;
    }

    /// <summary>'Say "what ward" to Adler Fuirstel' gives "/say what ward"; empty for anything else.</summary>
    private static string ToSay(string text) => text.StartsWith("Say \"", StringComparison.Ordinal) ? "/say " + text.Split('"')[1] : string.Empty;

    private static string Needs(IReadOnlyList<string> needs) => needs.Count <= 3 ? string.Join(", ", needs) : $"{string.Join(", ", needs.Take(3))} and {needs.Count - 3} more";

    private static PopCellView Lacks(string name, IReadOnlyList<string> missing) => missing.Count switch
    {
        0 => new PopCellView("\u2714", "log", "Every flag", name, string.Empty),
        <= 3 => new PopCellView("Missing " + string.Join(", ", missing), "hand", string.Empty, name, string.Empty),
        _ => new PopCellView($"{missing.Count} flags to go", "missing", string.Join("\n", missing), name, string.Empty),
    };

    private static PopCellView Cell(PopProgress p, string name, string step)
    {
        bool log = p.Steps.TryGetValue(step, out DateTime at), done = p.IsDone(step);
        string when = at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        return !done ? new PopCellView("\u2013", "missing", log ? $"Unticked by you; the log shows it on {when}" : "Not done yet. Click to tick it", name, step)
            : log ? new PopCellView("\u2714", "log", $"{name}: {when}", name, step)
            : new PopCellView("\u2714", "hand", "Ticked by you", name, step);
    }

    private PopDetailView Detail(PopStep step, PopProgress p)
    {
        DateTime now = _host.UtcNow();
        string When(DateTime utc) => utc.ToLocalTime().ToString(utc.ToLocalTime().Date == now.ToLocalTime().Date ? "T" : "g", CultureInfo.CurrentCulture);
        bool stepDone = p.IsDone(step.Id);
        bool Done(PopLine l) => stepDone || p.IsDone(l.Key);
        List<PopLine> talk = step.Sections.SelectMany(s => s.Lines).Where(l => l.IsTalk).ToList();
        PopLine? next = talk.FirstOrDefault(l => !Done(l));
        int lastDone = talk.FindLastIndex(l => Done(l));
        var lines = new List<PopLineView>();
        foreach (PopSection section in step.Sections)
        {
            lines.Add(new PopLineView(string.Empty, "head", string.Empty, section.Title, string.Empty, string.Empty, string.Empty, false));
            foreach (PopLine line in section.Lines)
            {
                if (line.Kind == PopLineKind.Note)
                {
                    lines.Add(new PopLineView(line.Key, "note", string.Empty, line.Text, string.Empty, string.Empty, string.Empty, false));
                    continue;
                }

                string copy = line.Kind is PopLineKind.Hail or PopLineKind.Say ? "/say " + line.Match[0] : string.Empty;
                if (Done(line))
                {
                    bool hand = !stepDone && p.Hand.ContainsKey(line.Key);
                    string at = p.Lines.TryGetValue(line.Key, out DateTime t) ? When(t) : string.Empty;
                    string status = at.Length == 0 ? string.Empty : hand ? "Ticked by you"
                        : p.Steps.TryGetValue(step.Id, out DateTime whole) && whole == t ? "Done, " + at
                        : (line.Kind switch { PopLineKind.Loot => "Looted", PopLineKind.Give => "Handed in", PopLineKind.Combine => "Made", _ => line.MayBeSilent ? "Said" : section.NpcName + " answered" }) + ", " + at;
                    lines.Add(new PopLineView(line.Key, hand ? "hand" : "done", "\u2714", line.Text, status, hand ? "wait" : "good", string.Empty, !stepDone) { Words = line.Words });
                    continue;
                }

                int place = talk.IndexOf(line), before = place < 0 ? 0 : talk.Take(place).Count(l => !Done(l));
                (string kind, string mark, string note, string tone) = line.Kind == PopLineKind.Give && before > 0
                    ? ("stop", "\u270B", $"Don't hand in yet: {before} {(before == 1 ? "step" : "steps")} to go first", "bad")
                    : p.Waiting.TryGetValue(line.Key, out DateTime said)
                        ? ("next", "\u25B6", now - said >= NoAnswerAfter ? "No answer yet: say it again" : "Waiting for an answer", "wait")
                    : place >= 0 && place < lastDone ? ("next", "\u25B6", "Missed: say it before you go on", "wait")
                    : line == next ? ("next", "\u25B6", string.Empty, string.Empty)
                    : ("todo", "\u2013", string.Empty, string.Empty);
                lines.Add(new PopLineView(line.Key, kind, mark, line.Text, note, tone, copy, true) { Words = line.Words });
            }
        }

        List<PopLine> counted = step.Lines.Where(l => l.Kind != PopLineKind.Note).ToList();
        string where = p.Zone.Length == 0 ? string.Empty : "in " + (p.Zone.StartsWith("The ", StringComparison.Ordinal) ? p.Zone[4..] : p.Zone) + " \u00B7 ";
        return new PopDetailView(step.Title, $"{where}{counted.Count(Done)} of {counted.Count} {(counted.Count == 1 ? "step" : "steps")} done", lines, stepDone ? string.Empty : Unfinished(step, p));
    }

    /// <summary>What to say about a conversation that was started and not finished.</summary>
    private static string Unfinished(PopStep step, PopProgress p)
    {
        List<(PopSection Section, PopLine Line)> talk = step.Sections.Where(s => s.Npc.Length > 0).SelectMany(s => s.Lines.Where(l => l.IsTalk).Select(l => (s, l))).ToList();
        int last = talk.FindLastIndex(t => p.IsDone(t.Line.Key));
        int next = talk.FindIndex(t => !p.IsDone(t.Line.Key));
        if (last < 0 || next < 0)
        {
            return string.Empty;
        }

        (PopSection section, PopLine line) = talk[next];
        return p.InZone(section.Zone)
            ? $"You haven't finished this conversation. Stay in {step.Where} until the last step is ticked."
            : $"You left {step.Where} before the conversation was finished. You stopped at {section.NpcName}: {line.Text}. If nobody answers there, start that NPC's part again.";
    }
}
