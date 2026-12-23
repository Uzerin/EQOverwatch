using System.Net.Http;
using CommunityToolkit.Mvvm.Input;

namespace EQOverwatch.App.ViewModels;

// Settings › Sharing: Server First and the Server Class Ranking share names. Both need Anonymous Sharing, and turning one off deletes
// what was shared for it. Anonymous data is never deleted.
public partial class MainViewModel
{
    private const string AlsoTurnsOnAnonymous = "\n\nThis also turns on Anonymous Sharing.";

    private static readonly TimeSpan NamedDeleteRetry = TimeSpan.FromMinutes(15);

    /// <summary>The question for a sharing switch was already answered (another prompt covered it).</summary>
    private bool _sharingAsked;

    /// <summary>What was shared for Server First or the ranking still has to be deleted (kept in the settings until it worked).</summary>
    private bool _firstsDeletePending;
    private bool _rankingDeletePending;
    private bool _namedDeleteBusy;
    private DateTime _nextNamedDeleteUtc;

    /// <summary>The last deletion of Server First and ranking data (for tests).</summary>
    public Task NamedDeleteTask { get; private set; } = Task.CompletedTask;

    /// <summary>Asks unless another prompt already covered it.</summary>
    private bool ConfirmSharing(string title, string message) => _sharingAsked || _dialogs.Confirm(title, message);

    /// <summary>Puts a sharing switch back after "No", without its change doing anything.</summary>
    private void PutBack(Action change)
    {
        _restoring = true;
        try
        {
            change();
        }
        finally
        {
            _restoring = false;
        }
    }

    private void TurnOnAnonymousForNamed()
    {
        if (!AnonymousSharing)
        {
            AnonymousSharing = true;
        }
    }

    /// <summary>Turns Server First and the ranking off without asking again; what was shared for them is deleted.</summary>
    private void TurnOffNamedSharing()
    {
        _sharingAsked = true;
        try
        {
            ShareServerFirsts = false;
            ParticipateClassRanking = false;
        }
        finally
        {
            _sharingAsked = false;
        }
    }

    [RelayCommand]
    private void DeleteMyData()
    {
        if (!_dialogs.Confirm("Delete my data?",
                "This deletes your Server First and Server Class Ranking data, on every server, and turns both off."))
        {
            return;
        }

        TurnOffNamedSharing();
        DeleteNamed(firsts: true, ranking: true); // also what was shared before a switch was turned off in an older version
    }

    /// <summary>
    /// At start-up: Server First and the ranking need Anonymous Sharing since 1.30.2. Either answer settles it, so it is asked once.
    /// </summary>
    public void AskForAnonymousSharing()
    {
        if (_restoring || _isShutDown || AnonymousSharing || !(ShareServerFirsts || ParticipateClassRanking))
        {
            return;
        }

        bool yes = _dialogs.Confirm("Turn on Anonymous Sharing?",
            "Server First and the Server Class Ranking now need Anonymous Sharing.\n\nYes: turns it on. No names are sent with it.\n" +
            "No: turns off Server First and the Server Class Ranking and deletes the data you shared for them.");
        if (yes)
        {
            TurnOnAnonymousForNamed();
        }
        else if (!AnonymousSharing)
        {
            TurnOffNamedSharing();
        }
    }

    private void DeleteNamed(bool firsts, bool ranking)
    {
        if (_namedId.Length == 0 || _namedKey.Length == 0)
        {
            return; // nothing was ever shared with names
        }

        _firstsDeletePending |= firsts;
        _rankingDeletePending |= ranking;
        _nextNamedDeleteUtc = DateTime.MinValue;
        UpdateShareSummaries();
        UpdateRankingSummary();
        RequestSave();
        RefreshNamedDeletes(DateTime.UtcNow);
    }

    /// <summary>Every tick: deletes what is waiting to be deleted, once no upload is under way; every 15 minutes until it works.</summary>
    private void RefreshNamedDeletes(DateTime nowUtc)
    {
        if (!(_firstsDeletePending || _rankingDeletePending) || _namedDeleteBusy || _firstsBusy || _rankingBusy || nowUtc < _nextNamedDeleteUtc)
        {
            return;
        }

        _nextNamedDeleteUtc = nowUtc + NamedDeleteRetry;
        NamedDeleteTask = DeleteNamedAsync();
    }

    /// <summary>Every server this PC may have shared a raid fight of: the watched logs' and those in the kept history.</summary>
    private List<string> NamedServers() =>
        Logs.Select(l => l.ServerName).Concat(_bossHistory.Fights().Select(f => f.Server)).Concat(_leveling.Servers())
            .Where(s => !string.IsNullOrEmpty(s) && EQOverwatch.Core.Drops.DropServers.CanShare(s)).Select(s => s!.ToLowerInvariant()).Distinct().ToList();

    private async Task DeleteNamedAsync()
    {
        _namedDeleteBusy = true;
        try
        {
            List<string> servers = NamedServers();
            if (_firstsDeletePending && _firstsService is { } firsts
                && await DeleteOnAsync("Server First deletion", servers, s => firsts.DeleteAsync(s, _namedId, _namedKey)))
            {
                _firstsDeletePending = false;
                _nextFirstsDownload.Clear();
                UpdateShareSummaries();
                RequestSave();
            }

            if (_rankingDeletePending && _rankingService is { } ranking
                && await DeleteOnAsync("Class ranking deletion", servers, s => ranking.DeleteAsync(s, _namedId, _namedKey)))
            {
                _rankingDeletePending = false;
                if (!ParticipateClassRanking)
                {
                    ForgetRankingSent(); // also an upload that was under way when it was turned off
                }

                UpdateRankingSummary();
                LoadRankingSoon();
                RequestSave();
            }
        }
        finally
        {
            _namedDeleteBusy = false;
        }
    }

    private async Task<bool> DeleteOnAsync(string kind, List<string> servers, Func<string, Task> delete)
    {
        try
        {
            foreach (string server in servers)
            {
                await delete(server);
            }

            ReportSharing(kind, null);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ReportSharing(kind, ex.Message, ex);
            return false;
        }
    }
}
