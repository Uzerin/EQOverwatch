using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Sync;

namespace EQOverwatch.App.ViewModels;

// Multi-PC character data: this PC either receives other PCs' /outputfile files (Host) or sends its own to the main PC (Send).
public sealed partial class MainViewModel
{
    public IReadOnlyList<string> SyncModes { get; } = new[]
    {
        "Off",
        "Main PC: receive from my other PCs",
        "Other PC: send to my main PC",
    };

    private string? _remoteDirectory;
    private CharacterSyncHost? _syncHost;
    private CharacterSyncSender? _syncSender;
    private volatile string? _syncStatusPending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSyncHostMode))]
    [NotifyPropertyChangedFor(nameof(IsSyncSendMode))]
    private int _syncModeIndex;

    public bool IsSyncHostMode => SyncModeIndex == 1;
    public bool IsSyncSendMode => SyncModeIndex == 2;

    [ObservableProperty]
    private string _syncCode = string.Empty;

    [ObservableProperty]
    private string _syncPcName = Environment.MachineName;

    [ObservableProperty]
    private string _syncHostAddress = string.Empty;

    [ObservableProperty]
    private string _syncStatus = "Off. Character files stay on this PC.";

    /// <summary>An other PC also sends its new log lines to the main PC.</summary>
    [ObservableProperty]
    private bool _syncLiveLogs = true;

    /// <summary>Which characters' log lines are being sent (other PC) or received (main PC).</summary>
    [ObservableProperty]
    private string _syncLiveStatus = string.Empty;

    private volatile string? _syncLiveStatusPending;
    private readonly Dictionary<string, (string Pc, DateTime At)> _liveLogsFrom = new(StringComparer.OrdinalIgnoreCase);

    partial void OnSyncLiveLogsChanged(bool value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    partial void OnSyncModeIndexChanged(int value)
    {
        if (_restoring)
        {
            return;
        }

        RequestSave();
        ApplySyncMode();
    }

    partial void OnSyncCodeChanged(string value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    partial void OnSyncPcNameChanged(string value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    partial void OnSyncHostAddressChanged(string value)
    {
        if (!_restoring)
        {
            RequestSave();
        }
    }

    private static string SyncModeToText(int index) => index switch { 1 => "Host", 2 => "Send", _ => "Off" };

    private static int SyncModeFromText(string? text) => text switch { "Host" => 1, "Send" => 2, _ => 0 };

    /// <summary>Starts or stops the listener or sender to match the chosen mode.</summary>
    private void ApplySyncMode()
    {
        StopSync();
        switch (SyncModeIndex)
        {
            case 1:
                if (SyncSettingsCode().Length == 0)
                {
                    SyncCode = SyncProtocol.NewCode();
                }

                string folder = _remoteDirectory ?? Path.Combine(Path.GetTempPath(), "eqo-remote");
                var host = new CharacterSyncHost(folder, () => SyncCode);
                host.StatusChanged += message => _syncStatusPending = message;
                host.Received += OnSyncReceived;
                host.BundleReceived += OnSyncBundle;
                host.LogLinesReceived += OnSyncLogLines;
                _syncHost = host;
                host.Start();
                break;
            case 2:
                var sender = new CharacterSyncSender(
                    () => EqFolderPath,
                    () => SyncCode,
                    () => string.IsNullOrWhiteSpace(SyncPcName) ? Environment.MachineName : SyncPcName,
                    () => SyncHostAddress ?? string.Empty,
                    loot: () => _pipeline.Loot.Entries,
                    money: () => _pipeline.Loot.Money,
                    attendance: () => _raidRoster.Records(),
                    live: () => SyncLiveLogs);
                sender.StatusChanged += message => _syncStatusPending = message;
                sender.LiveStatusChanged += message => _syncLiveStatusPending = message;
                _syncSender = sender;
                SyncStatus = "Looking for the main PC…";
                sender.Start();
                break;
            default:
                SyncStatus = "Off. Character files stay on this PC.";
                break;
        }
    }

    /// <summary>
    /// Called on a background thread with another PC's new log lines: makes sure the main PC watches its copy of that log, then adds
    /// the lines, so DPS, triggers, timers and overlays read them as if the log were on this PC.
    /// </summary>
    public void OnSyncLogLines(string pc, string path, IReadOnlyList<string> lines)
    {
        void Watch()
        {
            if (!Logs.Any(l => string.Equals(l.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
            {
                Logs.Add(new WatchedLogConfig(path) { IsTriggerEnabled = true });
            }
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(Watch);
        }
        else
        {
            Watch();
        }

        RemoteLogMirror.Append(path, lines);
        lock (_liveLogsFrom)
        {
            DateTime now = DateTime.UtcNow;
            _liveLogsFrom[EQOverwatch.Core.Parsing.LogFileName.GetCharacterName(path)] = (pc, now);
            var live = _liveLogsFrom.Where(kv => now - kv.Value.At < TimeSpan.FromSeconds(60))
                .GroupBy(kv => kv.Value.Pc, StringComparer.OrdinalIgnoreCase)
                .Select(g => string.Join(", ", g.Select(kv => kv.Key).Order(StringComparer.OrdinalIgnoreCase)) + " from " + g.Key);
            _syncLiveStatusPending = "Live: " + string.Join("; ", live) + ".";
        }
    }

    private string SyncSettingsCode() => SyncProtocol.NormalizeCode(SyncCode);

    private void StopSync()
    {
        _syncHost?.Dispose();
        _syncHost = null;
        _syncSender?.Dispose();
        _syncSender = null;
        _syncLiveStatusPending = null;
        SyncLiveStatus = string.Empty;
    }

    /// <summary>Called on a background thread when another PC's files arrive: reads them like any other output file.</summary>
    private void OnSyncReceived(string pc, IReadOnlyList<string> paths)
    {
        foreach (string path in paths)
        {
            _characterData.Import(path, pc);
        }
    }

    /// <summary>Called on a background thread: merges the loot, money and raid records another PC sent.</summary>
    private void OnSyncBundle(string pc, SyncBundle bundle)
    {
        _pipeline.Loot.Merge(bundle.Loot, bundle.Money);
        _raidRoster.Merge(bundle.Attendance);
    }

    /// <summary>Called from <see cref="Refresh"/>: shows the last message from the sync threads.</summary>
    private void RefreshSyncStatus()
    {
        string? pending = _syncStatusPending;
        if (pending is not null)
        {
            _syncStatusPending = null;
            SyncStatus = pending;
        }

        string? live = _syncLiveStatusPending;
        if (live is not null)
        {
            _syncLiveStatusPending = null;
            SyncLiveStatus = live;
        }
    }

    [RelayCommand]
    private void NewSyncCode()
    {
        SyncCode = SyncProtocol.NewCode();
        SyncStatus = "New pairing code made. Type it into your other PCs; PCs using the old code are no longer accepted.";
    }

    [RelayCommand]
    private void CopySyncCode()
    {
        if (SyncSettingsCode().Length == 0)
        {
            return;
        }

        try
        {
            _clipboard.SetText(SyncCode);
            SyncStatus = "Pairing code copied.";
        }
        catch (Exception ex)
        {
            SyncStatus = $"The clipboard could not be used: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SendCharacterFilesNowAsync()
    {
        if (_syncSender is null)
        {
            SyncStatus = "Switch this PC to \"Other PC: send to my main PC\" first.";
            return;
        }

        SyncStatus = "Sending…";
        await _syncSender.SendNowAsync();
    }

    [RelayCommand]
    private async Task FindMainPcAsync()
    {
        SyncStatus = "Looking for the main PC…";
        System.Net.IPAddress? found = await CharacterSyncSender.DiscoverHostAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
        if (found is null)
        {
            SyncStatus = "No main PC answered. Check it is running Overwatch in Main PC mode, or type its address.";
            return;
        }

        SyncStatus = $"Found the main PC at {found}.";
    }
}
