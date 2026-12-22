using System.IO;
using EQOverwatch.App.Services;
using EQOverwatch.Core.Backup;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public async Task A_missing_everquest_folder_shows_the_bar_until_one_is_chosen()
    {
        string gone = Path.Combine(Path.GetTempPath(), "eqc-gone-" + Guid.NewGuid().ToString("N"));
        using var h = new Harness((s, _) => s.EqFolderPath = gone);
        Assert.True(h.Vm.IsEqFolderMissing);
        Assert.Contains(gone, h.Vm.EqFolderMissingText);

        h.Dialogs.EqFolder = h.Dir;
        await h.Vm.SetEqFolderCommand.ExecuteAsync(null);
        Assert.False(h.Vm.IsEqFolderMissing);
        Assert.Equal(h.Dir, h.Vm.EqFolderPath);
    }

    [Theory]
    [InlineData(FolderMoveChoice.Moved)]
    [InlineData(FolderMoveChoice.Different)]
    [InlineData(FolderMoveChoice.Cancel)]
    public async Task Choosing_the_folder_with_the_same_logs_asks_whether_it_was_moved(FolderMoveChoice answer)
    {
        string gone = Path.Combine(Path.GetTempPath(), "eqc-gone-" + Guid.NewGuid().ToString("N"));
        using var h = new Harness((s, _) =>
        {
            s.EqFolderPath = gone;
            s.WatchedLogs.Add(new WatchedLogSettings { FilePath = Path.Combine(gone, "Logs", "eqlog_Ream_Frostreaver.txt") });
        }, savesData: true);
        string folder = Path.Combine(h.Dir, "New EQ");
        Directory.CreateDirectory(Path.Combine(folder, "Logs"));
        File.WriteAllText(Path.Combine(folder, "Logs", "eqlog_Ream_Frostreaver.txt"), string.Empty);
        int restarts = 0;
        h.Vm.ConfigureUpdateInstall(new FakeInstaller("new"), null, (_, _) => restarts++);
        h.Dialogs.EqFolder = folder;
        h.Dialogs.MovedAnswer = answer;

        await h.Vm.SetEqFolderCommand.ExecuteAsync(null);

        Assert.Equal($"1 of 1 from {gone} to {folder}", h.Dialogs.MovedQuestion);
        Assert.Equal(answer == FolderMoveChoice.Moved ? 1 : 0, restarts);
        Assert.Equal(answer == FolderMoveChoice.Different ? folder : gone, h.Vm.EqFolderPath);
        EqFolderMoveResult? moved = answer == FolderMoveChoice.Moved ? EqFolderMove.Apply(h.Dir) : null;
        if (answer == FolderMoveChoice.Moved)
        {
            Assert.Equal(new EqFolderMoveResult(gone, folder, null), moved);
            AppSettings saved = new AppSettingsService(h.SettingsPath).Load();
            Assert.Equal(folder, saved.EqFolderPath);
            Assert.Equal(Path.Combine(folder, "Logs", "eqlog_Ream_Frostreaver.txt"), Assert.Single(saved.WatchedLogs).FilePath);
        }
    }
}
