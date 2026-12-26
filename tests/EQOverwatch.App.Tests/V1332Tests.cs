using System.IO;
using EQOverwatch.Core.Updates;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    // ───────────────────────────── installing on close ─────────────────────────────

    private sealed class CountingInstaller : IUpdateInstaller
    {
        public int Calls;
        public string? Fail;

        public Task<string> PrepareAsync(UpdateAssets assets, string stagingDirectory, IProgress<string>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail is not null)
            {
                throw new UpdateInstallException(Fail);
            }

            Directory.CreateDirectory(stagingDirectory);
            string exe = Path.Combine(stagingDirectory, UpdateInstaller.ExeName);
            File.WriteAllText(exe, "new" + Calls);
            return Task.FromResult(exe);
        }
    }

    private static async Task<(string Exe, CountingInstaller Installer)> WithUpdate(Harness h, string version = "v9.0.1")
    {
        string exe = Path.Combine(h.Dir, UpdateInstaller.ExeName);
        File.WriteAllText(exe, "old");
        var installer = new CountingInstaller();
        h.Vm.ConfigureUpdateInstall(installer, exe, (_, _) => { });
        h.Updates.Result = Newer(version) with { Assets = new UpdateAssets("EQOverwatch.zip", "https://example.invalid/z", "https://example.invalid/h") };
        await h.Vm.StartUpdateCheckAsync();
        return (exe, installer);
    }

    [Fact]
    public async Task A_new_version_downloads_in_the_background_and_installs_on_close()
    {
        using var h = new Harness();
        (string exe, CountingInstaller installer) = await WithUpdate(h);
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);

        Assert.True(h.Vm.IsUpdateReady);
        Assert.Equal("Ready. It installs when you close the app.", h.Vm.UpdateInstallHint);
        Assert.Equal("old", File.ReadAllText(exe)); // nothing changes while the app is open

        await h.Vm.TickBackgroundDownload(DateTime.UtcNow.AddDays(1));
        Assert.Equal(1, installer.Calls); // downloaded once

        h.Vm.DismissUpdateCommand.Execute(null); // Later only hides the bar
        h.Vm.Shutdown();
        Assert.True(h.Vm.InstallOnClose(() => false));
        Assert.Equal("new1", File.ReadAllText(exe));
        Assert.Null(h.Vm.UpdateShutdownError);
    }

    [Fact]
    public async Task Nothing_downloads_in_combat_when_skipped_or_when_switched_off()
    {
        using var h = new Harness();
        (string exe, CountingInstaller installer) = await WithUpdate(h);

        h.Vm.IsInCombat = true;
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);
        h.Vm.IsInCombat = false;
        h.Vm.InstallUpdatesOnClose = false;
        Assert.False(h.Saved().InstallUpdatesOnClose);
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);
        h.Vm.InstallUpdatesOnClose = true;
        h.Vm.CheckForUpdates = false;
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);
        h.Vm.CheckForUpdates = true;
        Assert.Equal(0, installer.Calls);

        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);
        Assert.Equal(1, installer.Calls);

        h.Vm.SkipUpdateVersionCommand.Execute(null); // skipped after it was downloaded: not installed
        Assert.Equal(string.Empty, h.Vm.UpdateInstallHint);
        Assert.False(h.Vm.InstallOnClose(() => false));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public async Task A_copy_opened_while_closing_or_a_missing_download_keeps_the_old_version()
    {
        using var h = new Harness();
        (string exe, _) = await WithUpdate(h);
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);

        Assert.False(h.Vm.InstallOnClose(() => true));
        File.Delete(Path.Combine(h.Dir, UpdateSwapper.StagingFolderName, UpdateInstaller.ExeName));
        Assert.False(h.Vm.InstallOnClose(() => false));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public async Task A_failed_download_is_tried_again_after_an_hour_and_a_newer_version_replaces_it()
    {
        using var h = new Harness();
        (string exe, CountingInstaller installer) = await WithUpdate(h);
        DateTime now = DateTime.UtcNow;
        installer.Fail = "No connection.";
        await h.Vm.TickBackgroundDownload(now);
        Assert.Contains("No connection.", h.Vm.UpdateStatus);
        Assert.False(h.Vm.IsUpdateReady);

        installer.Fail = null;
        await h.Vm.TickBackgroundDownload(now.AddMinutes(10));
        Assert.Equal(1, installer.Calls);
        await h.Vm.TickBackgroundDownload(now.AddMinutes(61));
        Assert.True(h.Vm.IsUpdateReady);

        h.Updates.Result = h.Updates.Result with { LatestVersion = "v9.0.2" };
        await h.Vm.CheckUpdatesNowCommand.ExecuteAsync(null);
        Assert.False(h.Vm.IsUpdateReady); // the older download is not installed any more
        await h.Vm.TickBackgroundDownload(now.AddHours(3));
        Assert.True(h.Vm.InstallOnClose(() => false));
        Assert.Equal("new3", File.ReadAllText(exe));
    }

    [Fact]
    public async Task Install_update_uses_the_version_already_downloaded()
    {
        using var h = new Harness();
        (string exe, CountingInstaller installer) = await WithUpdate(h);
        await h.Vm.TickBackgroundDownload(DateTime.UtcNow);
        h.Dialogs.ConfirmAnswer = true;
        await h.Vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal(1, installer.Calls);
        Assert.Equal("new1", File.ReadAllText(exe));
    }
}
