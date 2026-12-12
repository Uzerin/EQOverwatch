using System.Windows;
using EQOverwatch.Core.Updates;

namespace EQOverwatch.App;

/// <summary>The changelog sections since your last version, after an update (or from the What's New button).</summary>
public partial class WhatsNewWindow : Window
{
    /// <param name="showDoNotShowAgain">False when opened from the What's New button.</param>
    public WhatsNewWindow(IReadOnlyList<ReleaseNote> notes, string heading, string since, bool showDoNotShowAgain)
    {
        InitializeComponent();
        Interop.DarkWindowChrome.Apply(this, resizable: false);
        Title = $"What's New in {Core.AppInfo.Name}";
        Heading.Text = heading;
        Since.Text = since;
        Notes.ItemsSource = notes;
        DoNotShowAgain.Visibility = showDoNotShowAgain ? Visibility.Visible : Visibility.Collapsed;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>"Do not show again" was ticked.</summary>
    public bool DoNotShow => DoNotShowAgain.IsChecked == true;

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();
}
