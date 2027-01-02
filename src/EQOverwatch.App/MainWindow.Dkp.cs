namespace EQOverwatch.App;

// The windows of Guild DKP: the bids over the game, and the preview when shared DKP is separated.
public partial class MainWindow
{
    private DkpBidWindow? _bidWindow;

    private void SetUpDkp()
    {
        _viewModel.Dkp.BidWindowRequested += OpenBidWindow;
        _viewModel.Dkp.BidWindowDone += () => _bidWindow?.Close();
        _viewModel.Dkp.ConfirmSplit = rows => new DkpSplitWindow(rows) { Owner = this }.ShowDialog() == true;
    }

    private void OpenBidWindow()
    {
        if (_bidWindow is null)
        {
            _bidWindow = new DkpBidWindow(_viewModel.Dkp);
            _bidWindow.Closed += (_, _) => _bidWindow = null;
            _bidWindow.Show();
        }
    }
}
