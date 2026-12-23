using System.Net.Http;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.ViewModels;

// One id for everything anonymous (drops, raid boss ticks, leveling, mob stats, zone bonuses, hot zones and the player count) and another
// for what carries names (Server First, the class ranking, phone items, Discord webhooks). Before 1.30.1 the drops, the rest and the
// player count each had their own, so one player was counted up to three times.
public partial class MainViewModel
{
    private static readonly TimeSpan IdMergeRetry = TimeSpan.FromHours(1);

    private string _namedId = string.Empty;
    private string _namedKey = string.Empty;
    private bool _idsMerged = true;
    private bool _idMergeBusy;
    private string? _idMergeAgainFor;
    private DateTime _nextIdMergeUtc = DateTime.MinValue;

    /// <summary>The last merge of the ids (for tests).</summary>
    public Task IdMergeTask { get; private set; } = Task.CompletedTask;

    /// <summary>The id anonymous data but drops goes under: until the service merged them, the one it always used.</summary>
    private string AnonymousId => _idsMerged ? _sharedDropsId : _namedId;

    private string AnonymousKey => _idsMerged ? _sharedDropsKey : _namedKey;

    private void RestoreSharingIds(Core.Settings.AppSettings settings)
    {
        // Nothing was ever sent under the other ids: there is nothing to merge.
        _idsMerged = settings.SharingIdsMerged || (string.IsNullOrEmpty(settings.LevelingId) && string.IsNullOrEmpty(settings.PlayerCountId));
        _idMergeAgainFor = null;
        _nextIdMergeUtc = DateTime.MinValue;
    }

    private void EnsureAnonymousId()
    {
        if (_idsMerged)
        {
            EnsureSharedDropsInstall();
        }
        else
        {
            EnsureNamedId();
        }
    }

    private void EnsureNamedId()
    {
        if (_namedId.Length == 0 || _namedKey.Length == 0)
        {
            (_namedId, _namedKey) = HttpSharedDropsService.NewInstall();
            RequestSave();
        }
    }

    /// <summary>The id the player count goes under.</summary>
    private string PlayerCountIdNow()
    {
        if (_idsMerged)
        {
            EnsureSharedDropsInstall();
            return _sharedDropsId;
        }

        if (_playerCountId.Length == 0)
        {
            _playerCountId = HttpSharedDropsService.NewInstall().Id;
            RequestSave();
        }

        return _playerCountId;
    }

    /// <summary>
    /// Asks the service to merge the ids, once (hourly until it does). It is asked once more an hour later, for anything that was still
    /// on its way under an old id.
    /// </summary>
    private void RefreshSharingIds(DateTime nowUtc)
    {
        if (_sharedDrops is null || _idMergeBusy || nowUtc < _nextIdMergeUtc || (_idsMerged && _idMergeAgainFor is null)
            || !(AnonymousSharing || CountMeIn)) // switched off: nothing is sent, and taking data down works under the old ids
        {
            return;
        }

        _nextIdMergeUtc = nowUtc + IdMergeRetry;
        IdMergeTask = MergeSharingIdsAsync(_sharedDrops);
    }

    private async Task MergeSharingIdsAsync(ISharedDropsService service)
    {
        _idMergeBusy = true;
        try
        {
            EnsureSharedDropsInstall();
            string count = _idMergeAgainFor ?? _playerCountId;
            if (!await service.MergeIdsAsync(_sharedDropsId, _sharedDropsKey, _namedId, _namedKey, count))
            {
                return;
            }

            if (_sharingErrors.ContainsKey("Sharing ids"))
            {
                ReportSharing("Sharing ids", null);
            }

            if (_idsMerged)
            {
                _idMergeAgainFor = null;
                return;
            }

            _idsMerged = true;
            _idMergeAgainFor = count;
            _playerCountId = string.Empty;
            RequestSave();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ReportSharing("Sharing ids", ex.Message, ex); // tried again in an hour; until then everything goes on under the old ids
        }
        finally
        {
            _idMergeBusy = false;
        }
    }
}
