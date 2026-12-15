using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EQOverwatch.App.ViewModels;

/// <summary>One of the biggest logs on the Settings tab.</summary>
public sealed record LogSizeRow(string Name, string Size, string Path);

// Settings: how much room the logs take, and the biggest ones.
public sealed partial class MainViewModel
{
    public const int SettingsMainTab = 10;

    /// <summary>"Your logs: 8.32 GB in 222 files", or empty before the logs are found.</summary>
    [ObservableProperty]
    private string _logsSizeText = string.Empty;

    /// <summary>The folder the logs are in (the most common one), for Open folder.</summary>
    [ObservableProperty]
    private string _logsFolder = string.Empty;

    /// <summary>The five biggest logs.</summary>
    [ObservableProperty]
    private IReadOnlyList<LogSizeRow> _biggestLogs = Array.Empty<LogSizeRow>();

    /// <summary>Adds up the watched logs' sizes (each time Settings opens).</summary>
    public void RefreshLogSizes()
    {
        var sizes = new List<(string Path, long Bytes)>();
        foreach (string path in Logs.Select(l => l.FilePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    sizes.Add((path, info.Length));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // left out
            }
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        long total = sizes.Sum(s => s.Bytes);
        LogsSizeText = sizes.Count == 0 ? string.Empty
            : $"Your logs: {Size(total, culture)} in {sizes.Count.ToString("N0", culture)} file{(sizes.Count == 1 ? string.Empty : "s")}";
        LogsFolder = sizes.Select(s => Path.GetDirectoryName(s.Path) ?? string.Empty)
            .GroupBy(f => f, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? string.Empty;
        BiggestLogs = sizes.OrderByDescending(s => s.Bytes).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).Take(5)
            .Select(s => new LogSizeRow(Path.GetFileName(s.Path), Size(s.Bytes, culture), s.Path)).ToList();
    }

    /// <summary>"8.32 GB", "519 MB", "12 KB".</summary>
    public static string Size(long bytes, CultureInfo culture) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.00", culture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", culture) + " MB",
        _ => Math.Max(1, (bytes + 1023) / 1024).ToString("0", culture) + " KB",
    };

    [RelayCommand]
    private void OpenLogsFolder()
    {
        if (LogsFolder.Length > 0)
        {
            _dialogs.ShowInFolder(LogsFolder, select: false);
        }
    }

    [RelayCommand]
    private void ShowLogInFolder(LogSizeRow? row)
    {
        if (row is not null)
        {
            _dialogs.ShowInFolder(row.Path, select: true);
        }
    }
}
