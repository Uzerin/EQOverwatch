using CommunityToolkit.Mvvm.ComponentModel;

namespace EQOverwatch.App.ViewModels;

// Settings › Sharing › Anonymous Sharing: one switch that shares and uses drops, leveling, mob stats (with plat per hour) and zone
// bonuses, and sends the player count. Off only stops sharing: what was sent stays. Server First, the class ranking and phone item
// search share names, so they keep switches of their own.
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

        if (!value && (ShareServerFirsts || ParticipateClassRanking))
        {
            if (!ConfirmSharing("Turn off Anonymous Sharing?",
                    "Server First and the Server Class Ranking need it, so they turn off too and the data you shared for them is deleted."))
            {
                PutBack(() => AnonymousSharing = true);
                return;
            }

            TurnOffNamedSharing();
        }

        UseSharedDrops = value;
        ShareMyDrops = value;
        UseSharedLeveling = value;
        ShareMyLeveling = value;
        UseSharedMobStats = value;
        ShareMyMobStats = value;
        ShareResourceBonuses = value;
        CountMeIn = value;
        UpdateShareSummaries();
        RequestSave();
    }


}
