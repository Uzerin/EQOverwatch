using System.Globalization;
using System.Windows;
using System.Windows.Input;
using EQOverwatch.App.Services;

namespace EQOverwatch.App;

/// <summary>Asks whether the newly chosen EverQuest folder is the old one, moved. Closing it changes nothing.</summary>
public partial class FolderMovedWindow : Window
{
    public FolderMovedWindow(int found, int total, string from, string to)
    {
        InitializeComponent();
        Found.Text = string.Format(CultureInfo.CurrentCulture, "{0:N0} of your {1:N0} logs {2} in the new folder.", found, total, found == 1 ? "is" : "are");
        From.Text = from;
        To.Text = to;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    public FolderMoveChoice Choice { get; private set; } = FolderMoveChoice.Cancel;

    private void Moved_Click(object sender, RoutedEventArgs e) => Pick(FolderMoveChoice.Moved);

    private void Different_Click(object sender, RoutedEventArgs e) => Pick(FolderMoveChoice.Different);

    private void Pick(FolderMoveChoice choice)
    {
        Choice = choice;
        Close();
    }
}
