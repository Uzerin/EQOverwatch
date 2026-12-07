using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EQOverwatch.App.ViewModels;

// Settings › Sharing › Anonymous Sharing: one switch that shares and uses drops, leveling, mob stats (with plat per hour) and zone
// bonuses, and sends the player count. Server First and phone item search share names, so they keep switches of their own.
public partial class MainViewModel
{
    /// <summary>Shares and uses every anonymous kind of data (on unless switched off).</summary>
    [ObservableProperty]
    private bool _anonymousSharing = true;

    partial void OnAnonymousSharingChanged(bool value)
    {
        if (_restoring)
        {
            return;
        }

        UseSharedDrops = value;
        ShareMyDrops = value; // switching it off takes the shared drops down
        UseSharedLeveling = value;
        ShareMyLeveling = value;
        UseSharedMobStats = value;
        ShareMyMobStats = value;
        ShareResourceBonuses = value;
        CountMeIn = value;
        UpdateShareSummaries();
        RequestSave();
    }

    /// <summary>Takes everything this PC shared anonymously off the service and switches Anonymous Sharing off.</summary>
    [RelayCommand]
    private async Task DeleteEverythingShared()
    {
        if (!_dialogs.Confirm("Delete everything you shared?",
                "Takes your shared drops, raid boss ticks, leveling, mob stats and plat per hour off the service on every server, and switches Anonymous Sharing off. (Your raid boss ticks stay while you take part in the Server Class Ranking.)"))
        {
            return;
        }

        AnonymousSharing = false; // switching drop sharing off takes the shared drops down
        await DeleteSharedLevelingAsync();
        await DeleteSharedMobStatsAsync();
        await DeleteSharedPlatAsync();
    }

    private async Task DeleteSharedPlatAsync()
    {
        if (_resourceService is not { } service || _levelingId.Length == 0)
        {
            return;
        }

        foreach (string server in _plat.Servers())
        {
            try
            {
                await service.DeletePlatAsync(server, _levelingId, _levelingKey);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // left for now; Delete everything can be pressed again
            }
        }
    }
}
