using System.IO;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Leveling;

namespace EQOverwatch.App.ViewModels;

/// <summary>A row of the Leveling tab's task table.</summary>
public sealed record TaskXpView(string Task, string Zone, string Xp, string Levels, int Completions, int Players);

// Task experience on the Leveling tab: the reward each task gave at a level, from your logs and everyone's shared rewards on the server.
public sealed partial class MainViewModel
{
    private readonly TaskRewardStore _taskRewards = new();
    private IReadOnlyList<SharedTaskRow> _sharedTasks = Array.Empty<SharedTaskRow>();
    private DateTime _nextTaskDownload = DateTime.MinValue;
    private readonly Dictionary<string, DateTime> _nextTaskUpload = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<TaskXpView> LevelingTaskRows { get; } = new();

    /// <summary>"Task experience at levels 43–47", or a line saying none is known yet.</summary>
    [ObservableProperty]
    private string _levelingTasksTitle = string.Empty;

    /// <summary>The task rewards found in your logs, for tests.</summary>
    public TaskRewardStore TaskRewards => _taskRewards;

    /// <summary>Keeps a download of everyone's task rewards (for tests too).</summary>
    public void SetSharedTasks(IReadOnlyList<SharedTaskRow> rows)
    {
        _sharedTasks = rows;
        ShowTaskXp();
    }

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
                if (nowUtc < _nextTaskUpload.GetValueOrDefault(server))
                {
                    continue;
                }

                _nextTaskUpload[server] = nowUtc + SharedDropsUploadEvery;
                IReadOnlyList<TaskReward> unshared = _taskRewards.Unshared(server);
                if (unshared.Count == 0 || _levelingId.Length == 0 || _levelingKey.Length == 0)
                {
                    continue;
                }

                List<TaskReward> batch = unshared.Take(20_000).ToList();
                if (await service.UploadTasksAsync(server, _levelingId, _levelingKey, batch))
                {
                    _taskRewards.MarkShared(server, batch[^1].Time);
                }
            }
        }

        if (UseSharedLeveling && nowUtc >= _nextTaskDownload)
        {
            _nextTaskDownload = nowUtc + LevelingDownloadEvery;
            _sharedTasks = await service.DownloadAllTasksAsync(_levelingId.Length > 0 ? _levelingId : "none");
        }
    }

    /// <summary>Refills the task table for the Leveling tab's server and level (UI thread).</summary>
    private void ShowTaskXp()
    {
        LevelingTaskRows.Clear();
        if (SelectedLevelingServer is not { } server)
        {
            LevelingTasksTitle = string.Empty;
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        int level = Math.Max(1, LevelingLevel);
        IEnumerable<SharedTaskRow> rows = TaskXpRanking.Rows(server.ToLowerInvariant(), _taskRewards.Rewards(server));
        if (UseSharedLeveling)
        {
            rows = rows.Concat(_sharedTasks.Where(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase)));
        }

        foreach (TaskXpRank r in TaskXpRanking.Rank(rows.ToList(), level, LevelingAa))
        {
            string xp = r.XpPerCompletion > 0 ? r.XpPerCompletion.ToString("0.0", culture) + "%" : string.Empty;
            if (r.AaPerCompletion > 0 && (LevelingAa || r.XpPerCompletion <= 0))
            {
                string aa = r.AaPerCompletion.ToString("0.##", culture) + " AA";
                xp = xp.Length > 0 ? $"{aa} · {xp}" : aa;
            }

            string levels = r.MinLevel == r.MaxLevel ? r.MinLevel.ToString(culture) : $"{r.MinLevel.ToString(culture)}–{r.MaxLevel.ToString(culture)}";
            LevelingTaskRows.Add(new TaskXpView(r.Task, r.Zone, xp, levels, r.Completions, r.Players));
        }

        string range = $"{Math.Max(1, level - TaskXpRanking.LevelSpread).ToString(culture)}–{(level + TaskXpRanking.LevelSpread).ToString(culture)}";
        LevelingTasksTitle = LevelingTaskRows.Count == 0
            ? $"No task rewards seen at levels {range} on {EQOverwatch.Core.Tlp.ServerNames.Display(server)} yet."
            : $"Task experience at levels {range}";
    }
}
