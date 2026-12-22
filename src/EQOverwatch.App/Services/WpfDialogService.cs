using System.Windows;
using EQOverwatch.App.Services;
using Microsoft.Win32;

namespace EQOverwatch.App.Services;

/// <summary>Real file dialogs, owned by the main window.</summary>
public sealed class WpfDialogService : IDialogService
{
    private const string LogFilter = "EverQuest logs (eqlog_*_*.txt)|eqlog_*_*.txt|All files (*.*)|*.*";

    public string[]? PickLogFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select EverQuest log files",
            Filter = LogFilter,
            Multiselect = true,
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileNames : null;
    }

    public string? PickLogFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Select an EverQuest Logs folder" };
        return dialog.ShowDialog(Owner()) == true ? dialog.FolderName : null;
    }

    public string? PickImportLogFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a log file to import",
            Filter = LogFilter,
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickBackupSavePath(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save an EQ Overwatch backup",
            Filter = "EQ Overwatch backup (*.zip)|*.zip",
            FileName = suggestedName,
            AddExtension = true,
            DefaultExt = ".zip",
            OverwritePrompt = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickBackupFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an EQ Overwatch backup to restore",
            Filter = "EQ Overwatch backup (*.zip)|*.zip",
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickDropsExportPath(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save a drops file",
            Filter = "EQ Overwatch drops (*.eqodrops)|*.eqodrops",
            FileName = suggestedName,
            AddExtension = true,
            DefaultExt = ".eqodrops",
            OverwritePrompt = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickDropsImportFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a drops file to import",
            Filter = "EQ Overwatch drops (*.eqodrops)|*.eqodrops|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public void ShowBonusAlert(string title, IReadOnlyList<BonusAlertZone> zones, Action<string> open) =>
        SmallWindows.ShowBonusAlert(title, zones, open);

    public void ShowTable(string title, string intro, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows) =>
        SmallWindows.ShowTable(title, intro, headers, rows);

    public bool Confirm(string title, string message)
    {
        MessageBoxResult answer = Owner() is { } owner
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return answer == MessageBoxResult.Yes;
    }

    public void Inform(string title, string message)
    {
        if (Owner() is { } owner)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    public void ShowInFolder(string path, bool select)
    {
        try
        {
            System.Diagnostics.Process.Start("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\"");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // nothing to open
        }
    }

    public bool SendToRecycleBin(string path)
    {
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return !System.IO.File.Exists(path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
    }

    public FolderMoveChoice AskFolderMoved(int found, int total, string from, string to)
    {
        var window = new FolderMovedWindow(found, total, from, to) { Owner = Owner() };
        window.ShowDialog();
        return window.Choice;
    }

    public UnsavedChoice AskUnsavedChanges(string title, string message)
    {
        string text = message + "\n\nYes saves them, No throws them away, Cancel stays where you are.";
        MessageBoxResult answer = Owner() is { } owner
            ? MessageBox.Show(owner, text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
            : MessageBox.Show(text, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => UnsavedChoice.Save,
            MessageBoxResult.No => UnsavedChoice.Discard,
            _ => UnsavedChoice.Cancel,
        };
    }

    public string? PickWavFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a sound file",
            Filter = "Wave audio (*.wav)|*.wav",
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickSpellsFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select spells_us.txt (in your EverQuest folder)",
            Filter = "EverQuest spell data (spells_us.txt)|spells_us.txt|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? PickEqFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select your EverQuest folder (the one that contains Logs and spells_us.txt)",
            Multiselect = false,
        };

        return dialog.ShowDialog(Owner()) == true ? dialog.FolderName : null;
    }

    public IReadOnlyDictionary<string, EQOverwatch.Core.Maps.MapEditChoice>? ChooseEditedMaps(IReadOnlyList<string> fileNames)
    {
        var dialog = new EditedMapsWindow(fileNames) { Owner = Owner() };
        return dialog.ShowDialog() == true ? dialog.Choices : null;
    }

    private static Window? Owner() => Application.Current?.MainWindow;
}
