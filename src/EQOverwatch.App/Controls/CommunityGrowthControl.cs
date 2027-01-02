using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EQOverwatch.Core.Drops;

namespace EQOverwatch.App.Controls;

/// <summary>The Community tab's growth chart: kills per week as bars (left axis), players all time as a line (right axis), with each week's first day.</summary>
public sealed class CommunityGrowthControl : FrameworkElement
{
    public static readonly DependencyProperty WeeksProperty = DependencyProperty.Register(
        nameof(Weeks), typeof(IReadOnlyList<CommunityWeek>), typeof(CommunityGrowthControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<CommunityWeek>? Weeks
    {
        get => (IReadOnlyList<CommunityWeek>?)GetValue(WeeksProperty);
        set => SetValue(WeeksProperty, value);
    }

    private static readonly Brush BarBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0x6C, 0x63, 0xFF)));
    private static readonly Pen LinePen = FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x6F, 0xDC, 0x8C))), 2));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xB2)));
    private static readonly Pen AxisPen = FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF))), 1));

    private static Brush Frozen(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Pen p)
    {
        p.Freeze();
        return p;
    }

    private static readonly Brush KillsText = Frozen(new SolidColorBrush(Color.FromRgb(0xA9, 0xA3, 0xFF)));
    private static readonly Brush PlayersText = Frozen(new SolidColorBrush(Color.FromRgb(0x6F, 0xDC, 0x8C)));
    private static readonly Pen GridPen = FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF))), 1));

    protected override Size MeasureOverride(Size availableSize) => new(420, 180);

    /// <summary>Kills per week as bars on the left axis, players all time as a line on the right axis, gridlines at half and the top.</summary>
    protected override void OnRender(DrawingContext dc)
    {
        IReadOnlyList<CommunityWeek>? weeks = Weeks;
        if (weeks is null || weeks.Count == 0)
        {
            return;
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface("Segoe UI");
        double killTop = ChartScale.NiceTop(weeks.Max(w => w.Kills));
        double playerTop = ChartScale.NiceTop(weeks.Max(w => w.Players));
        FormattedText Text(string t, Brush brush) => new(t, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10, brush, dpi);
        double[] marks = { 0, 0.5, 1 };
        FormattedText[] leftLabels = marks.Select(m => Text(ChartScale.Compact(killTop * m), KillsText)).ToArray();
        FormattedText[] rightLabels = marks.Select(m => Text(ChartScale.Compact(playerTop * m), PlayersText)).ToArray();

        const double bottom = 18, top = 7, legend = 16;
        double left = leftLabels.Max(l => l.Width) + 6;
        double right = rightLabels.Max(l => l.Width) + 6;
        double width = Math.Max(10, ActualWidth - left - right);
        double height = Math.Max(10, ActualHeight - bottom - top - legend);
        double slot = width / weeks.Count;
        double Y(double fraction) => top + height - (height * fraction);

        for (int m = 0; m < marks.Length; m++)
        {
            double y = Y(marks[m]);
            dc.DrawLine(m == 0 ? AxisPen : GridPen, new Point(left, y), new Point(left + width, y));
            dc.DrawText(leftLabels[m], new Point(left - 4 - leftLabels[m].Width, y - (leftLabels[m].Height / 2)));
            dc.DrawText(rightLabels[m], new Point(left + width + 4, y - (rightLabels[m].Height / 2)));
        }

        var line = new StreamGeometry();
        using (StreamGeometryContext g = line.Open())
        {
            for (int i = 0; i < weeks.Count; i++)
            {
                double x = left + (i * slot);
                double bar = height * weeks[i].Kills / killTop;
                dc.DrawRectangle(BarBrush, null, new Rect(x + (slot * 0.15), top + height - bar, Math.Max(1, slot * 0.7), bar));
                var point = new Point(x + (slot / 2), Y(weeks[i].Players / playerTop));
                if (i == 0)
                {
                    g.BeginFigure(point, false, false);
                }
                else
                {
                    g.LineTo(point, true, false);
                }
            }
        }

        line.Freeze();
        dc.DrawGeometry(null, LinePen, line);

        // Each week's first day under its bar; when they don't fit, every second (third, ...) one, always with the newest.
        FormattedText[] days = weeks.Select(w => Text(CommunityWeek.ShortDay(w.Start), TextBrush)).ToArray();
        int every = Math.Max(1, (int)Math.Ceiling((days.Max(d => d.Width) + 6) / slot));
        for (int i = weeks.Count - 1; i >= 0; i -= every)
        {
            double x = left + (i * slot) + (slot / 2) - (days[i].Width / 2);
            dc.DrawText(days[i], new Point(Math.Min(x, ActualWidth - days[i].Width), top + height + 2));
        }

        // Legend: a bar swatch and a line swatch.
        double ly = top + height + bottom + 3;
        dc.DrawRectangle(BarBrush, null, new Rect(left, ly + 2, 9, 9));
        FormattedText kills = Text("Kills per week (left)", TextBrush);
        dc.DrawText(kills, new Point(left + 13, ly));
        double lx = left + 13 + kills.Width + 14;
        dc.DrawLine(LinePen, new Point(lx, ly + 7), new Point(lx + 14, ly + 7));
        dc.DrawText(Text("Players all time (right)", TextBrush), new Point(lx + 18, ly));
    }
}
