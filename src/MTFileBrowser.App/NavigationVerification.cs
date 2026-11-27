using System.ComponentModel;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace MTFileBrowser.App;
internal static class NavigationVerification
{
    internal static async Task Run(BrowserApplication app, MainWindow main, List<string> results)
    {
        void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }

            results.Add(label + "：通过");
        }

        main.UpdateLayout();
        var title = Find(main, "TitleBar");
        var favorites = Find(main, "FavoritesBar");
        var toolbar = Find(main, "OperationsBar");
        var navigation = Find(main, "NavigationBar");
        double Y(FrameworkElement element) => element.TranslatePoint(new Point(0, 0), main).Y;
        Check(main.WindowStyle == WindowStyle.None && WindowChrome.GetWindowChrome(main) != null, "顶部使用统一主题的自绘标题和窗口控制按钮");
        Check(Y(title) < Y(favorites) && Y(favorites) < Y(toolbar) && Y(toolbar) < Y(navigation) && Y(navigation) < Y(main.Current!.List), "布局顺序为全宽标签收藏操作地址和文件列表");
        Check(title.ActualWidth > main.ActualWidth - 24 && main.Current!.List.ActualHeight > 150, "标签位于全宽顶栏且文件列表继续正常显示");
        var actions = ((StackPanel)toolbar).Children.OfType<Button>().ToArray();
        var bounds = actions.Select(button => (button.TranslatePoint(new Point(0, 0), toolbar), button.RenderSize)).ToArray();
        var copy = actions.First(button => Equals(button.Content, "复制"));
        Check(copy.Focus(), "复制按钮可获得焦点");
        main.UpdateLayout();
        Check(actions.Select(button => (button.TranslatePoint(new Point(0, 0), toolbar), button.RenderSize)).SequenceEqual(bounds), "工具栏按钮获焦后整行的位置和大小不变");
        var fill = (SolidColorBrush)((Border)copy.Template.FindName("surface", copy)).Background;
        Check(fill.Color == ((SolidColorBrush)app.Resources["BrowserFocus"]).Color && PaletteColors.Contrast(fill.Color, ((SolidColorBrush)copy.Foreground).Color) >= 4.5, "焦点底色随主题且按钮文字保持对比度");
        var theme = Themes.Find("触手生春", app.Settings.CustomColor, app.Settings.CustomPalettes);
        string originalTheme = app.Settings.Theme;
        main.SetTheme(theme.Name);
        var hover = ((SolidColorBrush)app.Resources["BrowserHover"]).Color;
        var hoverText = ((SolidColorBrush)app.Resources["BrowserHoverText"]).Color;
        var background = theme.Middle ?? PaletteColors.Mix(theme.Background, theme.Secondary, .5);
        Check(PaletteColors.Contrast(hover, background) >= 1.8 && PaletteColors.Contrast(hover, hoverText) >= 4.5, "浅色主题的工具栏悬停底色明显且文字可读");
        main.SetTheme(originalTheme);
        var tabs = (TabControl)Find(main, "FolderTabs");
        var plus = (Button)tabs.Template.FindName("AddFolderTab", tabs);
        var lastTab = (TabItem)tabs.Items[tabs.Items.Count - 1];
        double gap = plus.TranslatePoint(new Point(), tabs).X - lastTab.TranslatePoint(new Point(lastTab.ActualWidth, 0), tabs).X;
        Check(gap is >= 0 and <= 8, "新建按钮紧跟最后一个标签");
        string beforeNew = main.CurrentLocation;
        int beforeCount = main.TabCount;
        plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(main.TabCount == beforeCount + 2 && main.CurrentLocation == Locations.Computer, "新建按钮始终打开新的标签");
        main.UpdateLayout();
        VerifyTabDoubleClick(tabs, Check);
        main.ActivateLocation(beforeNew);
        var maximize = (Button)Find(main, "MaximizeWindow");
        var maximizeIcon = (System.Windows.Shapes.Path)maximize.Content;
        main.UpdateLayout();
        var iconCenter = maximizeIcon.TranslatePoint(new Point(maximizeIcon.ActualWidth / 2, maximizeIcon.ActualHeight / 2), maximize);
        Check(Math.Abs(iconCenter.X - maximize.ActualWidth / 2) <= 1 && Math.Abs(iconCenter.Y - maximize.ActualHeight / 2) <= 1 && maximizeIcon.Data.Bounds.Size == new Size(10, 10), "最大化图标居中且宽高一致");
        var originalGeometry = maximizeIcon.Data;
        main.WindowState = WindowState.Maximized;
        Check(!ReferenceEquals(originalGeometry, maximizeIcon.Data) && Equals(maximize.ToolTip, "还原"), "最大化后显示还原图标和提示");
        await main.Dispatcher.InvokeAsync(main.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var handle = new WindowInteropHelper(main).Handle;
        var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var frame = (FrameworkElement)main.Content;
        var firstPixel = frame.PointToScreen(new Point());
        var lastPixel = frame.PointToScreen(new Point(frame.ActualWidth, frame.ActualHeight));
        Check(firstPixel.X >= work.Left - 1 && firstPixel.Y >= work.Top - 1 && lastPixel.X <= work.Right + 1 && lastPixel.Y <= work.Bottom + 1, "最大化时内容和底部状态栏留在当前显示器工作区");
        main.WindowState = WindowState.Normal;
        Check(ReferenceEquals(originalGeometry, maximizeIcon.Data) && Equals(maximize.ToolTip, "最大化"), "还原窗口后恢复最大化图标");

        int originalDelay = app.Settings.TabHoverDelay;
        bool originalHoverSwitch = app.Settings.TabHoverSwitch;
        var settings = new SettingsWindow(main);
        settings.Show();
        settings.UpdateLayout();
        var delayInput = (TextBox)Find(settings, "TabHoverDelay");
        var delayRow = (StackPanel)delayInput.Parent;
        var applyDelay = delayRow.Children.OfType<Button>().Single();
        Check(delayInput.ActualHeight == applyDelay.ActualHeight && delayInput.TranslatePoint(new Point(), delayRow).Y == applyDelay.TranslatePoint(new Point(), delayRow).Y, "悬停延时输入框与应用按钮等高对齐");
        void SetDelay(string value)
        {
            delayInput.Text = value;
            applyDelay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        SetDelay("10");
        Check(app.Store.Load().TabHoverDelay == 10, "允许保存 10 毫秒悬停延时");
        SetDelay("5000");
        SetDelay("9");
        Check(app.Store.Load().TabHoverDelay == 5000, "允许保存 5000 毫秒并拒绝小于 10 毫秒");
        SetDelay("180");
        Check(app.Store.Load().TabHoverDelay == 180, "设置中的悬停延时可以保存");
        settings.Close();
        main.Activate();
        var active = (TabItem)tabs.SelectedItem;
        var other = tabs.Items.OfType<TabItem>().First(item => item != active);
        var hoverTimer = (System.Windows.Threading.DispatcherTimer)Field(main, "tabHoverDelay");
        void Hover(TabItem item, RoutedEvent routedEvent) => item.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = routedEvent });
        app.Settings.TabHoverSwitch = true;
        Hover(other, Mouse.MouseEnterEvent);
        Check(tabs.SelectedItem == active && hoverTimer.IsEnabled && hoverTimer.Interval == TimeSpan.FromMilliseconds(180), "悬停按配置延时切换而非立即切换");
        Hover(other, Mouse.MouseLeaveEvent);
        Check(!hoverTimer.IsEnabled && tabs.SelectedItem == active, "提前移出标签会取消悬停切换");
        Hover(other, Mouse.MouseEnterEvent);
        var hoverDeadline = System.Diagnostics.Stopwatch.StartNew();
        while (tabs.SelectedItem != other && hoverDeadline.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(30);
        }

        Check(tabs.SelectedItem == other, "悬停计时结束后激活目标标签");
        main.UpdateLayout();
        var selectedBackground = (SolidColorBrush)((Border)other.Template.FindName("b", other)).Background;
        Check(selectedBackground.Color == Colors.White && PaletteColors.Contrast(selectedBackground.Color, ((SolidColorBrush)other.Foreground).Color) >= 4.5, "悬停切换后的活动标签显示白底且文字可读");
        app.Settings.TabHoverSwitch = false;
        Hover(active, Mouse.MouseEnterEvent);
        Check(!hoverTimer.IsEnabled && tabs.SelectedItem == other, "关闭悬停切换后不启动计时");
        tabs.SelectedItem = active;
        app.Settings.TabHoverDelay = originalDelay;
        app.Settings.TabHoverSwitch = originalHoverSwitch;
        await VerifyTabOverflow(main, tabs, Check);
        var search = (TextBox)Field(main, "search");
        search.Text = "vmware.log";
        double originalWidth = main.Width;
        main.Width = main.MinWidth;
        main.UpdateLayout();
        var host = (ScrollViewer)search.Template.FindName("PART_ContentHost", search);
        var line = search.GetRectFromCharacterIndex(0);
        Check(line.Height > 0 && host.ViewportHeight >= line.Height && search.TranslatePoint(new Point(search.ActualWidth, 0), navigation).X <= navigation.ActualWidth + 1, "最窄窗口仍完整显示搜索框和文字");
        search.Text = "";
        main.Width = originalWidth;
        main.UpdateLayout();
        var address = (TextBox)Field(main, "address");
        var crumbs = (ScrollViewer)Field(main, "crumbScroll");
        var addressArea = (Grid)crumbs.Parent;
        var segments = ((StackPanel)crumbs.Content).Children.OfType<Button>().ToArray();
        Check(segments.All(button => !Equals(button.Content, "✎")) && !main.HandleAddressClick(addressArea, segments[0]) && main.HandleAddressClick(addressArea, addressArea), "地址空白单击进入编辑，路径段保持导航且无额外按钮");
        Check(address.Visibility == Visibility.Visible && crumbs.Visibility == Visibility.Collapsed && address.SelectedText == main.CurrentLocation, "完整路径编辑时隐藏面包屑并选中全路径");
        string originalLocation = main.CurrentLocation;
        address.Text = "尚未提交的内容";
        main.Current!.List.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Check(address.Visibility == Visibility.Collapsed && crumbs.Visibility == Visibility.Visible && address.Text == originalLocation, "点击文件区域退出路径编辑并还原当前路径");
        main.EditAddress();
        main.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(address.Visibility == Visibility.Collapsed && crumbs.Visibility == Visibility.Visible, "退出键恢复面包屑模式");
        main.EditAddress();
        address.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, address, main.Current.List) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Check(address.Visibility == Visibility.Collapsed, "失焦自动退出完整路径编辑");
        main.EditAddress();
        address.Text = originalLocation;
        address.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main), Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        Check(address.Visibility == Visibility.Collapsed && crumbs.Visibility == Visibility.Visible, "回车提交完整路径后恢复默认导航模式");
        int attempts = 0;
        int prompts = 0;
        string? requested = null;
        var value = await NetworkAccess.Read("\\\\example-server\\documents\\folder", new IntPtr(1), CancellationToken.None, () =>
        {
            attempts++;
            return attempts == 1 ? Task.FromException<int>(new UnauthorizedAccessException()) : Task.FromResult(42);
        }, resource =>
        {
            prompts++;
            requested = resource;
            return Task.FromResult(0);
        });
        Check(value == 42 && attempts == 2 && prompts == 1 && requested == "\\\\example-server\\documents", "网络拒绝访问触发一次系统认证并重试原路径");
        bool canceled = false;
        try
        {
            await NetworkAccess.Read<int>("\\\\example-server", new IntPtr(1), CancellationToken.None, () => Task.FromException<int>(new Win32Exception(1326)), resource =>
            {
                requested = resource;
                return Task.FromResult(1223);
            });
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Check(canceled && requested == "\\\\example-server\\IPC$", "服务器根目录认证及用户取消处理正确");
        prompts = 0;
        bool invalid = false;
        try
        {
            await NetworkAccess.Read<int>("\\\\example-server\\missing", new IntPtr(1), CancellationToken.None, () => Task.FromException<int>(new Win32Exception(123)), _ =>
            {
                prompts++;
                return Task.FromResult(0);
            });
        }
        catch (Win32Exception error)when (error.NativeErrorCode == 123)
        {
            invalid = true;
        }

        Check(invalid && prompts == 0, "无效路径不会错误地弹出账号认证");
        prompts = 0;
        try
        {
            await NetworkAccess.Read<int>("\\\\wsl.localhost\\example-distro", new IntPtr(1), CancellationToken.None, () => Task.FromException<int>(new UnauthorizedAccessException()), _ =>
            {
                prompts++;
                return Task.FromResult(0);
            });
        }
        catch (UnauthorizedAccessException)
        {
        }

        Check(prompts == 0, "本机Linux文件共享不会进入网络账号认证");
        attempts = 0;
        prompts = 0;
        try
        {
            await NetworkAccess.Read<int>("\\\\example-server\\documents", new IntPtr(1), CancellationToken.None, () =>
            {
                attempts++;
                return Task.FromException<int>(new UnauthorizedAccessException());
            }, _ =>
            {
                prompts++;
                return Task.FromResult(0);
            });
        }
        catch (UnauthorizedAccessException)
        {
        }

        Check(attempts == 2 && prompts == 1, "认证后仍被拒绝时不循环弹出登录框");
        var linux = await ShellAccess.Read(Locations.Linux, false, CancellationToken.None);
        Check(linux.Any(item => item.Name == "docker-desktop" && item.IsFolder && Locations.IsLinuxShare(item.Location)), "本机系统Linux入口实际枚举docker-desktop发行版");
        var desktop = main.Current!;
        await main.Navigate(desktop, Locations.Linux);
        main.UpdateLayout();
        Render(main, Path.Combine(app.Store.Root, "linux-navigation.png"));
        var distribution = linux.First(item => item.Name == "docker-desktop");
        if (await LinuxAccess.IsRunning(distribution.Location, CancellationToken.None))
        {
            var distroEntries = await ShellAccess.Read(distribution.Location, false, CancellationToken.None);
            Check(distroEntries.Count > 0, "通过系统外壳枚举运行中的Linux发行版内部目录");
        }
        else
        {
            bool stoppedMessage = false;
            try
            {
                await ShellAccess.Read(distribution.Location, false, CancellationToken.None);
            }
            catch (IOException error)
            {
                stoppedMessage = error.Message.Contains("未运行", StringComparison.Ordinal);
            }

            Check(stoppedMessage, "停止的Linux发行版提示未运行而不是伪装为空目录");
        }

        await main.Navigate(desktop, originalLocation);
        main.SetTheme("蓝以为情");
        main.UpdateLayout();
        Render(main, Path.Combine(app.Store.Root, "navigation-layout-light.png"));
        main.SetTheme("星河夜色");
        main.EditAddress();
        main.UpdateLayout();
        Render(main, Path.Combine(app.Store.Root, "address-edit-layout.png"));
        main.ExitAddressEdit(true);
    }

    private static void VerifyTabDoubleClick(TabControl tabs, Action<bool, string> check)
    {
        var first = (TabItem)tabs.Items[tabs.Items.Count - 2];
        var second = (TabItem)tabs.Items[tabs.Items.Count - 1];
        var firstHeader = (StackPanel)first.Header;
        var secondHeader = (StackPanel)second.Header;
        var firstText = firstHeader.Children[0];
        var secondText = secondHeader.Children[0];
        var clickCount = typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!;
        int count = tabs.Items.Count;
        bool Click(UIElement target, int clicks, MouseButton button = MouseButton.Left)
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            clickCount.SetValue(args, clicks);
            target.RaiseEvent(args);
            return args.Handled;
        }

        Click(firstText, 1, MouseButton.Right);
        check(!Click(firstText, 2, MouseButton.Right) && tabs.Items.Count == count, "双击右键不关闭标签");
        check(!Click(firstText, 1) && tabs.Items.Count == count, "标签单击保留默认切换行为");
        check(!Click(secondText, 2) && tabs.Items.Count == count, "两次点击落在不同标签时不误关相邻标签");
        Click(firstHeader.Children[1], 1);
        check(!Click(firstText, 2) && tabs.Items.Count == count, "关闭按钮点击不与标签标题点击合并");
        Click(firstText, 1);
        check(Click(firstText, 2) && !tabs.Items.Contains(first) && tabs.Items.Contains(second) && tabs.Items.Count == count - 1, "左键双击直接关闭目标标签并保留同名标签");
    }

    private static async Task VerifyTabOverflow(MainWindow main, TabControl tabs, Action<bool, string> check)
    {
        var original = tabs.SelectedItem;
        var template = tabs.Template;
        var scroll = (ScrollViewer)template.FindName("HeaderScroll", tabs);
        var left = (Button)template.FindName("ScrollTabsLeft", tabs);
        var right = (Button)template.FindName("ScrollTabsRight", tabs);
        var all = (Button)template.FindName("AllTabsButton", tabs);
        var popup = (System.Windows.Controls.Primitives.Popup)template.FindName("AllTabsPopup", tabs);
        var filter = (TextBox)template.FindName("TabListSearch", tabs);
        var list = (ListBox)template.FindName("TabList", tabs);
        var extra = Enumerable.Range(0, 16).Select(index => new BrowserTab(Path.Combine(main.App.Store.Root, $"overflow-group-{index:00}", "同名目录"), false)).ToArray();

        async Task WaitFor(Func<bool> ready)
        {
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && deadline.Elapsed < TimeSpan.FromSeconds(4))
            {
                main.UpdateLayout();
                await Task.Delay(30);
            }
        }

        bool FullyVisible(TabItem item)
        {
            var start = item.TranslatePoint(new Point(), (UIElement)scroll.Content).X;
            return start >= scroll.HorizontalOffset - 1 && start + item.ActualWidth <= scroll.HorizontalOffset + scroll.ViewportWidth + 1;
        }

        try
        {
            foreach (var tab in extra)
            {
                tab.Item.Header = new TextBlock { Text = "同名目录", Width = 126 };
                tabs.Items.Add(tab.Item);
            }

            tabs.SelectedIndex = 0;
            await WaitFor(() => scroll.ScrollableWidth > 0 && scroll.HorizontalOffset < 1 && right.IsVisible);
            check(!left.IsVisible && right.IsVisible, "标签溢出后仅在可滚动方向显示箭头");
            right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => scroll.HorizontalOffset > 1 && left.IsVisible);
            check(scroll.HorizontalOffset > 1 && left.IsVisible, "点击右箭头可以查看后续标签");
            left.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => scroll.HorizontalOffset < 1 && !left.IsVisible);
            check(scroll.HorizontalOffset < 1 && !left.IsVisible, "点击左箭头可找回最左边标签");
            tabs.SelectedItem = extra[^1].Item;
            await WaitFor(() => FullyVisible(extra[^1].Item) && !FullyVisible(extra[0].Item));
            check(FullyVisible(extra[^1].Item) && !FullyVisible(extra[0].Item), "切换到隐藏标签后自动滚入可见区域");

            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => popup.IsOpen && PresentationSource.FromVisual(filter) != null);
            filter.Text = "同名目录";
            check(popup.IsOpen && list.Items.Count == extra.Length, "全部标签菜单保留各个同名标签");
            filter.Text = "overflow-group-00";
            check(list.Items.Count == 1, "可以按完整路径的一部分筛选标签");
            filter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(filter), Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await WaitFor(() => tabs.SelectedItem == extra[0].Item && FullyVisible(extra[0].Item));
            check(!popup.IsOpen && tabs.SelectedItem == extra[0].Item && FullyVisible(extra[0].Item), "菜单按回车激活准确标签并完整显示");

            double offset = scroll.HorizontalOffset;
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => popup.IsOpen && PresentationSource.FromVisual(filter) != null);
            filter.Text = "overflow-group-00";
            filter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(filter), Environment.TickCount, Key.Down) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row), Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Task.Delay(80);
            check(!popup.IsOpen && Math.Abs(offset - scroll.HorizontalOffset) < 1, "从菜单列表确认可见标签时不会移动标签栏");
        }
        finally
        {
            popup.IsOpen = false;
            tabs.SelectedItem = original;
            foreach (var tab in extra)
            {
                tabs.Items.Remove(tab.Item);
            }
        }
    }

    private static object Field(object target, string name) => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target) ?? throw new InvalidOperationException("未找到控件 " + name);
    private static FrameworkElement Find(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
        {
            return element;
        }

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            try
            {
                return Find(VisualTreeHelper.GetChild(root, index), name);
            }
            catch (KeyNotFoundException)
            {
            }
        }

        throw new KeyNotFoundException(name);
    }

    private static void Render(Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
