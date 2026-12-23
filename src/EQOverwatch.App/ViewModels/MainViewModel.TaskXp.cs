using System.IO;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Leveling;

namespace EQOverwatch.App.ViewModels;

/// <summary>A task in the Tasks list.</summary>
public sealed record TaskListView(string Task, string Zone, string Levels, int Completions, int Players, int Servers = 1);

/// <summary>One level of the picked task: experience (estimated levels show "~" and "estimated") or ability points.</summary>
public sealed record TaskLevelView(int Level, string Reward, string Completions, string Players, bool Estimated);

// Leveling → Tasks: every task done on a server (your logs and everyone's shared rewards), and the picked task's reward at each level.
public sealed partial class MainViewModel
{
    private readonly TaskRewardStore _taskRewards = new();
    private IReadOnlyList<SharedTaskRow> _sharedTasks = Array.Empty<SharedTaskRow>();
    private DateTime _nextTaskDownload = DateTime.MinValue;
    private readonly Dictionary<string, DateTime> _nextTaskUpload = new(StringComparer.OrdinalIgnoreCase);
    private bool _showingTasks;

    /// <summary>The Tasks tab's first server choice: every server's rewards pooled.</summary>
    public const string AllTaskServers = "All servers";

    /// <summary>"All servers", then the Leveling servers.</summary>
    public ObservableCollection<string> TaskServers { get; } = new() { AllTaskServers };

    public ObservableCollection<TaskListView> TaskRows { get; } = new();
    public ObservableCollection<TaskLevelView> TaskLevelRows { get; } = new();
    public ObservableCollection<TaskLevelView> TaskAaRows { get; } = new();

    /// <summary>The AA table shows only for tasks that gave ability points.</summary>
    [ObservableProperty]
    private bool _hasTaskAa;

    /// <summary>The Tasks tab's server: all servers pooled until one is picked.</summary>
    [ObservableProperty]
    private string? _taskServer = AllTaskServers;

    /// <summary>Filters the task list by task or zone.</summary>
    [ObservableProperty]
    private string _taskFind = string.Empty;

    [ObservableProperty]
    private TaskListView? _selectedTaskRow;

    /// <summary>"Tasks on Vaniki (5)", or a line saying none is known yet.</summary>
    [ObservableProperty]
    private string _tasksTitle = string.Empty;

    /// <summary>"A Simple Task - Level 80 by level".</summary>
    [ObservableProperty]
    private string _taskLevelsTitle = string.Empty;

    /// <summary>The task rewards found in your logs, for tests.</summary>
    public TaskRewardStore TaskRewards => _taskRewards;

    /// <summary>Keeps a download of everyone's task rewards (for tests too).</summary>
    public void SetSharedTasks(IReadOnlyList<SharedTaskRow> rows)
    {
        _sharedTasks = rows;
        ShowTasks();
    }

    partial void OnTaskServerChanged(string? value)
    {
        if (!_showingTasks && value is not null) // null: the server list is being rebuilt
        {
            ShowTasks();
        }
    }

    partial void OnTaskFindChanged(string value) => ShowTasks();

    partial void OnSelectedTaskRowChanged(TaskListView? value) => ShowTaskLevels();

    private void ConfigureTaskRewards(string levelingPath)
    {
        string? folder = Path.GetDirectoryName(levelingPath);
        if (!string.IsNullOrEmpty(folder))
        {
            _taskRewards.SetStoragePath(Path.Combine(folder, "taskrewards.json"));
        }
    }

    /// <summary>On the leveling scan's thread: reads new task rewards from the logs.</summary>
    private void ScanTaskRewards(IEnumerable<(string Path, string Server)> logs) => _taskRewards.Scan(logs);

    /// <summary>Shares new rewards (with shared leveling) and downloads everyone's hourly.</summary>
    private async Task SyncTaskRewardsAsync(ILevelingService service, IEnumerable<string> servers, DateTime nowUtc)
    {
        if (ShareMyLeveling && SharedUploadsOpen)
        {
            foreach (string server in servers)
            {
                if (!Core.Drops.DropServers.CanShare(server) || nowUtc < _nextTaskUpload.GetValueOrDefault(server))
                {
                    continue; // a server the service doesn't take shared data from is kept on this PC
                }

                _nextTaskUpload[server] = nowUtc + SharedDropsUploadEvery;
                IReadOnlyList<TaskReward> unshared = _taskRewards.Unshared(server);
                if (unshared.Count == 0 || AnonymousId.Length == 0 || AnonymousKey.Length == 0)
                {
                    continue;
                }

                List<TaskReward> batch = unshared.Take(20_000).ToList();
                if (await service.UploadTasksAsync(server, AnonymousId, AnonymousKey, batch))
                {
                    _taskRewards.MarkShared(server, batch[^1].Time);
                }
            }
        }

        if (UseSharedLeveling && nowUtc >= _nextTaskDownload)
        {
            _nextTaskDownload = nowUtc + LevelingDownloadEvery;
            _sharedTasks = await service.DownloadAllTasksAsync(AnonymousId.Length > 0 ? AnonymousId : "none");
        }
    }

    /// <summary>Your rewards and everyone's shared ones on a server, or on every server for "All servers".</summary>
    private List<SharedTaskRow> TaskRowsOn(string server)
    {
        bool all = server == AllTaskServers;
        var rows = (all ? _taskRewards.Servers() : new[] { server })
            .SelectMany(s => TaskXpRanking.Rows(s.ToLowerInvariant(), _taskRewards.Rewards(s))).ToList();
        if (UseSharedLeveling)
        {
            rows.AddRange(all ? _sharedTasks : _sharedTasks.Where(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase)));
        }

        return rows;
    }

    /// <summary>Keeps "All servers" first and the Leveling servers after it, leaving the pick alone.</summary>
    private void SyncTaskServers()
    {
        var want = new List<string> { AllTaskServers };
        want.AddRange(LevelingServers);
        if (want.SequenceEqual(TaskServers, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        string? keep = TaskServer;
        TaskServers.Clear();
        foreach (string s in want)
        {
            TaskServers.Add(s);
        }

        TaskServer = keep is not null && want.Contains(keep, StringComparer.OrdinalIgnoreCase) ? keep : AllTaskServers;
    }

    /// <summary>Refills the task list for the Tasks tab's server and search, keeping the picked task (UI thread).</summary>
    private void ShowTasks()
    {
        if (_showingTasks)
        {
            return;
        }

        _showingTasks = true;
        try
        {
            SyncTaskServers();

            TaskListView? keep = SelectedTaskRow;
            TaskRows.Clear();
            if (TaskServer is not { } server)
            {
                TasksTitle = string.Empty;
                SelectedTaskRow = null;
                return;
            }

            CultureInfo culture = CultureInfo.CurrentCulture;
            string find = TaskFind.Trim();
            List<SharedTaskRow> source = TaskRowsOn(server);
            Dictionary<string, int> servers = source.Where(r => r.Completions > 0).GroupBy(r => r.Task, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(r => r.Server).Distinct(StringComparer.OrdinalIgnoreCase).Count(), StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<TaskSummary> all = TaskXpRanking.List(source);
            foreach (TaskSummary t in all.Where(t => find.Length == 0 || t.Task.Contains(find, StringComparison.OrdinalIgnoreCase)
                                                     || t.Zone.Contains(find, StringComparison.OrdinalIgnoreCase)))
            {
                string levels = t.MinLevel == t.MaxLevel ? t.MinLevel.ToString(culture) : $"{t.MinLevel.ToString(culture)}–{t.MaxLevel.ToString(culture)}";
                TaskRows.Add(new TaskListView(t.Task, t.Zone, levels, t.Completions, t.Players, servers.GetValueOrDefault(t.Task, 1)));
            }

            string name = server == AllTaskServers ? "all servers" : EQOverwatch.Core.Tlp.ServerNames.Display(server);
            TasksTitle = all.Count == 0 ? $"No task rewards seen on {name} yet."
                : TaskRows.Count == all.Count ? $"Tasks on {name} ({all.Count.ToString(culture)})"
                : $"Tasks on {name} ({TaskRows.Count.ToString(culture)} of {all.Count.ToString(culture)})";
            SelectedTaskRow = TaskRows.FirstOrDefault(t => keep is not null && t.Task == keep.Task) ?? TaskRows.FirstOrDefault();
        }
        finally
        {
            _showingTasks = false;
        }

        ShowTaskLevels();
    }

    /// <summary>The picked task's reward at each level, highest first.</summary>
    private void ShowTaskLevels()
    {
        TaskLevelRows.Clear();
        TaskAaRows.Clear();
        if (SelectedTaskRow is not { } task || TaskServer is not { } server)
        {
            TaskLevelsTitle = string.Empty;
            HasTaskAa = false;
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        List<SharedTaskRow> rows = TaskRowsOn(server);
        foreach (TaskXpLevel l in TaskXpRanking.XpByLevel(rows, task.Task))
        {
            string xp = l.Xp.ToString("0.0", culture) + "%";
            TaskLevelRows.Add(l.Estimated
                ? new TaskLevelView(l.Level, "~" + xp, "estimated", string.Empty, true)
                : new TaskLevelView(l.Level, xp, l.Completions.ToString(culture), l.Players.ToString(culture), false));
        }

        foreach (TaskLevel l in TaskXpRanking.AaByLevel(rows, task.Task))
        {
            TaskAaRows.Add(new TaskLevelView(l.Level, l.Aa.ToString("0.##", culture), l.Completions.ToString(culture), l.Players.ToString(culture), false));
        }

        HasTaskAa = TaskAaRows.Count > 0;
        TaskLevelsTitle = TaskLevelRows.Count > 0 ? $"{task.Task}: experience by level" : $"{task.Task}: no experience rewards seen";
    }
}
