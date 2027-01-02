using System.Windows;
using System.Windows.Input;
using EQOverwatch.App.Interop;
using EQOverwatch.App.ViewModels;

namespace EQOverwatch.App;

/// <summary>Bidding over the game: opens by itself without taking the keyboard, and stays where it was dragged.</summary>
public partial class DkpBidWindow : Window
{
    private readonly DkpViewModel _dkp;

    public DkpBidWindow(DkpViewModel dkp)
    {
        InitializeComponent();
        DataContext = _dkp = dkp;
        Rect work = SystemParameters.WorkArea;
        Scroll.MaxHeight = work.Height * 0.6;
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        bool seen = dkp.BidWindowLeft is { } x && dkp.BidWindowTop is { } y && x >= left - 50 && y >= top - 5
                    && x < left + SystemParameters.VirtualScreenWidth - 100 && y < top + SystemParameters.VirtualScreenHeight - 50;
        Left = seen ? dkp.BidWindowLeft!.Value : work.Left + (work.Width * 0.35);
        Top = seen ? dkp.BidWindowTop!.Value : work.Top + 90;
        SourceInitialized += (_, _) => OverlayTopmostKeeper.Add(this);
    }

    private void Title_Down(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            _dkp.MoveBidWindow(Left, Top);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
