using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace EQOverwatch.App.Presentation;

/// <summary>
/// Keeps the picked row of a table when its rows are replaced by a newer list: the same row, else the only one with the same first
/// column (the same zone, mob or player). Tables whose picked row is bound to the page's data look after it themselves.
/// </summary>
internal static class RowKeeper
{
    private static readonly System.Windows.DependencyProperty PickedProperty = System.Windows.DependencyProperty.RegisterAttached(
        "Picked", typeof(object), typeof(RowKeeper), new System.Windows.PropertyMetadata(null));

    public static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not DataGrid grid || !ReferenceEquals(e.OriginalSource, grid))
        {
            return;
        }

        if (grid.SelectedItem is { } picked)
        {
            grid.SetValue(PickedProperty, picked);
        }
        else if (grid.GetValue(PickedProperty) is { } last && grid.Items.Contains(last))
        {
            grid.ClearValue(PickedProperty); // unpicked by hand: the row is still there
        }
    }

    public static void OnItemsSourceChanged(DataGrid grid)
    {
        if (grid.ItemsSource is null || grid.SelectedItem is not null || grid.GetValue(PickedProperty) is not { } picked
            || grid.SelectionUnit != DataGridSelectionUnit.FullRow || BindingOperations.IsDataBound(grid, Selector.SelectedItemProperty))
        {
            return;
        }

        if (grid.Items.Contains(picked))
        {
            grid.SelectedItem = picked;
            return;
        }

        if ((grid.Columns.FirstOrDefault() as DataGridBoundColumn)?.Binding is not Binding { Path.Path: { Length: > 0 } path }
            || picked.GetType().GetProperty(path) is not { } key || key.GetValue(picked) is not { } wanted)
        {
            return;
        }

        List<object> same = grid.Items.OfType<object>().Where(i => i.GetType() == picked.GetType() && wanted.Equals(key.GetValue(i))).Take(2).ToList();
        if (same.Count == 1)
        {
            grid.SelectedItem = same[0];
        }
    }
}
