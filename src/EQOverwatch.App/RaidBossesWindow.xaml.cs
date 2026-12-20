using System.Windows;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App;

/// <summary>Every raid boss the app knows, by expansion, and adding one by zone and name.</summary>
public partial class RaidBossesWindow : Window
{
    public RaidBossesWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        Interop.DarkWindowChrome.Apply(this); // theme-colored top strip instead of the white title bar
        DataContext = viewModel;
        Interop.WindowPlacementKeeper.Attach(
            this,
            () => viewModel.GetWindowPlacement(Core.Settings.WindowPlacementSetting.RaidBosses),
            placement => viewModel.SetWindowPlacement(Core.Settings.WindowPlacementSetting.RaidBosses, placement));
        OnEditionCreated(viewModel);
    }

    /// <summary>Lets an edition add its own buttons to <see cref="EditionButtons"/>.</summary>
    partial void OnEditionCreated(MainViewModel viewModel);
}
