using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow : Window
{
    internal readonly BrowserApplication App;
    private readonly TabControl tabs = new();
    private readonly StackPanel bookmarks = new()
    {
        Orientation = Orientation.Horizontal
    };
    private readonly StackPanel sidebar = new()
    {
        Margin = new Thickness(12, 14, 8, 10)
    };
    private readonly ScrollViewer crumbScroll = new();
    private readonly TextBox address = new()
    {
        Visibility = Visibility.Collapsed
    };
    private readonly StackPanel crumbs = new()
    {
        Orientation = Orientation.Horizontal
    };
    private readonly TextBox search = new()
    {
        MinWidth = 160,
        ToolTip = "输入名称；多个词以空格分隔（索引搜索）"
    };
    private readonly ComboBox searchMode = new()
    {
        Width = 112,
        ItemsSource = new[]
        {
            "仅当前层",
            "包含子目录",
            "全盘索引"
        },
        SelectedIndex = 0
    };
    private readonly TextBlock status = new()
    {
        Margin = new Thickness(16, 7, 8, 9),
        Text = "就绪"
    };
    private readonly ContentControl preview = new()
    {
        Margin = new Thickness(14)
    };
    private readonly Border previewFrame = new()
    {
        BorderThickness = new Thickness(1, 0, 0, 0)
    };
    private readonly Grid workArea = new();
    private readonly Stack<TabState> closedTabs = new();
    private readonly DispatcherTimer searchDelay = new()
    {
        Interval = TimeSpan.FromMilliseconds(300)
    };
    private readonly DispatcherTimer tabHoverDelay = new(DispatcherPriority.Input);
    private TabItem? hoveredTab;
    private BrowserTab? pressedTabHeader;
    private bool changing;
    private Point dragStart;
    private HwndSource? hwndSource;
    internal BrowserTab? Current => (tabs.SelectedItem as TabItem)?.Tag as BrowserTab;
    internal string CurrentLocation => Current?.Location ?? Locations.Computer;
    internal int TabCount => tabs.Items.Count;

    internal MainWindow(BrowserApplication app)
    {
        App = app;
        Appearance.Window(this);
        InstallBrowserStyles();
        Title = "MTFileBrowser";
        ApplyStartupSize();
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel();
        var header = CreateTitleBar();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var favorites = new ScrollViewer
        {
            Name = "FavoritesBar",
            Content = bookmarks,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(14, 0, 14, 7)
        };
        var commandRows = new StackPanel { Background = Brushes.Transparent };
        commandRows.PreviewMouseLeftButtonDown += DragCommandRows;
        DockPanel.SetDock(commandRows, Dock.Top);
        root.Children.Add(commandRows);
        commandRows.Children.Add(favorites);
        var navigation = new Grid
        {
            Name = "NavigationBar",
            Margin = new Thickness(14, 2, 14, 7)
        };
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        buttons.Children.Add(Appearance.Button("←", () => HistoryMove(false), "后退 Alt+Left"));
        buttons.Children.Add(Appearance.Button("→", () => HistoryMove(true), "前进 Alt+Right"));
        buttons.Children.Add(Appearance.Button("↑", () =>
        {
            var parent = Locations.Parent(CurrentLocation);
            if (parent != null)
            {
                _ = Navigate(Current!, parent, returnFrom: CurrentLocation);
            }
        }, "上一级 Alt+Up"));
        buttons.Children.Add(Appearance.Button("⟳", Refresh, "刷新 F5"));
        navigation.Children.Add(buttons);
        var addressArea = new Grid
        {
            Margin = new Thickness(5, 0, 9, 0),
            MinHeight = 36
        };
        Appearance.Brush(addressArea, Panel.BackgroundProperty, "Surface");
        crumbScroll.Content = crumbs;
        crumbScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        crumbScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        crumbScroll.VerticalAlignment = VerticalAlignment.Center;
        address.SetResourceReference(StyleProperty, "BrowserInput");
        search.SetResourceReference(StyleProperty, "BrowserInput");
        search.Margin = new Thickness(6, 0, 0, 0);
        searchMode.Margin = new Thickness(5, 0, 0, 0);
        searchMode.Height = 36;
        searchMode.VerticalAlignment = VerticalAlignment.Center;
        address.Margin = new Thickness(0);
        address.Padding = new Thickness(9, 5, 9, 5);
        address.MinHeight = 36;
        address.FocusVisualStyle = null;
        addressArea.Children.Add(crumbScroll);
        addressArea.Children.Add(address);
        addressArea.ToolTip = "点击空白编辑完整路径 Ctrl+L";
        addressArea.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = HandleAddressClick(addressArea, e.OriginalSource as DependencyObject);
        };
        Grid.SetColumn(addressArea, 1);
        navigation.Children.Add(addressArea);
        Grid.SetColumn(searchMode, 2);
        navigation.Children.Add(searchMode);
        Grid.SetColumn(search, 3);
        navigation.Children.Add(search);
        DockPanel.SetDock(navigation, Dock.Top);
        var toolbar = new StackPanel
        {
            Name = "OperationsBar",
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 14, 5)
        };
        foreach (var action in new (string, Action)[]
        {
            ("新建", NewItem),
            ("剪切", () => Copy(true)),
            ("复制", () => Copy(false)),
            ("粘贴", Paste),
            ("重命名", Rename),
            ("回收", Delete),
            ("撤销", Undo),
            ("预览", TogglePreview)
        }

        )
        {
            toolbar.Children.Add(Appearance.Button(action.Item1, action.Item2));
        }

        DockPanel.SetDock(toolbar, Dock.Top);
        toolbar.Children.Add(Appearance.Button("全盘搜索", FocusGlobalSearch));
        toolbar.Children.Add(Appearance.Button("搜索索引", () => new IndexWindow(this).Show()));
        toolbar.Children.Add(Appearance.Button("⚙ 设置", () => new SettingsWindow(this).ShowDialog()));
        var toolbarScroll = new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        commandRows.Children.Add(toolbarScroll);
        root.Children.Add(navigation);
        DockPanel.SetDock(status, Dock.Bottom);
        Appearance.Brush(status, TextBlock.ForegroundProperty, "Muted");
        root.Children.Add(status);
        workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        workArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        var sideScroll = new ScrollViewer
        {
            Content = sidebar,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        workArea.Children.Add(sideScroll);
        var leftSplit = new GridSplitter
        {
            Width = 4,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent
        };
        Grid.SetColumn(leftSplit, 1);
        workArea.Children.Add(leftSplit);
        var fileContent = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        fileContent.SetBinding(ContentControl.ContentProperty, new Binding(nameof(TabControl.SelectedContent)) { Source = tabs });
        Grid.SetColumn(fileContent, 2);
        workArea.Children.Add(fileContent);
        var rightSplit = new GridSplitter
        {
            Width = 4,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent
        };
        Grid.SetColumn(rightSplit, 3);
        workArea.Children.Add(rightSplit);
        previewFrame.Child = preview;
        Appearance.Brush(previewFrame, Border.BorderBrushProperty, "Raised");
        Appearance.Brush(previewFrame, Border.BackgroundProperty, "Surface");
        Grid.SetColumn(previewFrame, 4);
        workArea.Children.Add(previewFrame);
        root.Children.Add(workArea);
        Content = root;
        SetupMaximizedWorkArea(root);
        search.TextChanged += (_, _) =>
        {
            if (!changing)
            {
                searchDelay.Stop();
                searchDelay.Start();
            }
        };
        searchMode.SelectionChanged += (_, _) =>
        {
            if (!changing && Current != null)
            {
                searchDelay.Stop();
                _ = Search();
            }
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                searchDelay.Stop();
                _ = Search();
                e.Handled = true;
            }
        };
        searchDelay.Tick += (_, _) =>
        {
            searchDelay.Stop();
            _ = Search();
        };
        address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Current != null)
            {
                string target = address.Text;
                ExitAddressEdit(true);
                _ = OpenAddress(Current, target);
                e.Handled = true;
            }

            if (e.Key == Key.Escape)
            {
                ExitAddressEdit(true);
                e.Handled = true;
            }
        };
        address.LostKeyboardFocus += (_, _) => ExitAddressEdit();
        PreviewMouseDown += (_, e) =>
        {
            if (address.Visibility == Visibility.Visible && !IsInside(e.OriginalSource as DependencyObject, address))
            {
                ExitAddressEdit();
            }

            TraceTabEvent("鼠标按下", $"按键={e.ChangedButton}，点击次数={e.ClickCount}，位置={DescribeFocus(e.OriginalSource)}");
            HandleTabHeaderClick(e);
        };
        Deactivated += (_, _) =>
        {
            pressedTabHeader = null;
            CancelTabHover();
            ExitAddressEdit();
        };
        tabs.PreviewMouseDown += (_, _) => CancelTabHover();
        tabHoverDelay.Tick += (_, _) =>
        {
            var target = hoveredTab;
            CancelTabHover();
            if (target != null && IsActive && App.Settings.TabHoverSwitch && tabs.Items.Contains(target) && !MouseButtonsPressed())
            {
                SelectTabWithTrace(target, "悬停计时器");
            }
        };
        tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == tabs)
            {
                TraceTabChange(e);
            }

            if (e.Source != tabs || Current == null)
            {
                return;
            }

            CancelTabHover();
            QueueTabReveal();
            searchDelay.Stop();
            changing = true;
            search.Text = Current.Filter;
            changing = false;
            UpdateNavigation();
            WatchCurrent();
            if (Current.List.ItemsSource != null)
            {
                ScheduleDirectoryRefresh(Current, 1);
            }

            PreviewSelection();
            if (search.Text.Length > 0 && Current.SearchMode != searchMode.SelectedIndex)
            {
                _ = Search();
            }
        };
        PreviewGotKeyboardFocus += (_, e) => TraceFocus("焦点进入前", e.OldFocus, e.NewFocus);
        GotKeyboardFocus += (_, e) => TraceFocus("焦点已进入", e.OldFocus, e.NewFocus);
        Activated += (_, _) =>
        {
            if (MachineDeployment.Same(App.Store.Root, MachineRegistration.Data) && App.Settings.TakeoverEnabled != MachineRegistration.Enabled)
            {
                App.Settings.TakeoverEnabled = MachineRegistration.Enabled;
                App.Settings.TakeoverRegistrationVersion = App.Settings.TakeoverEnabled ? 2 : 0;
                App.UpdateTakeoverMonitor();
            }
            QueueNativeVisibilityRecovery("原生窗口激活");
            TraceTabEvent("窗口激活", DescribeFocus(Keyboard.FocusedElement));
            if (Current is { List.ItemsSource: not null, IsSearch: false } active)
            {
                if (watcher == null && active == watchedTab)
                {
                    AttachDirectoryWatch(active);
                }

                ScheduleDirectoryRefresh(active, 1);
                QueueOverlayRefresh();
                UpdateDirectoryFallback();
            }
        };
        Deactivated += (_, _) => directoryFallback.Stop();
        IsVisibleChanged += (_, _) =>
        {
            TraceWindowVisibility("框架可见性变化", visibilityChangeSource);
            UpdateDirectoryFallback();
        };
        PreviewKeyDown += (_, e) => TraceTabEvent("键盘输入", $"按键={e.Key}，修饰键={Keyboard.Modifiers}");
        PreviewKeyDown += OnKey;
        InitializeDirectoryRefresh();
        BuildFavorites();
        UpdatePreviewVisibility();
        SourceInitialized += (_, _) =>
        {
            RegisterSearchHotkey();
            Native.AddClipboardFormatListener(new WindowInteropHelper(this).Handle);
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            CancelTabHover();
            StopDirectoryWatch();
            Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, 5001);
            Native.RemoveClipboardFormatListener(new WindowInteropHelper(this).Handle);
            overlayDelay.Stop();
            hwndSource?.RemoveHook(WindowMessage);
            foreach (var tab in AllTabs)
            {
                tab.Loading.Cancel();
            }

            App.Browsers.Remove(this);
            App.UpdateShellWindows();
            App.Browsers.FirstOrDefault()?.RegisterSearchHotkey();
            if (!App.Stopping && App.Browsers.Count == 0)
            {
                App.Quit();
            }
        };
    }

    internal IEnumerable<BrowserTab> AllTabs => tabs.Items.Cast<TabItem>().Select(x => (BrowserTab)x.Tag);

    internal IEnumerable<TabState> Session() => AllTabs.Select(x => new TabState { Id = x.Id, Location = x.Location, Pinned = x.Pinned });
    internal void SetStatus(string message) => status.Text = message;
    internal MainWindow OpenLocation(string location, bool pinned = false, bool newTab = false, bool presentExisting = true, bool quiet = false, string? tabId = null)
    {
        if (ShellRouting.IsNativeNetworkLocation(location))
        {
            _ = App.OpenNativeNetwork(location, this);
            return this;
        }

        try
        {
            if (ShellRouting.UseNative(location))
            {
                ShellRouting.OpenNative(location);
                return this;
            }

            location = Locations.Normalize(location);
            if (!Locations.IsShell(location) && !Locations.IsNetwork(location) && !Locations.IsZip(location) && File.Exists(location) && !Locations.IsArchiveFile(location))
            {
                ShellAccess.OpenFile(location);
                return this;
            }

            if (!Locations.IsShell(location) && Locations.IsArchiveFile(location) && !Locations.IsNetwork(location) && File.Exists(location))
            {
                location = "zip:" + location + "|";
            }

            if (!newTab)
            {
                foreach (var window in App.Browsers.Prepend(this).Distinct())
                {
                    var existing = window.AllTabs.FirstOrDefault(x => Locations.Same(x.Location, location));
                    if (existing != null)
                    {
                        window.SelectTabWithTrace(existing.Item, "打开已有目录");
                        window.QueueTabReveal();
                        if (presentExisting)
                        {
                            BrowserApplication.PresentBrowser(window, focusTarget: existing);
                        }

                        if (presentExisting || existing.List.ItemsSource == null)
                        {
                            _ = window.Navigate(existing, location, false, quiet);
                        }

                        return window;
                    }
                }
            }

            var tab = new BrowserTab(location, pinned, tabId);
            ConfigureTab(tab);
            tabs.Items.Insert(pinned ? AllTabs.Count(x => x.Pinned) : tabs.Items.Count, tab.Item);
            SelectTabWithTrace(tab.Item, "打开目录");
            if (newTab)
            {
                QueueTabReveal(includeAddButton: true);
            }

            _ = Navigate(tab, location, quiet: quiet);
        }
        catch (Exception ex)
        {
            ReportNavigationError(location, ex, quiet);
        }

        return this;
    }

    internal void ActivateLocation(string location)
    {
        var tab = AllTabs.FirstOrDefault(x => Locations.Same(x.Location, location));
        if (tab != null)
        {
            SelectTabWithTrace(tab.Item, "激活指定位置");
            QueueTabReveal();
        }
    }

    internal void ActivateShellTab(BrowserTab tab)
    {
        CancelTabHover();
        SelectTabWithTrace(tab.Item, "系统激活已有目录");
        QueueTabReveal();
    }

    internal void PrepareShellSelection(BrowserTab tab)
    {
        searchDelay.Stop();
        tab.Loading.Cancel();
        SelectTabWithTrace(tab.Item, "系统选中文件");
        QueueTabReveal();
        changing = true;
        search.Text = "";
        changing = false;
        if (tab.Filter.Length > 0)
        {
            tab.ApplyFilter("");
        }
    }

    private void ConfigureTab(BrowserTab tab)
    {
        tab.Item.MouseEnter += (_, _) =>
        {
            CancelTabHover();
            if (IsActive && App.Settings.TabHoverSwitch && tabs.SelectedItem != tab.Item && !MouseButtonsPressed())
            {
                hoveredTab = tab.Item;
                tabHoverDelay.Interval = TimeSpan.FromMilliseconds(App.Settings.TabHoverDelay);
                TraceTabEvent("悬停计时开始", $"目标={tab.Location}，延时={App.Settings.TabHoverDelay}毫秒");
                tabHoverDelay.Start();
            }
        };
        tab.Item.MouseLeave += (_, _) =>
        {
            if (hoveredTab == tab.Item)
            {
                CancelTabHover();
            }
        };
        UpdateTabHeader(tab);
        Point fileDragStart = default;
        FileEntry? dragOrigin = null;
        bool controlGesture = false;
        bool deferSingleSelection = false;
        tab.List.PreviewMouseLeftButtonDown += (_, e) =>
        {
            fileDragStart = e.GetPosition(tab.List);
            dragOrigin = e.ClickCount == 1 && Current == tab ? FileDragOrigin(e.OriginalSource as DependencyObject) : null;
            controlGesture = e.ClickCount == 1 && Current == tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && (dragOrigin != null || IsFileListBlank(tab.List, e.OriginalSource as DependencyObject));
            // 从已多选的行按下时保留选区，到松开时才能判断这是不是一次普通单击。
            deferSingleSelection = Keyboard.Modifiers == ModifierKeys.None && dragOrigin != null && tab.List.SelectedItems.Count > 1 && tab.List.SelectedItems.Contains(dragOrigin);
            if (controlGesture || deferSingleSelection)
            {
                if (controlGesture)
                {
                    tab.List.Focus();
                }
                Mouse.Capture(tab.List, CaptureMode.SubTree);
                e.Handled = true;
                return;
            }
            if (e.ClickCount != 2 || Current != tab)
            {
                return;
            }

            e.Handled = HandleFileListDoubleClick(tab, e.OriginalSource as DependencyObject);
        };
        tab.List.SelectionChanged += (_, _) =>
        {
            if (Current == tab)
            {
                QueueSelectionPreview();
            }
        };
        tab.List.PreviewMouseRightButtonDown += (_, e) =>
        {
            var hit = e.OriginalSource as DependencyObject;
            var row = FindRow(hit);
            if (row != null && IsFileCell(hit))
            {
                if (!row.IsSelected)
                {
                    tab.List.SelectedItem = row.Item;
                }
            }
            else if (row != null || IsFileListBlank(tab.List, hit))
            {
                tab.List.UnselectAll();
            }
        };
        tab.List.ContextMenu = new ContextMenu();
        tab.List.ContextMenuOpening += (_, _) => FileMenu(tab, tab.List.ContextMenu);
        tab.BlankLane.ContextMenu = new ContextMenu();
        tab.BlankLane.ContextMenuOpening += (_, _) =>
        {
            tab.List.UnselectAll();
            DirectoryMenu(tab, tab.BlankLane.ContextMenu);
        };
        tab.BlankLane.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && Current == tab && !tab.IsSearch && Locations.Parent(tab.Location) is { } parent)
            {
                _ = Navigate(tab, parent, returnFrom: tab.Location);
                e.Handled = true;
            }
        };
        SetupDevicePage(tab);
        tab.List.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || Current != tab)
            {
                dragOrigin = null;
            }
            if (dragOrigin is not { } source)
            {
                return;
            }

            var point = e.GetPosition(tab.List);
            if (Math.Abs(point.X - fileDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - fileDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            dragOrigin = null;
            bool copyOnly = controlGesture;
            if (controlGesture || deferSingleSelection)
            {
                controlGesture = false;
                deferSingleSelection = false;
                tab.List.ReleaseMouseCapture();
                if (copyOnly && !tab.List.SelectedItems.Contains(source))
                {
                    tab.List.SelectedItem = source;
                }
            }
            var selection = tab.Selected;
            if (selection.Contains(source))
            {
                var paths = selection.Where(x => !x.IsVirtual).Select(x => x.Location).ToArray();
                e.Handled = true;
                try
                {
                    DragDrop.DoDragDrop(tab.List, new DataObject(DataFormats.FileDrop, paths), copyOnly ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move);
                }
                catch (System.Runtime.InteropServices.COMException ex)
                {
                    App.Store.Log(ex, "开始拖动文件");
                    SetStatus("无法启动文件拖动：" + ex.Message);
                }
            }
        };
        tab.List.LostMouseCapture += (_, _) =>
        {
            if ((controlGesture || deferSingleSelection) && Mouse.Captured != tab.List)
            {
                controlGesture = false;
                deferSingleSelection = false;
                dragOrigin = null;
            }
        };
        tab.List.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (controlGesture || deferSingleSelection)
            {
                bool toggle = controlGesture;
                controlGesture = false;
                deferSingleSelection = false;
                tab.List.ReleaseMouseCapture();
                if (Current == tab && dragOrigin is { } entry && FileDragOrigin(e.OriginalSource as DependencyObject) == entry)
                {
                    if (!toggle)
                    {
                        tab.List.UnselectAll();
                        tab.List.SelectedItem = entry;
                        tab.List.Focus();
                    }
                    else if (tab.List.SelectedItems.Contains(entry))
                    {
                        tab.List.SelectedItems.Remove(entry);
                    }
                    else
                    {
                        tab.List.SelectedItems.Add(entry);
                    }
                }
                e.Handled = true;
            }
            dragOrigin = null;
        };
        tab.List.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1)
            {
                HistoryMove(false);
                e.Handled = true;
            }

            if (e.ChangedButton == MouseButton.XButton2)
            {
                HistoryMove(true);
                e.Handled = true;
            }
        };
        tab.List.AllowDrop = true;
        void DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = FileDropEffect(e);
                e.Handled = true;
            }
        }
        void Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop)is string[] paths)
            {
                var row = FindRow(e.OriginalSource as DependencyObject)?.Item as FileEntry;
                string destination = row is { IsFolder: true, IsVirtual: false } ? row.Location : tab.Location;
                e.Effects = FileDropEffect(e);
                e.Handled = true;
                if (e.Effects == DragDropEffects.None)
                {
                    return;
                }
                bool move = e.Effects == DragDropEffects.Move;
                if (move)
                {
                    paths = FileOperations.MoveSources(paths, destination);
                }
                e.Effects = paths.Length == 0 ? DragDropEffects.None : move ? DragDropEffects.Move : DragDropEffects.Copy;
                if (paths.Length > 0)
                {
                    _ = Transfer(paths, destination, move);
                }
                e.Handled = true;
            }
        }

        tab.List.PreviewDragOver += DragOver;
        tab.List.PreviewDrop += Drop;
        tab.BlankLane.AllowDrop = true;
        tab.BlankLane.DragOver += DragOver;
        tab.BlankLane.Drop += Drop;
    }

    private static DragDropEffects FileDropEffect(DragEventArgs e)
    {
        bool copy = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) || !e.AllowedEffects.HasFlag(DragDropEffects.Move);
        return e.AllowedEffects & (copy ? DragDropEffects.Copy : DragDropEffects.Move);
    }

    private static bool MouseButtonsPressed() => Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed;

    internal static FileEntry? FileDragOrigin(DependencyObject? hit) => IsFileCell(hit) && FindRow(hit)?.Item is FileEntry { IsVirtual: false } entry ? entry : null;

    private void CancelTabHover()
    {
        tabHoverDelay.Stop();
        hoveredTab = null;
    }

    private static DataGridRow? FindRow(DependencyObject? target)
    {
        while (target != null && target is not DataGridRow)
        {
            target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
        }

        return target as DataGridRow;
    }

    private static bool IsFileCell(DependencyObject? hit)
    {
        for (var node = hit; node != null && node is not DataGridRow; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is DataGridCell)
            {
                return true;
            }
        }

        return false;
    }

    internal bool HandleFileListDoubleClick(BrowserTab tab, DependencyObject? hit)
    {
        if (FindRow(hit)?.Item is FileEntry entry)
        {
            OpenEntry(entry);
            return true;
        }

        if (!tab.IsSearch && IsFileListBlank(tab.List, hit) && Locations.Parent(tab.Location) is { } parent)
        {
            _ = Navigate(tab, parent, returnFrom: tab.Location);
            return true;
        }

        return false;
    }

    internal static bool IsFileListBlank(DataGrid list, DependencyObject? hit)
    {
        for (var node = hit; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node == list)
            {
                // 空目录的点击可能直接落在网格背景，而不是滚动内容的容器上。
                return true;
            }

            if (node is DataGridRow or System.Windows.Controls.Primitives.DataGridColumnHeader or System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb)
            {
                return false;
            }
        }

        return false;
    }

    private void UpdateTabHeader(BrowserTab tab)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            ToolTip = tab.Location
        };
        panel.Children.Add(new TextBlock { Text = (tab.Pinned ? "◆ " : "▱ ") + tab.DisplayName, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (!tab.Pinned)
        {
            var close = Appearance.Button("×", () => CloseTab(tab));
            close.SetResourceReference(StyleProperty, "BrowserTabClose");
            close.Padding = new Thickness(6, 0, 6, 0);
            panel.Children.Add(close);
        }

        panel.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(panel);
        panel.PreviewMouseMove += (_, e) =>
        {
            var point = e.GetPosition(panel);
            if (e.LeftButton == MouseButtonState.Pressed && Math.Abs(point.X - dragStart.X) + Math.Abs(point.Y - dragStart.Y) > 12)
            {
                var data = new DataObject("MTFileBrowser.Tab", tab.Id);
                var effect = DragDrop.DoDragDrop(panel, data, DragDropEffects.Move);
                if (effect == DragDropEffects.None)
                {
                    Native.GetCursorPos(out var cursor);
                    var local = PointFromScreen(new Point(cursor.X, cursor.Y));
                    if (local.X < 0 || local.Y < 0 || local.X > ActualWidth || local.Y > ActualHeight)
                    {
                        MoveTabToWindow(tab, App.NewWindow(), 0);
                    }
                }
            }
        };
        tab.Item.Header = panel;
        tab.Item.AllowDrop = true;
        tab.Item.Drop -= TabDrop;
        tab.Item.Drop += TabDrop;
        var menu = new ContextMenu();
        AddMenu(menu, tab.Pinned ? "取消固定" : "固定标签", () =>
        {
            tab.Pinned = !tab.Pinned;
            tabs.Items.Remove(tab.Item);
            tabs.Items.Insert(AllTabs.Count(x => x.Pinned), tab.Item);
            SelectTabWithTrace(tab.Item, "固定标签后重排");
            UpdateTabHeader(tab);
            App.Save();
        });
        AddMenu(menu, "关闭标签", () => CloseTab(tab, true));
        AddMenu(menu, "关闭其他标签", () =>
        {
            foreach (var other in AllTabs.Where(x => x != tab && !x.Pinned).ToArray())
            {
                CloseTab(other);
            }
        });
        AddMenu(menu, "恢复刚关闭的标签", RestoreTab);
        AddMenu(menu, "移至新窗口", () => MoveTabToWindow(tab, App.NewWindow(), 0));
        tab.Item.ContextMenu = menu;
    }

    private void TabDrop(object sender, DragEventArgs e)
    {
        var tab = e.Data.GetData("MTFileBrowser.Tab")is string id ? App.Browsers.SelectMany(x => x.AllTabs).FirstOrDefault(x => x.Id == id) : null;
        if (tab == null || sender is not TabItem target || target == tab.Item)
        {
            return;
        }

        MoveTabToWindow(tab, this, tabs.Items.IndexOf(target));
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    internal void MoveTabToWindow(BrowserTab tab, MainWindow destination, int index)
    {
        var source = App.Browsers.FirstOrDefault(x => x.tabs.Items.Contains(tab.Item));
        if (source == null)
        {
            return;
        }

        var state = new TabState
        {
            Location = tab.Location,
            Pinned = tab.Pinned
        };
        source.tabs.Items.Remove(tab.Item);
        tab.Loading.Cancel();
        if (destination == source)
        {
            destination.tabs.Items.Insert(Math.Clamp(index, 0, destination.tabs.Items.Count), tab.Item);
            destination.SelectTabWithTrace(tab.Item, "跨窗口移动标签");
            _ = destination.Navigate(tab, tab.Location, false);
        }
        else
        {
            destination.OpenLocation(state.Location, state.Pinned, newTab: true, tabId: tab.Id);
            if (source.TabCount == 0)
            {
                source.Close();
            }
        }

        App.Save();
    }

    private void HandleTabHeaderClick(MouseButtonEventArgs e)
    {
        var previous = pressedTabHeader;
        pressedTabHeader = null;
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        for (var target = e.OriginalSource as DependencyObject; target != null && target != this && target != tabs; target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target))
        {
            if (target is System.Windows.Controls.Primitives.ButtonBase)
            {
                return;
            }

            if (target is TabItem { Tag: BrowserTab tab } item && tabs.Items.Contains(item))
            {
                // 两次点击必须落在同一个标签上，避免滚动或关闭按钮移动后误关邻居。
                if (e.ClickCount == 2 && previous == tab && !tab.Pinned)
                {
                    e.Handled = true;
                    CancelTabHover();
                    CloseTab(tab);
                }
                else
                {
                    pressedTabHeader = tab;
                }

                return;
            }
        }
    }

    private void CloseTab(BrowserTab tab, bool force = false)
    {
        if (tab.Pinned && !force)
        {
            return;
        }

        closedTabs.Push(new TabState { Location = tab.Location, Pinned = tab.Pinned });
        tab.Loading.Cancel();
        tabs.Items.Remove(tab.Item);
        if (TabCount == 0)
        {
            OpenLocation(Locations.Computer);
        }

        App.Save();
    }

    private void RestoreTab()
    {
        if (closedTabs.TryPop(out var tab))
        {
            OpenLocation(tab.Location, tab.Pinned);
        }
    }

    internal async Task<bool> Navigate(BrowserTab tab, string location, bool record = true, bool quiet = false, string? returnFrom = null)
    {
        if (ShellRouting.IsNativeNetworkLocation(location))
        {
            await App.OpenNativeNetwork(location, this);
            return false;
        }

        try
        {
            if (ShellRouting.UseNative(location))
            {
                ShellRouting.OpenNative(location);
                return false;
            }
        }
        catch (Exception ex)
        {
            ReportNavigationError(location, ex, quiet);
            return false;
        }

        if (Current == tab)
        {
            searchDelay.Stop();
        }

        tab.Loading.Cancel();
        tab.Loading = new CancellationTokenSource();
        var loading = tab.Loading;
        tab.Navigating = true;
        var token = tab.Loading.Token;
        try
        {
            location = Locations.Normalize(location);
            var duplicate = Locations.Same(tab.Location, location) ? null : AllTabs.FirstOrDefault(x => x != tab && Locations.Same(x.Location, location));
            if (duplicate != null)
            {
                SelectTabWithTrace(duplicate.Item, "导航命中已有标签");
                return await Navigate(duplicate, location, false, quiet, returnFrom);
            }

            if (!Locations.IsShell(location) && Locations.IsArchiveFile(location) && await Task.Run(() => File.Exists(location), token))
            {
                location = "zip:" + location + "|";
            }

            var copied = App.PendingTransferSelections.GetValueOrDefault(location);
            SetStatus("正在读取：" + location);
            var entries = await ShellAccess.Read(location, App.Settings.ShowHidden, token, quiet ? IntPtr.Zero : new WindowInteropHelper(this).Handle);
            string? displayName = Locations.IsShell(location) && !Locations.IsKnownBrowserShellLocation(location) ? await ShellAccess.DisplayName(location).WaitAsync(token) : null;
            token.ThrowIfCancellationRequested();
            if (!Locations.Same(tab.Location, location))
            {
                tab.ResetSort();
            }

            tab.DeleteSummary = null;
            tab.Location = location;
            tab.ShellDisplayName = displayName;
            if (tab.IsSearch && tab.List.Columns.Count > 4 && tab.List.Columns[4].SortMemberPath == "Location")
            {
                tab.List.Columns.RemoveAt(4);
            }
            tab.IsSearch = false;
            tab.SearchMode = searchMode.SelectedIndex;
            tab.Filter = "";
            if (record)
            {
                tab.History.Visit(location);
            }

            tab.Display(entries);
            if (Current == tab)
            {
                SelectCopiedItems(tab, copied);
                for (string? child = returnFrom; child != null && !Locations.Same(child, location); child = Locations.Parent(child))
                {
                    if (Locations.Parent(child) is { } parent && Locations.Same(parent, location))
                    {
                        string targetPath = Locations.IsZip(child) && !Locations.IsZip(location) ? child[4..].Split('|')[0] : child;
                        if (entries.FirstOrDefault(entry => Locations.Same(entry.Location, targetPath)) is { } exited)
                        {
                            SelectDirectoryItems(tab, [exited]);
                        }
                        break;
                    }
                }
            }
            UpdateDevicePage(tab);
            App.UpdateShellWindows();
            UpdateTabHeader(tab);
            if (Current == tab)
            {
                changing = true;
                search.Text = "";
                changing = false;
                UpdateNavigation();
                WatchCurrent();
                SetStatus($"{entries.Count:N0} 个项目  ·  {location}");
            }

            try
            {
                App.SaveSession();
            }
            catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
            {
                App.Store.Log(ex, "保存浏览会话");
                if (Current == tab)
                {
                    SetStatus("已打开，但暂未保存浏览会话：" + location);
                }
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
            {
                SetStatus("已取消网络登录或打开操作");
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                ReportNavigationError(location, ex, quiet);
            }
        }
        finally
        {
            if (ReferenceEquals(tab.Loading, loading))
            {
                tab.Navigating = false;
                RunDeferredDirectoryRefresh(tab);
            }
        }

        return false;
    }

    private void ReportNavigationError(string location, Exception error, bool quiet)
    {
        SetStatus("无法打开：" + location + " · " + error.Message);
        App.Store.Log(error, "打开位置 " + location);
        if (!quiet)
        {
            Dialogs.Error(this, error);
        }
    }

    internal bool PrepareExternalFocus(BrowserTab target)
    {
        if (Current != target || !AllTabs.Contains(target))
        {
            return false;
        }

        // 外部定位已选定目标；显式申请其键盘焦点，清除窗口此前缓存的旧标签焦点。
        UIElement focusTarget = target.List.IsVisible ? target.List : target.Item;
        FocusManager.SetFocusedElement(this, focusTarget);
        var focused = Keyboard.Focus(focusTarget);
        TraceTabEvent("同步外部目标焦点", $"目标={target.Location}，逻辑焦点={DescribeFocus(FocusManager.GetFocusedElement(this))}，键盘焦点={DescribeFocus(focused)}");
        return Current == target;
    }

    internal async Task<bool> ReceiveExternal(string location, string[] selection, IntPtr sourceWindow = default, IntPtr? expectedForeground = null, Func<bool>? handoffIsPending = null, Action<ExplorerHandoffReceipt>? reportHandoff = null)
    {
        bool retryForeground = sourceWindow != IntPtr.Zero && expectedForeground.HasValue && App.Settings.TakeoverEnabled;
        location = Locations.Normalize(location);
        var existingWindow = App.Browsers.Prepend(this).Distinct().FirstOrDefault(x => x.AllTabs.Any(t => Locations.Same(t.Location, location)));
        var targetWindow = existingWindow ?? this;
        int targetVisibilityVersion = targetWindow.visibilityRequestVersion;
        string diagnosticRequest = Guid.NewGuid().ToString("N")[..8];
        targetWindow.diagnosticHandoff = diagnosticRequest;
        targetWindow.TraceTabEvent("外部交接开始", $"编号={diagnosticRequest}，交接={diagnosticRequest} 来源=0x{sourceWindow.ToInt64():X}，目标目录={location}，选中数量={selection.Length}");
        if (sourceWindow != IntPtr.Zero && !CanPresentFromSource(Native.GetForegroundWindow()))
        {
            return false;
        }

        var target = targetWindow.AllTabs.FirstOrDefault(x => Locations.Same(x.Location, location));
        if (target == null)
        {
            target = new BrowserTab(location, false);
            targetWindow.ConfigureTab(target);
            targetWindow.tabs.Items.Add(target.Item);
        }

        targetWindow.SelectTabWithTrace(target.Item, "外部交接选中目标");
        targetWindow.QueueTabReveal();
        if (!retryForeground)
        {
            BrowserApplication.PresentBrowser(targetWindow, focusTarget: target);
        }

        var requested = selection.Select(Locations.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = FindMatches();
        if (target.List.ItemsSource == null || target.IsSearch || matches.Length != requested.Count)
        {
            if (!await targetWindow.Navigate(target, location, quiet: true))
            {
                return false;
            }

            matches = FindMatches();
        }
        else
        {
            target.Loading.Cancel();
        }

        if (targetWindow.Current != target || !Locations.Same(target.Location, location) || matches.Length != requested.Count)
        {
            if (sourceWindow != IntPtr.Zero && targetWindow.Current == target && matches.Length != requested.Count)
            {
                targetWindow.SetStatus("未能选中目标项目，已保留资源管理器窗口");
            }

            return false;
        }

        if (matches.Length > 0)
        {
            if (target.Filter.Length > 0)
            {
                targetWindow.searchDelay.Stop();
                targetWindow.changing = true;
                targetWindow.search.Text = "";
                targetWindow.changing = false;
                target.ApplyFilter("");
            }

            target.List.UnselectAll();
            foreach (var entry in matches)
            {
                target.List.SelectedItems.Add(entry);
            }

            target.List.ScrollIntoView(matches[0]);
        }

        if (sourceWindow == IntPtr.Zero)
        {
            return true;
        }

        if (retryForeground)
        {
            var handle = new WindowInteropHelper(targetWindow).Handle;
            var attempts = new List<string>(BrowserApplication.ForegroundAttempts + 1);
            string interruptionReason = "未记录";
            bool MayActivate(IntPtr foreground)
            {
                if ((foreground != handle || handle == IntPtr.Zero) && !CanPresentFromSource(foreground))
                {
                    interruptionReason = $"前台变化，当前=0x{foreground.ToInt64():X}，预期=0x{expectedForeground.GetValueOrDefault().ToInt64():X}";
                    return false;
                }

                if (!(handoffIsPending?.Invoke() ?? true))
                {
                    interruptionReason = "来源窗口已失效、交接超时或接管已停止，详见来源状态";
                    return false;
                }

                string? reason = TargetFailure();
                if (reason != null)
                {
                    interruptionReason = reason;
                    return false;
                }

                return true;
            }

            string? TargetFailure()
            {
                if (App.Stopping || !App.Settings.TakeoverEnabled)
                {
                    return "程序或兼容接管已停止";
                }

                if (!App.Browsers.Contains(targetWindow) || !targetWindow.AllTabs.Contains(target))
                {
                    return "目标窗口或标签已关闭";
                }

                if (targetVisibilityVersion != targetWindow.visibilityRequestVersion)
                {
                    return "目标窗口已被用户隐藏，取消旧交接恢复";
                }

                if (targetWindow.Current != target || !Locations.Same(target.Location, location))
                {
                    return $"目标标签变化，预期目录={location}，当前目录={targetWindow.Current?.Location}";
                }

                return requested.Count > 0 && !requested.SetEquals(target.Selected.Select(entry => entry.Location)) ? "目标选中项变化" : null;
            }

            bool TargetStillReady() => TargetFailure() == null && targetWindow.BrowserContentVisible;

            var result = await BrowserApplication.RetryForeground(() => MayActivate(Native.GetForegroundWindow()), round => BrowserApplication.PresentBrowser(targetWindow, state =>
            {
                attempts.Add($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} 交接={diagnosticRequest} 来源=0x{sourceWindow.ToInt64():X} 第 {round}/{BrowserApplication.ForegroundAttempts} 次 目标=0x{state.Target.ToInt64():X} 请求前=0x{state.Before.ToInt64():X} 请求后=0x{state.After.ToInt64():X} 窗口激活={Format(state.ActivateResult)} 系统前台请求={Format(state.NativeResult)} 耗时={state.Duration.TotalMilliseconds:0.0}毫秒");
            }, MayActivate, target));
            string message = result switch
            {
                ForegroundRetryOutcome.Activated => "已确认目标窗口到达前台",
                ForegroundRetryOutcome.Interrupted => $"停止前台重试，原因={interruptionReason}，继续核对交接结果",
                _ => "达到前台重试上限，核对文件后再决定是否关闭原窗口"
            };
            attempts.Add($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} 交接={diagnosticRequest} 来源=0x{sourceWindow.ToInt64():X} {message}");
            App.LogHandoff(attempts);

            if (reportHandoff != null && (handoffIsPending?.Invoke() ?? true) && TargetStillReady())
            {
                reportHandoff(new ExplorerHandoffReceipt(targetWindow, result, TargetStillReady));
                return true;
            }

            App.LogHandoff([$"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} 交接={diagnosticRequest} 来源=0x{sourceWindow.ToInt64():X} 目标核对未通过，原因={TargetFailure() ?? "来源交接状态已失效"}，保留原窗口"]);
            return false;
        }

        if (CanPresentFromSource(Native.GetForegroundWindow()))
        {
            return BrowserApplication.PresentBrowser(targetWindow, focusTarget: target);
        }

        return Native.GetForegroundWindow() == new WindowInteropHelper(targetWindow).Handle;

        bool CanPresentFromSource(IntPtr foreground) => foreground == sourceWindow || App.Settings.TakeoverEnabled && foreground == expectedForeground;

        static string Format(bool? outcome) => outcome.HasValue ? outcome.Value ? "成功" : "未成功" : "未调用";

        FileEntry[] FindMatches() => requested.Count == 0 ? [] : target.Entries.Where(entry => requested.Contains(entry.Location)).ToArray();
    }

    internal void Refresh()
    {
        RefreshOverlays();
        QueueOverlayRefresh();
        if (Current is { } tab)
        {
            if (tab.IsSearch)
            {
                _ = Search();
            }
            else
            {
                _ = RefreshDirectory(tab, quiet: false);
            }
        }
    }

    private void HistoryMove(bool forward)
    {
        if (Current is not { } tab)
        {
            return;
        }

        string? location = forward ? tab.History.Forward() : tab.History.Back();
        if (location != null)
        {
            _ = Navigate(tab, location, false, returnFrom: tab.Location);
        }
    }

    private void UpdateNavigation()
    {
        crumbs.Children.Clear();
        if (Current == null)
        {
            return;
        }

        address.Text = Current.Location;
        Title = Current.DisplayName + " — MTFileBrowser";
        ExitAddressEdit();
        foreach (var part in Locations.Breadcrumbs(Current.Location))
        {
            if (crumbs.Children.Count > 0)
            {
                crumbs.Children.Add(new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center, Opacity = .5 });
            }

            string target = part.Location;
            string label = Locations.IsShell(target) ? Current.DisplayName : part.Label;
            crumbs.Children.Add(Appearance.Button(label, () =>
            {
                if (Current != null)
                {
                    _ = Navigate(Current, target, returnFrom: Current.Location);
                }
            }));
        }

    }

    internal bool HandleAddressClick(DependencyObject area, DependencyObject? hit)
    {
        if (address.IsVisible)
        {
            return false;
        }

        for (var node = hit; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.ScrollBar)
            {
                return false;
            }

            if (node == area)
            {
                EditAddress();
                return true;
            }
        }

        return false;
    }

    internal void EditAddress()
    {
        address.Text = CurrentLocation;
        crumbScroll.Visibility = Visibility.Collapsed;
        address.Visibility = Visibility.Visible;
        address.Focus();
        address.SelectAll();
    }

    internal void OpenEntry(FileEntry entry)
    {
        if (entry.IsFolder)
        {
            if (Current != null)
            {
                _ = Navigate(Current, entry.Location);
            }
        }
        else if (Locations.IsZip(entry.Location))
        {
            _ = OpenZipEntry(entry);
        }
        else if (Locations.IsArchiveFile(entry.Name))
        {
            if (Current != null)
            {
                _ = Navigate(Current, "zip:" + entry.Location + "|");
            }
        }
        else
        {
            try
            {
                ShellAccess.OpenFile(entry.Location);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, ex);
            }
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        TraceWindowVisibility("收到关闭请求", "OnClosing");
        if (App.Stopping)
        {
            return;
        }

        CaptureWindowSize();
        App.SaveSession();
        if (App.Settings.CloseToTray && App.Browsers.Count == 1)
        {
            e.Cancel = true;
            visibilityRequestVersion++;
            visibilityRecovery?.Abort();
            visibilityRecovery = null;
            hidingToTray = true;
            visibilityChangeSource = "关闭到后台";
            try
            {
                Hide();
                var handle = new WindowInteropHelper(this).Handle;
                if (Native.IsWindowVisible(handle))
                {
                    // 框架已经隐藏时 Hide 可能不再操作 HWND，补齐用户这次关闭要求。
                    bool hidden = Native.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x80);
                    TraceWindowVisibility("补齐原生隐藏", $"关闭到后台，系统调用成功={hidden}");
                }
            }
            finally
            {
                hidingToTray = false;
                visibilityChangeSource = "系统或外部";
                TraceWindowVisibility("关闭到后台完成", "OnClosing");
            }
        }
    }

    internal void RegisterSearchHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        hwndSource ??= HwndSource.FromHwnd(hwnd);
        hwndSource?.RemoveHook(WindowMessage);
        hwndSource?.AddHook(WindowMessage);
        Native.UnregisterHotKey(hwnd, 5001);
        if (App.Browsers.FirstOrDefault() == this && !Native.RegisterHotKey(hwnd, 5001, App.Settings.GlobalSearchModifiers | 0x4000, (uint)App.Settings.GlobalSearchKey))
        {
            SetStatus("全盘搜索快捷键已被占用，请在设置中修改");
        }
    }

    private IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == 0x031d)
        {
            FileIconImage.ReconcileCutClipboard();
        }

        if (msg == 0x18)
        {
            TraceWindowVisibility(wp != IntPtr.Zero ? "原生显示消息" : "原生隐藏消息", "WM_SHOWWINDOW");
        }

        if (msg == 0x18 && wp != IntPtr.Zero || msg == 0x47 || msg == 0x6 && (wp.ToInt64() & 0xffff) != 0)
        {
            QueueNativeVisibilityRecovery($"原生消息0x{msg:X}");
        }

        if (msg == 0x10 || msg == 0x112 && (wp.ToInt64() & 0xfff0) == 0xf060)
        {
            TraceWindowVisibility("原生关闭消息", $"消息=0x{msg:X}，参数=0x{wp.ToInt64():X}");
        }

        if (msg == 0x312 && wp.ToInt32() == 5001)
        {
            BrowserApplication.PresentBrowser(this);
            FocusGlobalSearch();
            handled = true;
        }

        return IntPtr.Zero;
    }

    internal void FocusGlobalSearch()
    {
        searchMode.SelectedIndex = 2;
        search.Focus();
        search.SelectAll();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (tabs.Template?.FindName("AllTabsPopup", tabs) is System.Windows.Controls.Primitives.Popup { IsOpen: true })
        {
            return;
        }

        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && address.Visibility == Visibility.Visible)
        {
            ExitAddressEdit(true);
            e.Handled = true;
            return;
        }

        if (control && key == Key.L)
        {
            EditAddress();
        }
        else if (control && key == Key.T && shift)
        {
            RestoreTab();
        }
        else if (control && key == Key.T)
        {
            OpenLocation(Locations.Computer, newTab: true);
        }
        else if (control && key == Key.W && Current != null)
        {
            CloseTab(Current);
        }
        else if (control && key == Key.Tab)
        {
            if (TabCount > 0)
            {
                tabs.SelectedIndex = (tabs.SelectedIndex + (shift ? TabCount - 1 : 1)) % TabCount;
            }
        }
        else if (control && key == Key.F)
        {
            searchMode.SelectedIndex = shift ? 1 : 0;
            search.Focus();
            search.SelectAll();
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key == Key.Left)
        {
            HistoryMove(false);
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key == Key.Right)
        {
            HistoryMove(true);
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key == Key.Up)
        {
            var parent = Locations.Parent(CurrentLocation);
            if (parent != null && Current != null)
            {
                _ = Navigate(Current, parent, returnFrom: CurrentLocation);
            }
        }
        else if (key == Key.F5)
        {
            Refresh();
        }
        else if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
        {
            return;
        }
        else if (control && key == Key.A)
        {
            e.Handled = SelectAllVisible(Keyboard.FocusedElement);
            return;
        }
        else if (control && key == Key.C)
        {
            Copy(false);
        }
        else if (control && key == Key.X)
        {
            Copy(true);
        }
        else if (control && key == Key.V)
        {
            Paste();
        }
        else if (control && key == Key.Z)
        {
            Undo();
        }
        else if (key == Key.F2)
        {
            Rename();
        }
        else if (key == Key.Delete)
        {
            Delete();
        }
        else if (key == Key.Space)
        {
            PreviewPopup();
        }
        else if (key == Key.Enter && Current?.List.SelectedItem is FileEntry entry)
        {
            OpenEntry(entry);
        }
        else if (control && key == Key.D)
        {
            AddFavorite();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    internal bool SelectAllVisible(IInputElement? focus)
    {
        if (focus is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox || Current is not { List.IsVisible: true } tab)
        {
            return false;
        }

        tab.List.SelectAll();
        return true;
    }

    private static void AddMenu(ContextMenu menu, object label, Action action, string gesture = "")
    {
        var item = new MenuItem
        {
            Header = label,
            InputGestureText = gesture
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
}
