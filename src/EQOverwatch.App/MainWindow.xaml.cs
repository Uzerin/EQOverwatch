using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using EQOverwatch.App.Interop;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.App;

/// <summary>
/// Six-tab main window. A 250ms UI timer asks the view model to re-read the DPS snapshots; closing the window performs
/// the view model's clean shutdown (save settings, stop monitoring, close the overlays, dispose audio).
/// </summary>
public partial class MainWindow : Window
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(250);

    // The page's tables are full height, so the wheel scrolls the whole page even over a table.
    private void Search_Click(object sender, RoutedEventArgs e) => new SearchWindow(_viewModel) { Owner = this }.ShowDialog();

    /// <summary>A right-click picks the table row under the mouse first, so its menu acts on that row.</summary>
    private static void SelectRowUnderMouse(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        DependencyObject? at = e.OriginalSource as DependencyObject;
        while (at is not null and not DataGridRow)
        {
            at = at is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(at)
                : LogicalTreeHelper.GetParent(at);
        }

        if (at is DataGridRow { IsSelected: false } row && ItemsControl.ItemsControlFromItemContainer(row) is DataGrid grid)
        {
            grid.SelectedItem = row.Item;
        }
    }

    /// <summary>An item's merchants and sell price, in a small box next to the mouse that closes on the next click.</summary>
    private void ShowItemPrices(string item, string text)
    {
        var body = new StackPanel { Margin = new Thickness(12, 10, 12, 10), MaxWidth = 460 };
        body.Children.Add(new TextBlock { Text = item, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var box = new Border { Child = body, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        box.SetResourceReference(Border.BackgroundProperty, "CardBgBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "BorderSoftBrush");
        box.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            Child = box,
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            StaysOpen = false,
            AllowsTransparency = true,
            PlacementTarget = this,
        };
        popup.IsOpen = true;
    }

    private HelpWindow? _help;

    /// <summary>Opens the Help window on the page for the tab (and sub tab) that is showing.</summary>
    private void WhatsNew_Click(object sender, RoutedEventArgs e) =>
        ShowWhatsNew(DataContext is ViewModels.MainViewModel vm ? vm.RecentReleaseNotes() : Array.Empty<Core.Updates.ReleaseNote>(), afterUpdate: false);

    /// <summary>Shows What's New after an update once this window is on screen (it may start in the tray or minimized).</summary>
    public void ShowWhatsNewWhenVisible(IReadOnlyList<Core.Updates.ReleaseNote> notes)
    {
        bool shown = false;
        void Try()
        {
            if (shown || !IsVisible || WindowState == WindowState.Minimized)
            {
                return;
            }

            shown = true;
            IsVisibleChanged -= OnVisible;
            StateChanged -= OnState;
            Dispatcher.BeginInvoke(() => ShowWhatsNew(notes, afterUpdate: true), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        void OnVisible(object? sender, DependencyPropertyChangedEventArgs e) => Try();
        void OnState(object? sender, EventArgs e) => Try();
        IsVisibleChanged += OnVisible;
        StateChanged += OnState;
        Try();
    }

    private WhatsNewWindow? _whatsNew;

    /// <summary>
    /// The What's New window, beside this one (it never blocks it): after an update (with Do not show again, noted as seen when closed),
    /// or from the button.
    /// </summary>
    public void ShowWhatsNew(IReadOnlyList<Core.Updates.ReleaseNote> notes, bool afterUpdate)
    {
        if (DataContext is not ViewModels.MainViewModel vm || notes.Count == 0)
        {
            return;
        }

        if (_whatsNew is { IsLoaded: true } open)
        {
            open.Activate();
            return;
        }

        string version = ViewModels.MainViewModel.CurrentVersion.ToString(3);
        var window = new WhatsNewWindow(notes, afterUpdate ? $"Updated to {version}" : $"What's new in {version}",
            afterUpdate ? vm.WhatsNewSince : "Recent changes", afterUpdate) { Owner = this };
        window.Closed += (_, _) =>
        {
            _whatsNew = null;
            if (afterUpdate)
            {
                vm.MarkWhatsNewSeen(window.DoNotShow);
            }
        };
        _whatsNew = window;
        window.Show();
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        (string? tab, string? page) = CurrentTabPath();
        OpenHelp(tab, page);
    }

    /// <summary>Opens (or brings forward) the Help window on a tab's page.</summary>
    public void OpenHelp(string? tab, string? page)
    {
        if (_help is null || !_help.IsLoaded)
        {
            _help = new HelpWindow { Owner = this };
            _help.Closed += (_, _) => _help = null;
            _help.Show();
        }

        _help.ShowPage(tab, page);
        _help.Activate();
    }

    /// <summary>The header of the main tab showing and of the selected sub tab inside it.</summary>
    private (string? Tab, string? Page) CurrentTabPath()
    {
        if (MainTabs.SelectedItem is not TabItem tab)
        {
            return (null, null);
        }

        string? sub = FirstTabControl(tab.Content) is { SelectedItem: TabItem selected } ? HeaderText(selected) : null;
        return (HeaderText(tab), sub);
    }

    /// <summary>A tab's name: its header text, or the Tag (or text) of a header made of several parts.</summary>
    internal static string? HeaderText(TabItem tab) => tab.Header switch
    {
        string text => text,
        FrameworkElement { Tag: string tag } => tag,
        TextBlock block => block.Text,
        _ => System.Windows.Automation.AutomationProperties.GetName(tab) is { Length: > 0 } name ? name : null,
    };

    private static TabControl? FirstTabControl(object? root)
    {
        var queue = new Queue<object>();
        if (root is not null)
        {
            queue.Enqueue(root);
        }

        while (queue.Count > 0)
        {
            object node = queue.Dequeue();
            if (node is TabControl found)
            {
                return found;
            }

            if (node is DependencyObject d)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(d))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return null;
    }

    // Ctrl+F anywhere in the main window opens Search everything.
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            e.Handled = true;
            new SearchWindow(_viewModel) { Owner = this }.ShowDialog();
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    // Several fights picked in the Encounter DPS list show as one combined parse.
    private void EncounterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid grid)
        {
            _viewModel?.SetPickedEncounters(grid.SelectedItems.OfType<EncounterRowViewModel>().ToList());
        }
    }

    // Several custom triggers picked with Ctrl or Shift are removed together.
    private void OnRulesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox list)
        {
            _viewModel?.SetPickedRules(list.SelectedItems.OfType<TriggerRuleViewModel>().ToList());
        }
    }

    // The Raid Boss tick belongs to the mob: ticking one fight ticks every fight of it.
    private void RaidBoss_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: EncounterRowViewModel row } box)
        {
            _viewModel?.SetRaidBoss(row.TargetName, box.IsChecked == true);
        }
    }

    private void ScrollWholePage(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer page)
        {
            page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        }
    }

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _refreshTimer;
    private bool _userTyping;

    private ColorsWindow? _colorsWindow;
    private RaidBossesWindow? _raidBossesWindow;

    private void OpenRaidBossesWindow()
    {
        if (_raidBossesWindow is null)
        {
            _raidBossesWindow = new RaidBossesWindow(_viewModel) { Owner = this };
            _raidBossesWindow.Closed += (_, _) => _raidBossesWindow = null;
            _raidBossesWindow.Show();
            return;
        }

        if (_raidBossesWindow.WindowState == WindowState.Minimized)
        {
            _raidBossesWindow.WindowState = WindowState.Normal;
        }

        _raidBossesWindow.Activate();
    }

    private void OpenColorsWindow()
    {
        if (_colorsWindow is null)
        {
            _colorsWindow = new ColorsWindow(_viewModel) { Owner = this };
            _colorsWindow.Closed += (_, _) => _colorsWindow = null;
            _colorsWindow.Show();
        }
        else
        {
            if (_colorsWindow.WindowState == WindowState.Minimized)
            {
                _colorsWindow.WindowState = WindowState.Normal;
            }

            _colorsWindow.Activate();
        }
    }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        Interop.DarkWindowChrome.Apply(this); // theme-colored top strip instead of the white title bar

        _viewModel = viewModel;
        DataContext = viewModel;

        // Opens where it was last time on this monitor setup (else where it was last); stored before the view model's final save on close.
        WindowPlacementKeeper.Attach(
            this,
            () => viewModel.GetWindowPlacement(WindowPlacementSetting.Main + "@" + Presentation.LayoutCustomizer.DisplaySignature)
                  ?? viewModel.GetWindowPlacement(WindowPlacementSetting.Main),
            placement =>
            {
                viewModel.SetWindowPlacement(WindowPlacementSetting.Main + "@" + Presentation.LayoutCustomizer.DisplaySignature, placement);
                viewModel.SetWindowPlacement(WindowPlacementSetting.Main, placement);
            });
        viewModel.ShowColorsRequested += OpenColorsWindow;
        viewModel.ShowRaidBossesRequested += OpenRaidBossesWindow;
        viewModel.ImportTriggersRequested += import => new TriggerImportWindow(import) { Owner = this }.ShowDialog();
        viewModel.ShowItemPricesRequested += ShowItemPrices;
        viewModel.ShowHelpRequested += OpenHelp;
        AddHandler(PreviewMouseRightButtonDownEvent, new System.Windows.Input.MouseButtonEventHandler(SelectRowUnderMouse), handledEventsToo: true);
        SetUpDkp();
        OnEditionCreated();

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RefreshInterval };
        _refreshTimer.Tick += (_, _) => _viewModel.Refresh();

        Loaded += (_, _) =>
        {
            _refreshTimer.Start();
            SetUpLayout();
        };
        SourceInitialized += (_, _) => OnEditionSourceInitialized();
        Closing += (_, e) =>
        {
            if (!_closeConfirmed && !_viewModel.Maps.ConfirmClose())
            {
                e.Cancel = true; // the user chose to stay with unsaved map labels
                return;
            }

            _closeConfirmed = true;
            bool upload = _viewModel.NeedsCloseSync;
            if (!_viewModel.IsClosingFast)
            {
                // The Closing window, so the app never looks frozen while it uploads and saves (not when Windows is shutting down).
                Services.ClosingSplash splash = Services.ClosingSplash.Show(Core.AppInfo.Name, upload, this);
                splash.Step(upload ? Services.ClosingSplash.UploadStep : Services.ClosingSplash.SaveStep);
                Hide();
            }

            if (upload)
            {
                e.Cancel = true; // the close's upload first (at most 10 seconds), then close again
                _ = SyncThenCloseAsync();
                return;
            }

            Services.ClosingSplash.Current?.Step(Services.ClosingSplash.SaveStep);
            _refreshTimer.Stop();
            _bidWindow?.Close();
            OnEditionClosing();
            _viewModel.Shutdown(() => Services.ClosingSplash.Current?.Step(Services.ClosingSplash.StopStep));
        };
        System.Windows.Application.Current.SessionEnding += (_, _) => _viewModel.SkipCloseSync();
    }


    private Presentation.LayoutCustomizer? _layout;
    private bool _fillingLayoutBoxes;

    private static readonly (string Value, string Label)[] RowHeights = { ("compact", "Compact"), ("normal", "Normal"), ("roomy", "Roomy") };

    /// <summary>Dividers, table and tab customizing (remembered in layout.json), then the Layout settings and the start-up tab.</summary>
    private void SetUpLayout()
    {
        if (_layout is not null)
        {
            return;
        }

        var store = new Core.Settings.UiLayoutStore();
        store.Load(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Core.AppInfo.SettingsFolderName, "layout.json"));
        _layout = Presentation.LayoutCustomizer.Attach(this, store, _viewModel.IsOwnCharacter,
            _viewModel.GetWindowPlacement, _viewModel.SetWindowPlacement);
        if (_layout.StartupTabIndex() is int start)
        {
            _viewModel.SelectedMainTab = start;
        }

        FillLayoutBoxes();
    }

    private void FillLayoutBoxes()
    {
        if (_layout is null)
        {
            return;
        }

        _fillingLayoutBoxes = true;
        try
        {
            StartupTabBox.ItemsSource = new[] { "Last used" }.Concat(_layout.MainTabTitles).ToList();
            string startup = _layout.Store.Get(Presentation.LayoutCustomizer.StartupTabKey) ?? string.Empty;
            StartupTabBox.SelectedItem = startup.Length == 0 ? "Last used" : startup;
            RowHeightBox.ItemsSource = RowHeights.Select(r => r.Label).ToList();
            string rows = _layout.Store.Get(Presentation.LayoutCustomizer.RowHeightKey) ?? "normal";
            RowHeightBox.SelectedItem = RowHeights.FirstOrDefault(r => r.Value == rows).Label ?? "Normal";
            LayoutPresetBox.ItemsSource = _layout.Store.PresetNames;
        }
        finally
        {
            _fillingLayoutBoxes = false;
        }
    }

    private void StartupTab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingLayoutBoxes && _layout is not null && StartupTabBox.SelectedItem is string title)
        {
            _layout.Store.Set(Presentation.LayoutCustomizer.StartupTabKey, title == "Last used" ? null : title);
        }
    }

    private bool _closeConfirmed;

    /// <summary>Closing with the X: uploads what was played (the window says Syncing…), then closes.</summary>
    private async Task SyncThenCloseAsync()
    {
        SetCurrentValue(TitleProperty, Title + " — Syncing…");
        IsEnabled = false;
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            await _viewModel.SyncOnCloseAsync(MainViewModel.CloseSyncLimit);
        }
        finally
        {
            Close();
        }
    }

    /// <summary>A server box on a tab picked by hand (not by the app following the top bar): it keeps that server until the app closes.</summary>
    private void ServerPicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { Tag: string picker } box && (box.IsDropDownOpen || box.IsKeyboardFocusWithin) && e.AddedItems.Count > 0)
        {
            _viewModel.MarkServerPickedByHand(picker);
        }
    }

    private void RowHeight_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingLayoutBoxes && _layout is not null && RowHeightBox.SelectedItem is string label)
        {
            string value = RowHeights.FirstOrDefault(r => r.Label == label).Value ?? "normal";
            _layout.Store.Set(Presentation.LayoutCustomizer.RowHeightKey, value == "normal" ? null : value);
            Presentation.LayoutCustomizer.ApplyRowHeight(value);
        }
    }

    private void SaveLayoutPreset_Click(object sender, RoutedEventArgs e)
    {
        string name = LayoutPresetBox.Text.Trim();
        if (_layout is null || name.Length == 0)
        {
            return;
        }

        _layout.Store.SavePreset(name);
        FillLayoutBoxes();
        LayoutPresetBox.Text = name;
    }

    private void ApplyLayoutPreset_Click(object sender, RoutedEventArgs e)
    {
        string name = LayoutPresetBox.Text.Trim();
        if (_layout is not null && name.Length > 0 && _layout.Store.ApplyPreset(name))
        {
            FillLayoutBoxes();
            LayoutPresetBox.Text = name;
        }
    }

    private void DeleteLayoutPreset_Click(object sender, RoutedEventArgs e)
    {
        string name = LayoutPresetBox.Text.Trim();
        if (_layout is not null && name.Length > 0)
        {
            _layout.Store.DeletePreset(name);
            FillLayoutBoxes();
            LayoutPresetBox.Text = string.Empty;
        }
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_layout is not null && MessageBox.Show(this, "Put every divider, table column, sort, group, tab and text size back as they came?",
                Core.AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
        {
            _layout.Store.Reset();
            FillLayoutBoxes();
        }
    }

    // Hooks an edition fills in with windows and hotkeys of its own (they do nothing in this one).
    partial void OnEditionCreated();

    partial void OnEditionSourceInitialized();

    partial void OnEditionClosing();

    /// <summary>Lists the characters whose logs can be searched (logs may have been added since the tab was opened).</summary>
    private void LogSearchCharacters_DropDownOpened(object sender, EventArgs e) => _viewModel.RefreshLogSearchCharactersCommand.Execute(null);

    /// <summary>Enter in the search box searches.</summary>
    private void LogSearchText_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && _viewModel.SearchLogsCommand.CanExecute(null))
        {
            _viewModel.SearchLogsCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Double-clicking a found line copies it.</summary>
    private void LogSearchGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: LogSearchRow row })
        {
            _viewModel.CopyLogSearchRowCommand.Execute(row);
        }
    }

    /// <summary>Remembers that the next text change in a search box comes from the keyboard, not from picking an item.</summary>
    private void SearchCombo_UserInput(object sender, EventArgs e) => _userTyping = true;

    /// <summary>A right-click on an unanswered tell marks it read.</summary>
    private void TellRow_MarkRead(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { DataContext: ViewModels.TellRowView row })
        {
            _viewModel.MarkTellRead(row);
        }
    }

    /// <summary>While the raid trigger's boss box is used, its list isn't rebuilt under the user.</summary>
    private void RaidMobBox_InUseChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        _viewModel.RaidMobBoxInUse = sender is ComboBox { IsKeyboardFocusWithin: true } or ComboBox { IsDropDownOpen: true };

    private void RaidMobBox_Opened(object? sender, EventArgs e) => _viewModel.RaidMobBoxInUse = true;

    private void RaidMobBox_Closed(object? sender, EventArgs e) => _viewModel.RaidMobBoxInUse = sender is ComboBox { IsKeyboardFocusWithin: true };

    /// <summary>Opens the match list while the user types (but not when a pick puts text into the box).</summary>
    private void SearchCombo_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_userTyping)
        {
            return;
        }

        _userTyping = false;
        if (sender is ComboBox combo && combo.Text.Length > 0 && combo.IsKeyboardFocusWithin)
        {
            bool wasOpen = combo.IsDropDownOpen;
            combo.IsDropDownOpen = true;
            if (!wasOpen)
            {
                // Opening the list highlights the whole text, and the next letter would replace it ("D" then "a" left only "a").
                // Put the cursor back at the end now, and again once WPF has finished opening the list.
                PutCursorAtEnd(combo);
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => PutCursorAtEnd(combo)));
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => PutCursorAtEnd(combo)));
            }
        }
    }

    private static void PutCursorAtEnd(ComboBox combo)
    {
        if (combo.Template?.FindName("PART_EditableTextBox", combo) is TextBox box
            && box.Text.Length > 0 && box.SelectionLength == box.Text.Length)
        {
            box.SelectionStart = box.Text.Length;
            box.SelectionLength = 0;
        }
    }
}
