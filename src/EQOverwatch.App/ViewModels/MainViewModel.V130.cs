using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Session;

namespace EQOverwatch.App.ViewModels;

// Same As links, duplicate logs (with Delete file), the reading-logs bar for every read of whole logs, and the Profile's Played tab.
public sealed partial class MainViewModel
{
    /// <summary>The list of renamed logs that fills in Same As (written next to the logs when archived logs are moved in).</summary>
    public const string RenamesFileName = "Archive-renames.csv";

    /// <summary>How often the duplicate check runs again when no log was added or taken away.</summary>
    internal static readonly TimeSpan DuplicateCheckEvery = TimeSpan.FromDays(7);

    private HashSet<string> _sameAsFilledFrom = new(StringComparer.OrdinalIgnoreCase);
    private bool _sameAsFilled;

    // ───────────────────────── Same As ─────────────────────────

    /// <summary>Hands the Same As links to history reading and refreshes each row's choices (the other characters on its server).</summary>
    private void SyncSameAs()
    {
        CharacterAliases.Set(Logs.Select(l => (l.CharacterName, l.ServerName, l.SameAs)));
        foreach (WatchedLogConfig log in Logs)
        {
            var choices = new List<string> { WatchedLogConfig.NoSameAs };
            choices.AddRange(Logs
                .Where(l => !ReferenceEquals(l, log) && l.ServerName.Equals(log.ServerName, StringComparison.OrdinalIgnoreCase))
                .Select(l => l.CharacterName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase));
            if (log.SameAs.Length > 0 && !choices.Contains(log.SameAs, StringComparer.OrdinalIgnoreCase))
            {
                choices.Add(log.SameAs);
            }

            if (!choices.SequenceEqual(log.SameAsChoices))
            {
                log.SameAsChoices = choices;
            }
        }
    }

    /// <summary>
    /// Fills in Same As from each logs folder's <see cref="RenamesFileName"/> (archive file, new file, original character, new character),
    /// once per list: a link taken away afterwards stays away.
    /// </summary>
    public int FillSameAsFromRenames()
    {
        int linked = 0;
        foreach (string folder in Logs.Select(l => Path.GetDirectoryName(l.FilePath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string list = Path.Combine(folder, RenamesFileName);
            if (_sameAsFilledFrom.Contains(list) || !File.Exists(list))
            {
                continue;
            }

            try
            {
                foreach (string row in File.ReadLines(list).Skip(1))
                {
                    string[] cells = row.Split(',');
                    if (cells.Length < 4 || cells[2].Trim().Equals(cells[3].Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string path = Path.Combine(folder, cells[1].Trim());
                    WatchedLogConfig? log = Logs.FirstOrDefault(l => l.FilePath.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
                    if (log is not null && log.SameAs.Length == 0)
                    {
                        log.SameAs = cells[2].Trim();
                        linked++;
                    }
                }

                _sameAsFilledFrom.Add(list);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // tried again next time
            }
        }

        if (linked > 0)
        {
            RequestSave();
        }

        return linked;
    }

    // ───────────────────────── duplicate logs ─────────────────────────

    private Task? _duplicateCheck;
    private string _duplicateSignature = string.Empty;
    private DateTime _duplicatesCheckedUtc = DateTime.MinValue;
    private List<DuplicateLog> _duplicates = new();

    /// <summary>"Skipped 41,812 duplicate lines found in more than one log." on the Drops tab, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDuplicateLinesText))]
    private string _duplicateLinesText = string.Empty;

    public bool HasDuplicateLinesText => DuplicateLinesText.Length > 0;

    private sealed record DuplicateCache(string Signature, DateTime CheckedUtc, List<DuplicateLog> Logs);

    private string? DuplicateCachePath => _dataDirectory is null ? null : Path.Combine(_dataDirectory, "duplicate-logs.json");

    private string LogsSignature() =>
        string.Join("\n", Logs.Select(l => l.FilePath.ToLowerInvariant()).Order(StringComparer.Ordinal));

    /// <summary>Every tick: fills in Same As once, then checks for duplicate logs when the logs changed or a week went by.</summary>
    private void RefreshDuplicateLogs(DateTime nowUtc)
    {
        if (_dataDirectory is null)
        {
            return; // tests start the check themselves
        }

        if (!_sameAsFilled)
        {
            _sameAsFilled = true;
            FillSameAsFromRenames();
            if (LoadDuplicateCache() is { } cache)
            {
                ApplyDuplicates(cache.Logs);
                _duplicateSignature = cache.Signature;
                _duplicatesCheckedUtc = cache.CheckedUtc;
            }
        }

        if (_duplicateCheck is { IsCompleted: false } || _dropsScanning || _reloadingAll || _readJob is not null)
        {
            return;
        }

        if (_duplicateSignature == LogsSignature() && nowUtc - _duplicatesCheckedUtc < DuplicateCheckEvery)
        {
            return;
        }

        _duplicateCheck = CheckDuplicateLogsAsync();
    }

    /// <summary>Reads every watched log and marks the ones that copy another log.</summary>
    public async Task CheckDuplicateLogsAsync()
    {
        string signature = LogsSignature();
        var logs = Logs.Where(l => l.ServerName.Length > 0).Select(l => (l.FilePath, l.CharacterName, l.ServerName)).ToList();
        object job = StartReadJob("Checking for duplicate logs", logs.Select(l => l.FilePath).ToList());
        IReadOnlyList<DuplicateLog> found;
        try
        {
            found = await Task.Run(() => DuplicateLogFinder.Find(logs, (done, _, path) => ReadJobAt(done, path)));
        }
        finally
        {
            EndReadJob(job);
        }

        _duplicateSignature = signature;
        _duplicatesCheckedUtc = DateTime.UtcNow;
        ApplyDuplicates(found);
        SaveDuplicateCache();
    }

    private void ApplyDuplicates(IEnumerable<DuplicateLog> found)
    {
        _duplicates = found.Where(d => Logs.Any(l => l.FilePath.Equals(d.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (WatchedLogConfig log in Logs)
        {
            log.DuplicateOf = _duplicates.FirstOrDefault(d => d.Path.Equals(log.FilePath, StringComparison.OrdinalIgnoreCase))?.OfCharacter
                              ?? string.Empty;
        }

        long lines = _duplicates.Sum(d => d.Lines);
        DuplicateLinesText = lines > 0
            ? $"Skipped {lines.ToString("N0", CultureInfo.CurrentCulture)} duplicate lines found in more than one log."
            : string.Empty;
    }

    private DuplicateCache? LoadDuplicateCache()
    {
        try
        {
            return DuplicateCachePath is { } path && File.Exists(path) ? JsonSerializer.Deserialize<DuplicateCache>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void SaveDuplicateCache()
    {
        if (DuplicateCachePath is not { } path)
        {
            return;
        }

        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new DuplicateCache(_duplicateSignature, _duplicatesCheckedUtc, _duplicates)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // checked again next start
        }
    }

    /// <summary>Sends a duplicate log to the Recycle Bin (asked first) and stops watching it; what was read from it is kept.</summary>
    [RelayCommand]
    private void DeleteLogFile(WatchedLogConfig? log)
    {
        if (log is null || !log.IsDuplicate)
        {
            return;
        }

        if (log.IsActiveNow)
        {
            StatusMessage = $"{log.CharacterName} is logged in: camp first, then delete the file.";
            return;
        }

        string name = Path.GetFileName(log.FilePath);
        double mb = FileBytes(log.FilePath) / 1048576.0;
        if (!_dialogs.Confirm(
                $"Delete {name}?",
                $"{name} is a duplicate of {log.DuplicateOf}'s log. The file ({mb.ToString("N1", CultureInfo.CurrentCulture)} MB) goes to the " +
                "Recycle Bin. Drops, kills and history already read from it are kept."))
        {
            return;
        }

        // Stop watching it first, so the app has let go of the file.
        int at = Logs.IndexOf(log);
        Logs.Remove(log);
        if (!_dialogs.SendToRecycleBin(log.FilePath))
        {
            Logs.Insert(Math.Min(at, Logs.Count), log);
            StatusMessage = $"Couldn't delete {name}. Is it open somewhere else?";
            return;
        }

        _duplicates.RemoveAll(d => d.Path.Equals(log.FilePath, StringComparison.OrdinalIgnoreCase));
        ApplyDuplicates(_duplicates.ToList());
        _duplicateSignature = LogsSignature();
        SaveDuplicateCache();
        RequestSave();
        StatusMessage = $"Sent {name} to the Recycle Bin.";
    }

    // ───────────────────────── the reading-logs bar ─────────────────────────

    private sealed class ReadJob
    {
        public required string Title { get; init; }
        public required List<(string Path, long Bytes)> Files { get; init; }
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public int Done { get; set; }
        public string File { get; set; } = string.Empty;
        public long BytesTotal => Files.Sum(f => f.Bytes);
        public long BytesDone => Files.Take(Done).Sum(f => f.Bytes);
    }

    private volatile ReadJob? _readJob;

    private object StartReadJob(string title, IReadOnlyList<string> paths)
    {
        var job = new ReadJob { Title = title, Files = paths.Select(p => (p, FileBytes(p))).ToList() };
        _readJob = job;
        return job;
    }

    /// <summary>The job has read <paramref name="done"/> files and is now on <paramref name="path"/> (any thread).</summary>
    private void ReadJobAt(int done, string path)
    {
        if (_readJob is { } job)
        {
            job.Done = done;
            job.File = Path.GetFileName(path);
        }
    }

    /// <summary>Ends <paramref name="job"/> (a later job that took the bar over keeps it).</summary>
    private void EndReadJob(object? job)
    {
        if (job is not null && ReferenceEquals(_readJob, job))
        {
            _readJob = null;
        }
    }

    /// <summary>"about 4 min left", "under a minute left", or empty while there is too little to go on.</summary>
    public static string TimeLeft(TimeSpan elapsed, double fraction)
    {
        if (fraction < 0.02 || fraction >= 1 || elapsed < TimeSpan.FromSeconds(5))
        {
            return string.Empty;
        }

        double minutes = elapsed.TotalMinutes * (1 - fraction) / fraction;
        return minutes < 1 ? "under a minute left" : $"about {Math.Ceiling(minutes).ToString("0", CultureInfo.CurrentCulture)} min left";
    }

    /// <summary>The bar for a read of whole logs outside a full reload: "Reading logs: 38 of 115 · eqlog_X.txt · about 4 min left".</summary>
    private bool ShowReadJob()
    {
        if (_readJob is not { } job || job.Files.Count == 0)
        {
            return false;
        }

        long total = Math.Max(1, job.BytesTotal);
        double fraction = Math.Clamp((double)job.BytesDone / total, 0, 1);
        IsHistoryLoading = true;
        HistoryLoadPercent = 100 * fraction;
        IsHistoryLoadPaused = Core.Pipeline.HistoryThrottle.Busy?.Invoke() == true;
        string left = TimeLeft(DateTime.UtcNow - job.StartedUtc, fraction);
        HistoryLoadText = IsHistoryLoadPaused
            ? $"Reading logs: {job.Done} of {job.Files.Count} · paused while you fight"
            : $"Reading logs: {job.Done} of {job.Files.Count}" + (job.File.Length > 0 ? " · " + job.File : string.Empty)
              + (left.Length > 0 ? " · " + left : string.Empty);
        HistoryLoadTip = job.Title + ". Live overlays, DPS and triggers come first; reading waits while you fight.";
        return true;
    }

    // ───────────────────────── Played (Profile window) ─────────────────────────

    private readonly PlaySessionStore _playSessions = new();
    private bool _playSessionsLoaded;

    private void LoadPlaySessions()
    {
        lock (_playSessions)
        {
            if (!_playSessionsLoaded && _dataDirectory is not null)
            {
                _playSessionsLoaded = true;
                _playSessions.SetStoragePath(Path.Combine(_dataDirectory, "play-sessions.json"));
            }
        }
    }

    /// <summary>
    /// Reads the days a character played, newest first, from its log and the logs linked to it with Same As (the logs are picked now,
    /// on the UI thread; the reading can run anywhere).
    /// </summary>
    public Func<CancellationToken, IReadOnlyList<PlayedDay>> PlayedReaderFor(string character, string server)
    {
        LoadPlaySessions();
        List<WatchedLogConfig> onServer = Logs.Where(l => l.ServerName.Equals(server, StringComparison.OrdinalIgnoreCase)).ToList();
        string Resolve(WatchedLogConfig log)
        {
            string name = log.CharacterName;
            WatchedLogConfig? at = log;
            for (int hops = 0; hops < 8 && at is { SameAs.Length: > 0 }; hops++)
            {
                name = at.SameAs;
                at = onServer.FirstOrDefault(l => l.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase));
            }

            return name;
        }

        List<string> paths = onServer
            .Where(l => Resolve(l).Equals(character, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.FilePath)
            .ToList();
        PlaySessionStore store = _playSessions;
        return cancellation => PlaySessionStore.Days(paths.SelectMany(Core.Drops.ArchiveLogs.WithMonths).SelectMany(p => store.For(p, cancellation)).ToList());
    }
}
