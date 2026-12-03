using System.Windows;
using System.Windows.Controls;
using EQOverwatch.App.ViewModels;
using Microsoft.Win32;

namespace EQOverwatch.App;

/// <summary>Imports GINA, EQLogParser and NAG triggers: from this PC, from a file, or from a share key someone posted in chat.</summary>
public partial class TriggerImportWindow : Window
{
    private readonly TriggerImportViewModel _viewModel;

    public TriggerImportWindow(TriggerImportViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        Interop.DarkWindowChrome.Apply(this, resizable: true);
        viewModel.Done += () => DialogResult = true;
    }

    private void Source_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { DataContext: TriggerImportSource source })
        {
            _viewModel.SelectedSource = source;
        }
    }

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose triggers to import",
            Filter = "Trigger files (*.gtp;*.xml;*.gz;*.tgf;*.db;*.json)|*.gtp;*.xml;*.gz;*.tgf;*.db;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            await _viewModel.LoadFileAsync(dialog.FileName);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
