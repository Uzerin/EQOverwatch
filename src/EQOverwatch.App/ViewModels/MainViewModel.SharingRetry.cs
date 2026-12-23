using CommunityToolkit.Mvvm.Input;

namespace EQOverwatch.App.ViewModels;

// A sharing problem is tried again without restarting the app: on its own every 15 minutes, or at once by clicking the red Sharing light
// (or Retry now in Settings, Sharing).
public sealed partial class MainViewModel
{
    private static readonly TimeSpan SharingAutoRetryEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SharingRetryGap = TimeSpan.FromSeconds(30);

    private DateTime _sharingRetryAtUtc = DateTime.MaxValue;
    private DateTime _lastSharingRetryUtc = DateTime.MinValue;

    /// <summary>True while some part of sharing failed its last try (the light is red).</summary>
    public bool HasSharingProblem => _sharingErrors.Count > 0;

    /// <summary>Click on the red Sharing light, or Retry now: a whole shared sync at once.</summary>
    [RelayCommand]
    private Task RetrySharing()
    {
        DateTime now = DateTime.UtcNow;
        if (!HasSharingProblem || now - _lastSharingRetryUtc < SharingRetryGap)
        {
            return Task.CompletedTask;
        }

        return RunSharingRetry(now);
    }

    private Task RunSharingRetry(DateTime nowUtc)
    {
        _lastSharingRetryUtc = nowUtc;
        _sharingRetryAtUtc = nowUtc + SharingAutoRetryEvery; // put back to "never" when the try works
        SharingLightTip = "Sharing: trying again…";
        _nextNamedDeleteUtc = DateTime.MinValue;
        RefreshNamedDeletes(nowUtc);
        StartSharedSync(download: true, upload: true, nowUtc);
        return SharedDropsTask = SyncSharedDropsAsync();
    }

    /// <summary>Every tick: tries a failed part of sharing again once its 15 minutes are up.</summary>
    private void RefreshSharingRetry(DateTime nowUtc)
    {
        if (HasSharingProblem && nowUtc >= _sharingRetryAtUtc && !_sharedDropsBusy)
        {
            RunSharingRetry(nowUtc);
        }
    }

    /// <summary>Called by ReportSharing after the errors changed.</summary>
    private void NoteSharingProblems()
    {
        if (_sharingErrors.Count == 0)
        {
            _sharingRetryAtUtc = DateTime.MaxValue;
        }
        else if (_sharingRetryAtUtc == DateTime.MaxValue)
        {
            _sharingRetryAtUtc = DateTime.UtcNow + SharingAutoRetryEvery;
        }

        OnPropertyChanged(nameof(HasSharingProblem));
    }
}
