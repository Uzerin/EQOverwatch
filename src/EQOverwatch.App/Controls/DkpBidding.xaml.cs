using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Dkp;

namespace EQOverwatch.App.Controls;

/// <summary>The raid leader's list and the items up for bids: on the Bidding tab and in the bid window.</summary>
public partial class DkpBidding : UserControl
{
    public DkpBidding() => InitializeComponent();

    /// <summary>With several copies a menu asks whose bid.</summary>
    private void DeleteBid_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DkpBidRow row } button || DataContext is not DkpViewModel dkp)
        {
            return;
        }

        if (row.Auction.Winners is [{ } only])
        {
            _ = dkp.DeleteBid(row, only.Name);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (DkpWin win in row.Auction.Winners)
        {
            var choice = new MenuItem { Header = new TextBlock { Text = win.Name } };
            choice.Click += (_, _) => _ = dkp.DeleteBid(row, win.Name);
            menu.Items.Add(choice);
        }

        menu.IsOpen = menu.Items.Count > 0;
    }

    /// <summary>A menu with every place the name can be cut in two.</summary>
    private void Split_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DkpListRow row } button || DataContext is not DkpViewModel dkp)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach ((string first, string second) in LinkedItems.Splits(row.Name))
        {
            var choice = new MenuItem { Header = new TextBlock { Text = $"{first}   |   {second}" } };
            choice.Click += (_, _) => dkp.Split(row, first, second);
            menu.Items.Add(choice);
        }

        if (menu.Items.Count > 0)
        {
            menu.IsOpen = true;
        }
    }
}
