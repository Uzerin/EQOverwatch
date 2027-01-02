using System.Windows;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App;

/// <summary>What every player's characters get when shared DKP is separated, for the guild leader to agree to.</summary>
public partial class DkpSplitWindow : Window
{
    public DkpSplitWindow(IReadOnlyList<DkpSplitRow> rows)
    {
        InitializeComponent();
        Grid.ItemsSource = rows;
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
