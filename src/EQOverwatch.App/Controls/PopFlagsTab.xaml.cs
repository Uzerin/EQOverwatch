using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Progress;

namespace EQOverwatch.App.Controls;

/// <summary>The Planes of Power checklist: its data is a <see cref="PopFlagsViewModel"/>.</summary>
public partial class PopFlagsTab : UserControl
{
    public PopFlagsTab() => InitializeComponent();

    /// <summary>A line's text in pieces: an item's name shows who drops it under the mouse, and opens the Drop Table.</summary>
    public static readonly DependencyProperty WordsProperty = DependencyProperty.RegisterAttached(
        "Words", typeof(IReadOnlyList<PopWords>), typeof(PopFlagsTab), new PropertyMetadata(null, OnWordsChanged));

    public static IReadOnlyList<PopWords>? GetWords(DependencyObject target) => (IReadOnlyList<PopWords>?)target.GetValue(WordsProperty);

    public static void SetWords(DependencyObject target, IReadOnlyList<PopWords>? value) => target.SetValue(WordsProperty, value);

    private static void OnWordsChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not TextBlock text)
        {
            return;
        }

        text.Inlines.Clear();
        foreach (PopWords words in (IReadOnlyList<PopWords>?)e.NewValue ?? Array.Empty<PopWords>())
        {
            text.Inlines.Add(words.Item is { } item ? ItemName(text, words.Text, item) : new Run(words.Text));
        }
    }

    private static Run ItemName(TextBlock owner, string text, string item)
    {
        var tip = new ToolTip();
        var run = new Run(text) { Cursor = Cursors.Hand, ToolTip = tip, TextDecorations = Dotted() };
        ToolTipService.SetInitialShowDelay(run, 250);
        ToolTipService.SetShowDuration(run, int.MaxValue);
        run.ToolTipOpening += (_, e) =>
        {
            if (TabOf(owner) is { DataContext: PopFlagsViewModel vm } tab && vm.DropsOf(item) is { } drops)
            {
                tip.ContentTemplate = (DataTemplate)tab.Resources["DropsTemplate"];
                tip.Content = drops;
            }
            else
            {
                e.Handled = true; // nothing to show
            }
        };
        run.MouseEnter += (_, _) => run.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        run.MouseLeave += (_, _) => run.ClearValue(TextElement.ForegroundProperty);
        run.MouseLeftButtonUp += (_, _) => (TabOf(owner)?.DataContext as PopFlagsViewModel)?.ShowDrops(item);
        return run;
    }

    private static PopFlagsTab? TabOf(DependencyObject? from)
    {
        while (from is not null and not PopFlagsTab)
        {
            from = VisualTreeHelper.GetParent(from);
        }

        return from as PopFlagsTab;
    }

    private static TextDecorationCollection Dotted()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB8)), 1) { DashStyle = new DashStyle(new double[] { 1, 2 }, 0) };
        return new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel) };
    }
}
