using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.App.Services;
using EQOverwatch.Core.Backup;

namespace EQOverwatch.App.ViewModels;

// A moved EverQuest folder: a bar when it is gone, and the question whether the newly chosen folder is the same one somewhere else.
public sealed partial class MainViewModel
{
    /// <summary>The bar at the top: the saved EverQuest folder is not there any more.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EqFolderMissingText))]
    private bool _isEqFolderMissing;

    public string EqFolderMissingText => $"Your EverQuest folder isn't at {EqFolderPath} anymore.";

    /// <summary>
    /// Asks whether <paramref name="folder"/> is the old EverQuest folder, moved, when at least half of its logs are there. Yes: the app
    /// restarts and its saved data follows. Returns true when the folder is taken care of (moved, or the question was closed).
    /// </summary>
    private bool OfferFolderMove(string folder)
    {
        string old = EQOverwatch.Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath);
        if (old.Length == 0 || _dataDirectory is null || old.Equals(folder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        (int Found, int Total) logs = EqFolderMove.Compare(Logs.Select(l => l.FilePath), old, folder);
        if (!EqFolderMove.LooksMoved(logs))
        {
            return false;
        }

        switch (_dialogs.AskFolderMoved(logs.Found, logs.Total, old, folder))
        {
            case FolderMoveChoice.Different:
                return false;
            case FolderMoveChoice.Moved:
                MoveEqFolder(old, folder);
                return true;
            default:
                return true;
        }
    }

    private void MoveEqFolder(string from, string to)
    {
        try
        {
            EqFolderMove.Request(_dataDirectory!, from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EqFolderStatus = StatusMessage = $"The move could not be started: {ex.Message}";
            return;
        }

        try
        {
            Shutdown(); // saves everything; the next start gives it the new folder before it is loaded
        }
        catch (Exception ex)
        {
            UpdateShutdownError = ex;
        }

        _restartApp?.Invoke(Environment.ProcessPath ?? string.Empty, true);
    }

    /// <summary>Says how a folder move went, once the app is open again.</summary>
    public void ReportFolderMove(EqFolderMoveResult result)
    {
        if (result.Error is null)
        {
            StatusMessage = $"Your EverQuest folder is now {result.To}. Your characters and history came along.";
            return;
        }

        AddProblem(StatusMessage = $"Your data could not be changed to {result.To}, so it was left as it was: {result.Error}");
    }
}
