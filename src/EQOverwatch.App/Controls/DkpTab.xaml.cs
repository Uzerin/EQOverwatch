using System.IO;
using System.Windows;
using System.Windows.Controls;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Dkp;
using Microsoft.Win32;

namespace EQOverwatch.App.Controls;

/// <summary>The DKP tab (see <see cref="DkpViewModel"/>).</summary>
public partial class DkpTab : UserControl
{
    public DkpTab() => InitializeComponent();

    // The lists on the Settings tab show every row, so the wheel moves the page also over them.
    private void ScrollWholePage(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer page && !ImportBox.IsMouseOver && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
        {
            page.ScrollToVerticalOffset(page.VerticalOffset - (e.Delta / 3.0));
            e.Handled = true;
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "DKP balances", Filter = "Excel, CSV and text files|*.xlsx;*.csv;*.txt;*.tsv|All files|*.*" };
        if (DataContext is not DkpViewModel dkp || dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            if (Path.GetExtension(dialog.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                using FileStream file = File.Open(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                dkp.ImportText = string.Join("\r\n", DkpText.ParseBalances(Workbook.ReadFirstSheet(file)).Select(r => $"{r.Name}\t{r.Dkp.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
            }
            else if (new FileInfo(dialog.FileName).Length < 2_000_000)
            {
                dkp.ImportText = File.ReadAllText(dialog.FileName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dkp.ImportText = string.Empty;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is DkpViewModel dkp && new SaveFileDialog { Title = "Export DKP", Filter = "Excel file|*.xlsx", FileName = dkp.ExportName } is var dialog && dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await dkp.ExportAsync(dialog.FileName);
        }
    }
}
