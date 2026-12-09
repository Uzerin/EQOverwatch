using System.Windows;
using System.Windows.Controls;

namespace EQOverwatch.App.Controls;

/// <summary>
/// Lays out a tab strip that never moves its rows. Tabs that fit on one line sit left to right at their natural widths; otherwise they
/// form an evenly spaced grid with as many tabs per row as the width allows (as many rows as needed), in their listed order. The strip
/// never asks for more width than it is given, so it never stops a window or a pane from getting narrower. WPF's own TabPanel moves the
/// selected tab's row to the bottom, which this replaces.
/// </summary>
public sealed class StaticTabPanel : Panel
{
    private bool _grid;
    private int _columns = 1;
    private double _rowHeight;

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Visible();
        double total = 0, widest = 0;
        _rowHeight = 0;
        foreach (var child in visible)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            total += child.DesiredSize.Width;
            widest = Math.Max(widest, child.DesiredSize.Width);
            _rowHeight = Math.Max(_rowHeight, child.DesiredSize.Height);
        }

        _grid = visible.Count > 1 && total > availableSize.Width;
        if (!_grid)
        {
            return new Size(double.IsInfinity(availableSize.Width) ? total : Math.Min(total, availableSize.Width), _rowHeight);
        }

        var (columns, rows) = Shape(visible.Count, availableSize.Width, widest);
        _columns = columns;
        foreach (var child in visible)
        {
            child.Measure(new Size(availableSize.Width / columns, _rowHeight));
        }

        return new Size(availableSize.Width, rows * _rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = Visible();
        if (!_grid)
        {
            double x = 0;
            foreach (var child in visible)
            {
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, _rowHeight));
                x += child.DesiredSize.Width;
            }

            return finalSize;
        }

        var cell = finalSize.Width / _columns;
        for (var i = 0; i < visible.Count; i++)
        {
            visible[i].Arrange(new Rect(i % _columns * cell, i / _columns * _rowHeight, cell, _rowHeight));
        }

        return finalSize;
    }

    /// <summary>
    /// Tabs per row and rows for <paramref name="count"/> tabs in <paramref name="width"/>: as many per row as fit the widest tab, then
    /// spread evenly over the rows that takes (7 tabs that fit 5 a row make rows of 4 and 3, not 5 and 2).
    /// </summary>
    public static (int Columns, int Rows) Shape(int count, double width, double widest)
    {
        if (count <= 0)
        {
            return (1, 0);
        }

        int fit = widest <= 0 || double.IsInfinity(width) ? count : (int)Math.Floor(width / widest);
        int columns = Math.Clamp(fit, 1, count);
        int rows = (count + columns - 1) / columns;
        columns = (count + rows - 1) / rows;
        return (columns, rows);
    }

    private List<UIElement> Visible()
    {
        var list = new List<(UIElement Child, int Rank)>(InternalChildren.Count);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            if (child.Visibility != Visibility.Collapsed)
            {
                // A tab the player dragged elsewhere carries its place (Presentation.LayoutCustomizer.TabOrder).
                int order = Presentation.LayoutCustomizer.GetTabOrder(child);
                list.Add((child, order >= 0 ? order : i));
            }
            else
            {
                child.Arrange(new Rect());
            }
        }

        return list.OrderBy(x => x.Rank).Select(x => x.Child).ToList();
    }
}
