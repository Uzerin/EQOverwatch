using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Updates;

namespace EQOverwatch.App.ViewModels;

/// <summary>"A new version is available": checks GitHub when the app opens and shows a banner with a link to the release page.</summary>
public sealed partial class MainViewModel
{
    private string _latestVersion = string.Empty;
    private string _updateUrl = string.Empty;
    private string _skippedUpdateVersion = string.Empty;

    /// <summary>True while the "update available" banner is showing.</summary>
    [ObservableProperty]
    private bool _isUpdateAvailable;

    /// <summary>"EQ Overwatch v1.0.12 is available (you have v1.0.11)."</summary>
    [ObservableProperty]
    private string _updateMessage = string.Empty;

    /// <summary>The start of the new release's notes.</summary>
    [ObservableProperty]
    private string _updateNotes = string.Empty;

    /// <summary>The result of the last check, for the Settings tab.</summary>
    [ObservableProperty]
    private string _updateStatus = string.Empty;

    /// <summary>Check for a newer version when the app opens.</summary>
    [ObservableProperty]
    private bool _checkForUpdates = true;

    private IUpdateInstaller? _updateInstaller;
    private string _installExePath = string.Empty;
    private Action<string, bool>? _restartApp;
    private UpdateAssets? _updateAssets;

    /// <summary>
    /// Switches on the "Install update" button. <paramref name="exePath"/> is the running EQOverwatch.exe; <paramref name="restart"/> starts it
    /// again and ends this process at once. It is called after settings are saved and the exe swapped; its second argument is false when
    /// the swap failed and the old version was kept.
    /// </summary>
    public void ConfigureUpdateInstall(IUpdateInstaller installer, string? exePath, Action<string, bool> restart)
    {
        _updateInstaller = installer;
        _restartApp = restart;
        _installExePath = !string.IsNullOrWhiteSpace(exePath)
                          && Path.GetFileName(exePath).Equals(UpdateInstaller.ExeName, StringComparison.OrdinalIgnoreCase)
            ? exePath
            : string.Empty;
        RefreshInstallState();
    }

    /// <summary>The folder EQOverwatch.exe runs from, which an install would replace the exe in (empty when it cannot be installed).</summary>
    public string UpdateInstallFolder => _installExePath.Length == 0 ? string.Empty : Path.GetDirectoryName(_installExePath) ?? string.Empty;

    /// <summary>True when the new release can be installed from the app: it carries a checksum and this is the real exe.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _updateCanInstall;

    /// <summary>True while a combat line has been seen in the last few seconds. The install is not offered then.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isInCombat;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isInstallingUpdate;

    /// <summary>"Not available during combat" or the install progress; empty otherwise.</summary>
    [ObservableProperty]
    private string _updateInstallHint = string.Empty;

    partial void OnIsInCombatChanged(bool value)
    {
        RefreshInstallHint();
        _maps?.RefreshPackButton();
    }

    partial void OnIsInstallingUpdateChanged(bool value) => RefreshInstallHint();

    private void RefreshInstallState()
    {
        UpdateCanInstall = _updateAssets is not null && _updateInstaller is not null && _installExePath.Length > 0;
        OnPropertyChanged(nameof(UpdateInstallFolder));
    }

    private void RefreshInstallHint()
    {
        if (!IsInstallingUpdate)
        {
            UpdateInstallHint = IsInCombat && UpdateCanInstall ? "Installing is not available during combat."
                : IsUpdateReady ? "Ready. It installs when you close the app."
                : string.Empty;
        }
    }

    // ───────────────────────────── installing on close ─────────────────────────────

    /// <summary>After a failed background download, how long until the next try.</summary>
    private static readonly TimeSpan BackgroundDownloadRetry = TimeSpan.FromHours(1);

    private string _readyExe = string.Empty;
    private string _readyVersion = string.Empty;
    private DateTime _nextBackgroundDownloadUtc = DateTime.MinValue;
    private Task _backgroundDownload = Task.CompletedTask;

    /// <summary>Download new versions in the background and put them in place when the app closes.</summary>
    [ObservableProperty]
    private bool _installUpdatesOnClose = true;

    partial void OnInstallUpdatesOnCloseChanged(bool value)
    {
        RefreshInstallHint();
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>True when the latest version is downloaded and checked, and closing the app will install it.</summary>
    public bool IsUpdateReady => InstallUpdatesOnClose && CheckForUpdates && HasDownloaded && !IsLatestSkipped;

    private bool HasDownloaded => _readyExe.Length > 0 && _readyVersion == _latestVersion && File.Exists(_readyExe);

    private bool IsLatestSkipped => _latestVersion.Equals(_skippedUpdateVersion, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Called on every refresh: outside combat, downloads and checks a new version that is not skipped, so closing the app can install it.
    /// Returns the download's task, or a completed one when nothing was started.
    /// </summary>
    public Task TickBackgroundDownload(DateTime nowUtc)
    {
        if (!InstallUpdatesOnClose || !CheckForUpdates || !UpdateCanInstall || IsInCombat || IsInstallingUpdate || nowUtc < _nextBackgroundDownloadUtc
            || !_backgroundDownload.IsCompleted || _readyVersion == _latestVersion || IsLatestSkipped)
        {
            return Task.CompletedTask;
        }

        _nextBackgroundDownloadUtc = nowUtc + BackgroundDownloadRetry;
        return _backgroundDownload = DownloadInBackgroundAsync(_updateAssets!, _latestVersion);
    }

    private async Task DownloadInBackgroundAsync(UpdateAssets assets, string version)
    {
        _readyExe = _readyVersion = string.Empty; // an older download is replaced
        try
        {
            string staging = Path.Combine(UpdateInstallFolder, UpdateSwapper.StagingFolderName);
            IUpdateInstaller installer = _updateInstaller!;
            _readyExe = await Task.Run(() => installer.PrepareAsync(assets, staging, null, CancellationToken.None));
            _readyVersion = version;
            if (IsUpdateReady)
            {
                UpdateStatus = $"{version} is ready and installs when you close the app.";
            }
        }
        catch (Exception ex) when (ex is UpdateInstallException or IOException or UnauthorizedAccessException)
        {
            UpdateStatus = $"{version} could not be downloaded: {ex.Message} It tries again in an hour.";
        }

        RefreshInstallHint();
    }

    /// <summary>
    /// The last step of closing: puts the downloaded version in place, so the next start opens it. True when the program file was replaced
    /// (the process must then end at once). On failure the old version stays; <see cref="UpdateShutdownError"/> says why.
    /// </summary>
    /// <param name="otherCopyRunning">True while another copy runs from this folder (opened while this one closes): then nothing is replaced.</param>
    public bool InstallOnClose(Func<bool> otherCopyRunning)
    {
        if (!IsUpdateReady || otherCopyRunning())
        {
            return false;
        }

        try
        {
            UpdateSwapper.Swap(_installExePath, _readyExe);
            _readyExe = string.Empty;
            return true;
        }
        catch (UpdateInstallException ex)
        {
            UpdateShutdownError = ex;
            return false;
        }
    }

    private bool CanInstallUpdate() => UpdateCanInstall && !IsInCombat && !IsInstallingUpdate;

    /// <summary>The confirmation text: which version, which folder, and what will happen.</summary>
    public string InstallConfirmationText(string version) =>
        $"Install {AppName} {version} now?\n\n" +
        $"{AppName} will close, replace EQOverwatch.exe in this folder:\n{UpdateInstallFolder}\nand start again.\n\n" +
        "Your settings and saved buff timers are kept. The download is checked against the SHA-256 checksum published with the release, " +
        "and nothing is installed if it does not match." + NotesForConfirmation();

    private string NotesForConfirmation()
    {
        string notes = _latestNotes.Trim();
        if (notes.Length == 0)
        {
            return string.Empty;
        }

        const int max = 700;
        return "\n\nWhat's new:\n" + (notes.Length > max ? notes[..max].TrimEnd() + "…" : notes);
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdate()
    {
        if (_updateInstaller is null || _updateAssets is null || _installExePath.Length == 0 || IsInCombat)
        {
            return;
        }

        if (!_dialogs.Confirm($"Install {_latestVersion}", InstallConfirmationText(_latestVersion)))
        {
            return;
        }

        IsInstallingUpdate = true;
        string staging = Path.Combine(UpdateInstallFolder, UpdateSwapper.StagingFolderName);
        try
        {
            var progress = new Progress<string>(text => UpdateInstallHint = text);
            if (!_backgroundDownload.IsCompleted)
            {
                UpdateInstallHint = "Downloading…";
                await _backgroundDownload; // it uses the same folder
            }

            string newExe = HasDownloaded
                ? _readyExe
                : await _updateInstaller.PrepareAsync(_updateAssets, staging, progress, CancellationToken.None);

            if (IsInCombat)
            {
                throw new UpdateInstallException("A fight started while the update was downloading, so it was not installed. Try again after the fight.");
            }

            InstallSwapStarted?.Invoke();
            UpdateInstallHint = "Restarting…";

            // Save and close everything while the old exe is still in place: closing loads parts of the program (speech, for one) from
            // EQOverwatch.exe, which fails once the new version has taken its place. Whatever goes wrong here, the restart still happens.
            try
            {
                Shutdown();
            }
            catch (Exception ex)
            {
                UpdateShutdownError = ex;
            }

            bool installed = true;
            try
            {
                UpdateSwapper.Swap(_installExePath, newExe);
            }
            catch (UpdateInstallException ex)
            {
                installed = false; // the old exe is back in place: it opens again and says the update was not installed
                UpdateShutdownError = ex;
            }

            // Start the new copy (or the old one again) and end this process at once: nothing more runs from the swapped file.
            _restartApp?.Invoke(_installExePath, installed);
        }
        catch (UpdateInstallException ex)
        {
            UpdateStatus = ex.Message;
            StatusMessage = ex.Message;
            UpdateInstallHint = ex.Message;
            IsInstallingUpdate = false;
        }
    }

    /// <summary>Raised after the download is checked, just before the app closes to install it (tests use it to see the order).</summary>
    public event Action? InstallSwapStarted;

    /// <summary>What went wrong while closing for an update, or why the swap failed (written to the crash log by the app).</summary>
    public Exception? UpdateShutdownError { get; private set; }

    /// <summary>Shown when this copy was opened again because an update could not be put in place.</summary>
    public void ReportFailedUpdate()
    {
        const string text = "The update couldn't be installed, so the previous version was opened again. Try Install update again later.";
        UpdateStatus = text;
        StatusMessage = text;
    }

    /// <summary>Completes when the last update check has finished.</summary>
    public Task UpdateCheckTask { get; private set; } = Task.CompletedTask;

    /// <summary>Hours between checks while the app stays open; 0 checks only at launch.</summary>
    [ObservableProperty]
    private int _updateCheckHours = 4;

    private DateTime _nextUpdateCheckUtc = DateTime.MinValue;
    private string _announcedVersion = string.Empty;
    private string _latestNotes = string.Empty;

    /// <summary>The most players each table of the Discord fight picture shows.</summary>
    [ObservableProperty]
    private int _discordPictureRows = EQOverwatch.App.Services.EncounterImageRenderer.DefaultMaxRows;

    partial void OnDiscordPictureRowsChanged(int value)
    {
        int clamped = Math.Clamp(value, EQOverwatch.App.Services.EncounterImageRenderer.LeastRows, EQOverwatch.App.Services.EncounterImageRenderer.MostRows);
        if (clamped != value)
        {
            DiscordPictureRows = clamped;
            return;
        }

        EQOverwatch.App.Services.EncounterImageRenderer.MaxRows = value;
        if (!_restoring)
        {
            RequestSave();
        }
    }

    partial void OnUpdateCheckHoursChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 168);
        if (clamped != value)
        {
            UpdateCheckHours = clamped;
            return;
        }

        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>
    /// Called on every refresh: when <see cref="UpdateCheckHours"/> have passed since the last check, looks again for a newer version
    /// (a version already announced, or skipped, does not bring the banner back). Returns the check's task, or a completed one when none was due.
    /// </summary>
    public Task TickUpdateCheck(DateTime nowUtc)
    {
        if (_updateChecker is null || !CheckForUpdates || UpdateCheckHours <= 0 || _nextUpdateCheckUtc == DateTime.MinValue
            || nowUtc < _nextUpdateCheckUtc || !UpdateCheckTask.IsCompleted)
        {
            return Task.CompletedTask;
        }

        _nextUpdateCheckUtc = nowUtc.AddHours(UpdateCheckHours);
        return UpdateCheckTask = RunUpdateCheckAsync(manual: false, background: true);
    }

    partial void OnCheckForUpdatesChanged(bool value)
    {
        RefreshInstallHint();
        if (!_restoring)
        {
            RequestSave();
        }
    }

    /// <summary>The check done once when the app opens (does nothing when update checks are switched off).</summary>
    public Task StartUpdateCheckAsync()
    {
        _nextUpdateCheckUtc = DateTime.UtcNow.AddHours(Math.Max(1, UpdateCheckHours));
        return UpdateCheckTask = RunUpdateCheckAsync(manual: false);
    }

    [RelayCommand]
    private Task CheckUpdatesNow() => UpdateCheckTask = RunUpdateCheckAsync(manual: true);

    private async Task RunUpdateCheckAsync(bool manual, bool background = false)
    {
        if (_updateChecker is null || (!manual && !CheckForUpdates))
        {
            return;
        }

        _ = Maps.CheckPackUpdateAsync(); // a newer Overwatch map pack shows on the Maps tab's button
        _ = CheckGameNotesAsync(); // new patch and hotfix notes for the Game Updates tab
        _ = CheckNewsAsync(); // and new posts for its News tab

        if (!background)
        {
            UpdateStatus = "Checking for updates…";
        }
        UpdateCheckResult result;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            result = await _updateChecker.CheckAsync(AppVersion, timeout.Token);
        }
        catch (Exception ex)
        {
            result = new UpdateCheckResult(UpdateCheckStatus.Failed, Error: ex.Message);
        }

        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable:
                _latestVersion = result.LatestVersion;
                _updateUrl = result.Url;
                _updateAssets = result.Assets;
                _latestNotes = result.Notes ?? string.Empty;
                RefreshInstallState();
                bool skipped = !manual && (result.LatestVersion.Equals(_skippedUpdateVersion, StringComparison.OrdinalIgnoreCase)
                                           || (background && result.LatestVersion.Equals(_announcedVersion, StringComparison.OrdinalIgnoreCase)));
                UpdateStatus = IsUpdateReady ? $"{result.LatestVersion} is ready and installs when you close the app."
                    : !manual && IsLatestSkipped ? $"{result.LatestVersion} is available (you chose to skip it)."
                    : $"{result.LatestVersion} is available.";
                if (!skipped)
                {
                    UpdateMessage = $"{AppName} {result.LatestVersion} is available (you have {AppVersion}).";
                    UpdateNotes = result.Notes ?? string.Empty;
                    _announcedVersion = result.LatestVersion;
                    IsUpdateAvailable = true;
                }

                break;

            case UpdateCheckStatus.UpToDate:
                UpdateStatus = $"You have the latest version ({AppVersion}).";
                break;

            case UpdateCheckStatus.NoReleases:
                UpdateStatus = "No newer version has been published yet.";
                break;

            default:
                if (!background)
                {
                    UpdateStatus = $"Could not check for updates: {result.Error}";
                }
                break;
        }
    }

    /// <summary>The top bar's Overwatch Discord button: opens the server's invite in the browser.</summary>
    [RelayCommand]
    private void OpenDiscord()
    {
        try
        {
            _openUrl?.Invoke(AppInfo.DiscordUrl);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open {AppInfo.DiscordUrl}: {ex.Message}";
        }
    }

    /// <summary>Opens the new release's page in the browser.</summary>
    [RelayCommand]
    private void OpenUpdate()
    {
        string url = string.IsNullOrWhiteSpace(_updateUrl) ? AppInfo.ReleasesUrl : _updateUrl;
        try
        {
            _openUrl?.Invoke(url);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open {url}: {ex.Message}";
        }
    }

    /// <summary>Hides the banner until the next time the app opens.</summary>
    [RelayCommand]
    private void DismissUpdate() => IsUpdateAvailable = false;

    /// <summary>Hides the banner and does not announce this version again (a newer one still will be).</summary>
    [RelayCommand]
    private void SkipUpdateVersion()
    {
        _skippedUpdateVersion = _latestVersion;
        IsUpdateAvailable = false;
        RefreshInstallHint();
        RequestSave();
    }
}
