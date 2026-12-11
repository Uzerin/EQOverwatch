using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EQOverwatch.App.ViewModels;

// "Not from shared info": a tab that normally shows everyone's shared data says so when its sharing is switched off (never on overlays).
public sealed partial class MainViewModel
{
    public const int MobHistoryRaidTab = 1;
    public const int ClassRankingRaidTab = 4;
    public const int LevelingProgressTab = 2;
    public const int PlatProgressTab = 3;
    public const int TlpProgressTab = 5;
    public const int SharingSettingsTab = 3;

    /// <summary>True when the shown tab uses shared info and the sharing it uses is switched off.</summary>
    [ObservableProperty]
    private bool _showNotShared;

    /// <summary>What the shown tab is missing without sharing.</summary>
    [ObservableProperty]
    private string _notSharedText = string.Empty;

    /// <summary>The tab's shared-info switch is off: (true, what the tab shows instead), else (false, "").</summary>
    public (bool Off, string Text) NotSharedFor(int main, int loot, int raid, int progress) => main switch
    {
        LootTab when loot == DropTableTab && !UseSharedDrops => (true, "Sharing is off, so this shows only the drops your own logs saw."),
        RaidTab when raid == MobHistoryRaidTab && !AnonymousSharing => (true, "Sharing is off, so this shows only your own fights, without the server firsts."),
        RaidTab when raid == ClassRankingRaidTab && !AnonymousSharing => (true, "Sharing is off, so the server ranking can't be shown."),
        ProgressTab when progress is LevelingProgressTab or TlpProgressTab && !UseSharedLeveling => (true, "Sharing is off, so this shows only what your own logs saw."),
        ProgressTab when progress == PlatProgressTab && !AnonymousSharing => (true, "Sharing is off, so this shows only the prices your own logs saw."),
        ProgressTab when progress == ResourceHunterTab && !ShareResourceBonuses => (true, "Sharing is off, so this shows only the bonuses your own logs saw."),
        _ => (false, string.Empty),
    };

    /// <summary>Every tick: the warning bar for the shown tab.</summary>
    private void UpdateNotShared()
    {
        (bool off, string text) = NotSharedFor(SelectedMainTab, SelectedLootTab, SelectedRaidTab, SelectedProgressTab);
        ShowNotShared = off;
        NotSharedText = text;
    }

    /// <summary>The warning's link: Settings, Sharing.</summary>
    [RelayCommand]
    private void OpenSharingSettings()
    {
        SelectedMainTab = SettingsMainTab;
        SelectedSettingsTab = SharingSettingsTab;
    }
}
