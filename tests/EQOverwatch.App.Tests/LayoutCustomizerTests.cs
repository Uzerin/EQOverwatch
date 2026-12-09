using System.Threading;
using System.Windows;
using System.Windows.Controls;
using EQOverwatch.App.Controls;
using EQOverwatch.App.Presentation;
using Xunit;

namespace EQOverwatch.App.Tests;

public sealed class LayoutCustomizerTests
{
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw error;
        }
    }

    [Fact]
    public void A_tab_with_a_badge_is_named_by_its_text()
    {
        OnSta(() =>
        {
            var header = new StackPanel { Tag = "Loot" };
            header.Children.Add(new TextBlock { Text = "Loot" });
            header.Children.Add(new TextBlock { Text = "3" });
            Assert.Equal("Loot", LayoutCustomizer.TitleOf(new TabItem { Header = header }));
            Assert.Equal("Raid", LayoutCustomizer.TitleOf(new TabItem { Header = "Raid" }));
        });
    }

    [Fact]
    public void Tabs_are_laid_out_in_the_order_the_player_dragged_them_to()
    {
        OnSta(() =>
        {
            var panel = new StaticTabPanel();
            var a = new Border { Width = 50, Height = 20 };
            var b = new Border { Width = 50, Height = 20 };
            var c = new Border { Width = 50, Height = 20 };
            panel.Children.Add(a);
            panel.Children.Add(b);
            panel.Children.Add(c);
            LayoutCustomizer.SetTabOrder(c, 0);
            LayoutCustomizer.SetTabOrder(a, 1);
            LayoutCustomizer.SetTabOrder(b, 2);
            b.Visibility = Visibility.Collapsed;
            panel.Measure(new Size(1000, 100));
            panel.Arrange(new Rect(0, 0, 1000, 100));
            Assert.Equal(0, c.TranslatePoint(new Point(), panel).X);
            Assert.Equal(50, a.TranslatePoint(new Point(), panel).X);
        });
    }

    [Fact]
    public void A_gap_between_two_panels_in_a_tab_gets_a_divider()
    {
        OnSta(() =>
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new DataGrid();
            var right = new DataGrid();
            Grid.SetColumn(right, 2);
            grid.Children.Add(left);
            grid.Children.Add(right);
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Encounter DPS", Content = grid });
            var window = new Window { Content = tabs, Width = 800, Height = 600, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -3000 };
            EQOverwatch.App.Interop.DarkWindowChrome.Apply(window);
            window.Show();
            var store = new EQOverwatch.Core.Settings.UiLayoutStore();
            LayoutCustomizer.Attach(window, store, _ => false, _ => null, (_, _) => { });
            window.Close();
            Assert.Single(grid.Children.OfType<GridSplitter>());
        });
    }

    [Fact]
    public void Gaps_that_a_header_or_table_runs_across_still_get_dividers()
    {
        OnSta(() =>
        {
            // Like Raid, Attendance: buttons across the top, three tables side by side, and a table across the bottom.
            var grid = new Grid();
            foreach (GridLength row in new[] { GridLength.Auto, new GridLength(2, GridUnitType.Star), new GridLength(12), new GridLength(1, GridUnitType.Star) })
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = row });
            }

            foreach (GridLength column in new[] { new GridLength(1, GridUnitType.Star), new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), new GridLength(1, GridUnitType.Star) })
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = column });
            }

            var header = new WrapPanel();
            Grid.SetColumnSpan(header, 5);
            grid.Children.Add(header);
            for (int c = 0; c <= 4; c += 2)
            {
                var table = new DockPanel();
                table.Children.Add(new DataGrid());
                Grid.SetRow(table, 1);
                Grid.SetColumn(table, c);
                grid.Children.Add(table);
            }

            var bottom = new DockPanel();
            bottom.Children.Add(new DataGrid());
            Grid.SetRow(bottom, 3);
            Grid.SetColumnSpan(bottom, 5);
            grid.Children.Add(bottom);

            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Attendance", Content = grid });
            var window = new Window { Content = tabs, Width = 800, Height = 600, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -3000 };
            window.Show();
            LayoutCustomizer.Attach(window, new EQOverwatch.Core.Settings.UiLayoutStore(), _ => false, _ => null, (_, _) => { });
            window.Close();

            var splitters = grid.Children.OfType<GridSplitter>().ToList();
            Assert.Equal(3, splitters.Count);
            GridSplitter between = splitters.First(s => Grid.GetColumn(s) == 1);
            Assert.Equal((1, 1), (Grid.GetRow(between), Grid.GetRowSpan(between))); // beside the tables only, not over the header or bottom table
        });
    }

    [Theory]
    [InlineData(7, 2000, 100, 7, 1)]
    [InlineData(7, 500, 100, 4, 2)]
    [InlineData(7, 300, 100, 3, 3)]
    [InlineData(7, 50, 100, 1, 7)]
    [InlineData(9, 650, 100, 5, 2)]
    public void Tabs_wrap_to_as_many_rows_as_the_width_needs(int count, double width, double widest, int columns, int rows) =>
        Assert.Equal((columns, rows), StaticTabPanel.Shape(count, width, widest));

    [Fact]
    public void A_tab_strip_never_asks_for_more_width_than_it_is_given()
    {
        OnSta(() =>
        {
            var panel = new StaticTabPanel();
            for (int i = 0; i < 9; i++)
            {
                panel.Children.Add(new Border { Width = 120, Height = 20 });
            }

            panel.Measure(new Size(300, 1000));
            Assert.True(panel.DesiredSize.Width <= 300);
            Assert.Equal(20 * 5, panel.DesiredSize.Height); // 2 a row
            panel.Measure(new Size(5000, 1000));
            Assert.Equal((1080.0, 20.0), (panel.DesiredSize.Width, panel.DesiredSize.Height));
        });
    }

    private sealed class ShowServer : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _show;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public bool Show
        {
            get => _show;
            set
            {
                _show = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Show)));
            }
        }
    }

    [Fact]
    public void A_column_the_app_shows_and_hides_keeps_following_the_app_after_the_layout_is_applied()
    {
        OnSta(() =>
        {
            var model = new ShowServer();
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { "a" } };
            var name = new DataGridTextColumn { Header = "Name" };
            var server = new DataGridTextColumn { Header = "Server" };
            System.Windows.Data.BindingOperations.SetBinding(server, DataGridColumn.VisibilityProperty,
                new System.Windows.Data.Binding(nameof(ShowServer.Show)) { Source = model, Converter = new BooleanToVisibilityConverter() });
            grid.Columns.Add(name);
            grid.Columns.Add(server);
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Raid", Content = grid });
            var window = new Window { Content = tabs, Width = 800, Height = 600, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -3000 };
            var store = new EQOverwatch.Core.Settings.UiLayoutStore();
            LayoutCustomizer.Attach(window, store, _ => false, _ => null, (_, _) => { });
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(grid.IsLoaded);
            Assert.Equal(Visibility.Collapsed, server.Visibility);
            model.Show = true;
            Assert.Equal(Visibility.Visible, server.Visibility);
            window.Close();
        });
    }

    [Fact]
    public void Panes_beside_a_divider_share_the_space_so_a_narrow_window_still_shows_both()
    {
        OnSta(() =>
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
            var left = new DataGrid { Width = 500 };
            var right = new DataGrid();
            Grid.SetColumn(right, 2);
            grid.Children.Add(left);
            grid.Children.Add(right);
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Encounter DPS", Content = grid });
            var window = new Window { Content = tabs, Width = 1000, Height = 600, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -3000 };
            var store = new EQOverwatch.Core.Settings.UiLayoutStore();
            LayoutCustomizer.Attach(window, store, _ => false, _ => null, (_, _) => { });
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(grid.ColumnDefinitions[0].Width.IsStar && grid.ColumnDefinitions[2].Width.IsStar);
            window.Width = 600;
            window.UpdateLayout();
            Assert.True(grid.ColumnDefinitions[2].ActualWidth >= 200);
            Assert.True(grid.ColumnDefinitions[0].ActualWidth + 12 + grid.ColumnDefinitions[2].ActualWidth <= grid.ActualWidth + 1);
            window.Close();
        });
    }
}
