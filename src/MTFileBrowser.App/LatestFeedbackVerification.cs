using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal static class LatestFeedbackVerification
{
    internal static async Task Run(MainWindow window, string fixture, List<string> results)
    {
        void Check(bool condition, string name)
        {
            if (!condition)
            {
                throw new InvalidOperationException(name);
            }
            results.Add(name + "：通过");
        }

        string report = Path.Combine(fixture, "build-verification.log");
        const string lastLine = "最后一行：HELLO-END";
        File.WriteAllText(report, string.Join("\r\n", Enumerable.Range(1, 1800).Select(i => $"第 {i} 行：预览滚动验证").Append(lastLine)));
        var preview = window.ShowPreview(new FileEntry(Path.GetFileName(report), report, false));
        try
        {
            await WaitFor(() => preview.Content is ScrollViewer, "等待长日志预览加载");
            var scroll = (ScrollViewer)preview.Content;
            var text = ((StackPanel)scroll.Content).Children.OfType<TextBox>().Single();
            scroll.ScrollToEnd();
            await window.Dispatcher.InvokeAsync(() => preview.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            var ending = text.GetRectFromCharacterIndex(text.Text.Length - 1, true);
            var point = text.TranslatePoint(ending.BottomRight, scroll);
            Check(text.Text.EndsWith(lastLine, StringComparison.Ordinal) && !ending.IsEmpty && text.ActualHeight > 4000 && point.Y > 0 && point.Y <= scroll.ViewportHeight + 4, $"长日志只有一套有效滚动，拖到底时末行在视口内 (文本高度={text.ActualHeight:F0}，末行位置={point.Y:F0}，视口={scroll.ViewportHeight:F0})");
        }
        finally
        {
            preview.Close();
        }

        window.OpenLocation(fixture);
        await WaitFor(() => window.Current?.Entries.Any(entry => entry.Location == report) == true, "等待读取验证目录");
        var tab = window.Current!;
        window.UpdateLayout();
        var reportEntry = tab.Entries.Single(entry => entry.Location == report);
        var reportRow = tab.List.ItemContainerGenerator.ContainerFromItem(reportEntry) as DataGridRow;
        var cell = reportRow == null ? null : Descendants(reportRow).OfType<DataGridCell>().FirstOrDefault();
        tab.List.SelectedItem = reportEntry;
        Check(cell != null && MainWindow.FileDragOrigin(cell) == reportEntry && MainWindow.FileDragOrigin(tab.List) == null && MainWindow.FileDragOrigin(tab.BlankLane) == null, "只有真正按下文件行才能开始拖动，即使列表已选中项目，空白也不会拖动它");
        tab.List.UnselectAll();

        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
        var liveRow = (DataGridRow)tab.List.ItemContainerGenerator.ContainerFromItem(reportEntry);
        var reportIcon = Descendants(liveRow).OfType<FileIconImage>().Single();
        await WaitFor(() => reportIcon.IsLoaded && Equals(reportIcon.GetValue(FileIconImage.EntryProperty), reportEntry), "等待行图标完成绑定和加载");
        FileIconImage.SetCutPaths([report], Native.GetClipboardSequenceNumber());
        Check(reportIcon.Opacity > 0 && reportIcon.Opacity < 1, "剪切行淡化图标");
        FileIconImage.SetCutPaths([report], unchecked(Native.GetClipboardSequenceNumber() - 1));
        FileIconImage.ReconcileCutClipboard();
        Check(reportIcon.Opacity == 1, "剪贴板更换后恢复图标");

        string dragRoot = Path.Combine(fixture, "拖放验证");
        string dragFile = Path.Combine(dragRoot, "原文件.txt");
        string dragFolder = Path.Combine(dragRoot, "原文件夹");
        string other = Path.Combine(dragRoot, "目标");
        Directory.CreateDirectory(dragFolder);
        Directory.CreateDirectory(other);
        File.WriteAllText(dragFile, "拖放");
        var handle = new WindowInteropHelper(window).Handle;
        var skipped = await FileOperations.Execute(handle, "move", [dragFile, dragFolder], dragRoot);
        Check(skipped.Count == 0 && File.Exists(dragFile) && Directory.Exists(dragFolder), "文件和文件夹放回原目录不调用空的系统任务");
        var copied = await FileOperations.Execute(handle, "copy", [dragFile], dragRoot);
        Check(copied.Count == 1 && File.Exists(dragFile) && File.Exists(Path.Combine(dragRoot, "原文件-1.txt")), "同目录拖放复制仍保留原文件并使用序号");
        var moved = await FileOperations.Execute(handle, "move", [dragFile, dragFolder], other);
        Check(moved.Count == 2 && !File.Exists(dragFile) && !Directory.Exists(dragFolder) && File.Exists(Path.Combine(other, "原文件.txt")) && Directory.Exists(Path.Combine(other, "原文件夹")), "真正拖到其他目录仍移动文件和文件夹");
        Check(FileOperations.MoveSources([Path.Combine(other, "原文件.txt"), Path.Combine(dragRoot, "原文件-1.txt")], other).SequenceEqual([Path.Combine(dragRoot, "原文件-1.txt")]), "混合移动只跳过已在目标目录的源");

        async Task Create(int type, string name, Func<bool> exists)
        {
            var inputReady = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single(owned => owned.Title == "新建");
                var layout = (StackPanel)dialog.Content;
                layout.Children.OfType<ComboBox>().Single().SelectedIndex = type;
                layout.Children.OfType<TextBox>().Single().Text = name;
                var ok = layout.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => button.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, ok));
            }, DispatcherPriority.Loaded);
            tab.List.UnselectAll();
            var menu = window.FileMenu(tab);
            var create = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "新建"));
            create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, create));
            await inputReady.Task;
            await WaitFor(exists, "等待创建：" + name);
        }

        string folder = Path.Combine(fixture, "版本.1");
        string file = Path.Combine(fixture, "README");
        await Create(0, "版本.1", () => Directory.Exists(folder));
        await Create(1, "README", () => File.Exists(file));
        Check(Directory.Exists(folder) && File.Exists(file) && new FileInfo(file).Length == 0, "通过新建对话框创建带点的文件夹和无后缀空文件");

        string chinese = Path.Combine(fixture, "项目资料");
        string newInstructions = Path.Combine(fixture, "新建说明");
        string recommendation = Path.Combine(fixture, "FPI推荐书籍");
        Directory.CreateDirectory(chinese);
        Directory.CreateDirectory(newInstructions);
        Directory.CreateDirectory(recommendation);
        await window.Navigate(tab, fixture, false);
        await WaitFor(() => tab.Entries.Any(entry => entry.Location == chinese), "等待中文目录");
        tab.List.Focus();
        bool Type(string content)
        {
            var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, tab.List, content)) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
            tab.List.RaiseEvent(input);
            return input.Handled;
        }
        Check(Type("r") && Type("e") && tab.Selected.SingleOrDefault()?.Location == file && window.CurrentLocation == fixture, "直接输入英文名称前缀，选中文件且不自动打开");
        await Task.Delay(1080);
        tab.List.UnselectAll();
        Check(Type("xm") && tab.Selected.SingleOrDefault()?.Location == chinese && window.CurrentLocation == fixture, "XM 匹配项目资料，选中目录且不自动打开");
        var negative = new FileNameJump();
        Check(negative.TryMatch(new[] { tab.Selected.Single() }, -1, fixture, "xj", out var mismatch) && mismatch == null, "XJ 不匹配项目资料");
        await Task.Delay(1080);
        tab.List.UnselectAll();
        Check(Type("xj") && tab.Selected.SingleOrDefault()?.Location == newInstructions, "XJ 匹配新建说明");
        await Task.Delay(1080);
        Check(Type("版本") && tab.Selected.SingleOrDefault()?.Location == folder, "使用中文文本匹配名称开头");
        await Task.Delay(1080);
        Check(Type("推荐") && tab.Selected.SingleOrDefault()?.Location == recommendation && window.CurrentLocation == fixture, "输入法提交推荐，匹配混合名称 FPI推荐书籍 的中间文字");
        var exactFirst = new FileNameJump();
        Check(exactFirst.TryMatch(new FileEntry[] { new("FPI推荐书籍", "", true), new("推荐目录", "", true) }, -1, fixture, "推荐", out var priority) && priority?.Name == "推荐目录", "名称开头匹配优先于中间匹配");
        tab.ApplyFilter("README");
        await Task.Delay(1080);
        Check(Type("xm") && tab.Selected.All(entry => entry.Location != chinese), "键盘跳转只匹配当前列表中的可见条目");
        tab.ApplyFilter("");

        var cmd = AddressCommand.Resolve("cmd", fixture).Command;
        Check(cmd != null && cmd.FileName == Path.Combine(Environment.SystemDirectory, "cmd.exe") && cmd.WorkingDirectory == fixture, "地址栏 cmd 打开系统命令提示符，工作目录为当前目录");
        var withArgs = AddressCommand.Resolve("cmd /k echo %CD%", fixture).Command;
        Check(withArgs?.Arguments == "/k echo %CD%" && withArgs.WorkingDirectory == fixture, "地址栏保留命令参数和交给命令提示符展开的变量");
        Check(AddressCommand.Resolve("版本.1", fixture).Path == folder, "地址栏已有相对路径从当前目录解析");
        string marker = Path.Combine(fixture, "工作目录验证.txt");
        await window.OpenAddress(tab, "pwsh -NoLogo -NoProfile -Command \"[IO.File]::WriteAllText('"+marker.Replace("'", "''")+"',[Environment]::CurrentDirectory)\"");
        await WaitFor(() => File.Exists(marker) && File.ReadAllText(marker) == fixture, "等待命令在当前目录执行");
        Check(window.Current == tab && File.ReadAllText(marker) == fixture, "实际在地址栏启动 PowerShell 7，进程工作目录与当前标签一致");

        Check(MainWindow.DiskUsedPercent(100, 51) == 49 && MainWindow.DiskUsedPercent(100, 50) == 50 && MainWindow.DiskUsedPercent(100, 21) == 79 && MainWindow.DiskUsedPercent(100, 20) == 80, "容量条使用已用百分比和 50%、80% 边界");
        Check(MainWindow.DiskUsedColor(49.99) == null && MainWindow.DiskUsedColor(50) == Color.FromRgb(218, 161, 22) && MainWindow.DiskUsedColor(79.99) == Color.FromRgb(218, 161, 22) && MainWindow.DiskUsedColor(80) == Color.FromRgb(205, 56, 62), "容量条在阈值处使用正确主题色、黄色和红色");

        Check(ShellRouting.UseNative(Locations.Network) && ShellRouting.UseNative("::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", folderView: true) && ShellRouting.UseNative(@"\\server\share", folderView: true) && ShellRouting.UseNative("file://server/share"), "系统网络入口、网络地址和资源管理器网络窗口归 Windows");
        Check(!ShellRouting.UseNative(Locations.Linux) && !ShellRouting.UseNative(@"\\wsl.localhost\Ubuntu", folderView: true) && !ShellRouting.UseNative(@"\\wsl$", folderView: true) && !ShellRouting.UseNative(@"Y:\", folderView: true), "Linux 入口和盘符不受网络原生分流影响");

        var computer = await ShellAccess.Read(Locations.Computer, false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        if (computer.FirstOrDefault(entry => entry.Kind == "网络位置" && entry.Name.Contains("live.sysinternals.com", StringComparison.OrdinalIgnoreCase)) is { } network)
        {
            const string remote = @"\\live.sysinternals.com\DavWWWRoot";
            Check(network.IsFolder && network.BrowseTarget is string target && Locations.Same(target, remote), "从实际网络快捷方式读取远端目标");

            window.OpenLocation(Locations.Computer);
            await WaitFor(() => window.Current?.DevicePage?.Content is StackPanel, "等待此电脑卡片");
            var deviceTab = window.Current!;
            var devicePanel = (StackPanel)deviceTab.DevicePage!.Content;
            var cards = devicePanel.Children.OfType<Expander>().SelectMany(section => ((WrapPanel)section.Content).Children.OfType<Button>()).ToArray();
            Check(cards.SelectMany(button => ((DockPanel)button.Content).Children.OfType<StackPanel>()).SelectMany(panel => panel.Children.OfType<ProgressBar>()).Any(bar => bar.Height == 13), "真实驱动器卡片容量条加粗到 13");
            var card = cards.Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == network.Name);
            var requests = new List<string>();
            var realOpener = window.App.NativeNetworkOpener;
            window.App.NativeNetworkOpener = path =>
            {
                requests.Add(path);
                return Task.CompletedTask;
            };
            try
            {
                int tabCount = window.TabCount;
                card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, card));
                Check(requests.Count == 1 && Locations.Same(requests[0], remote) && window.TabCount == tabCount && window.Current == deviceTab, "此电脑卡片向资源管理器发送真实目标，不建 MT 标签");
                var devices = Descendants(window).OfType<TreeView>().SelectMany(tree => tree.Items.OfType<TreeViewItem>()).First(item => Equals(item.Tag, Locations.Computer));
                devices.IsExpanded = true;
                await WaitFor(() => devices.Items.OfType<TreeViewItem>().Any(node => node.Tag is string path && Locations.Same(path, remote)), "等待左侧网络节点");
                var networkNode = devices.Items.OfType<TreeViewItem>().Single(node => node.Tag is string path && Locations.Same(path, remote));
                networkNode.IsSelected = true;
                networkNode.IsSelected = true;
                Check(requests.Count == 3 && requests.Skip(1).All(path => Locations.Same(path, remote)) && networkNode.Items.Count == 0, "侧栏网络节点重复点击同样转交，且不读取远端目录树");
                Check(!await window.Navigate(deviceTab, remote) && requests.Count == 4 && Locations.Same(requests[3], remote) && window.Current == deviceTab, "地址栏网络地址由原生窗口打开");
                window.OpenLocation(Locations.Network);
                Check(requests.Count == 5 && requests[4] == Locations.Network && window.TabCount == tabCount, "侧栏网络入口交给 Windows，不创建 MT 标签");
            }
            finally
            {
                window.App.NativeNetworkOpener = realOpener;
            }
        }
        else
        {
            results.Add("此电脑无 live.sysinternals.com 快捷方式：跳过现场网络验证");
        }

        window.ActivateLocation(fixture);
        window.UpdateLayout();
        tab.List.UnselectAll();
        await VerifyMenu(tab, false);
        tab.List.SelectedItem = tab.Entries.Single(entry => entry.Location == file);
        await VerifyMenu(tab, true);

        string manyDirectory = Path.Combine(fixture, "原生多选验证");
        Directory.CreateDirectory(manyDirectory);
        var many = Enumerable.Range(1, 513).Select(i => Path.Combine(manyDirectory, $"{i}.txt")).ToArray();
        foreach (var path in many)
        {
            File.WriteAllText(path, "");
        }
        bool multiPrepared = false;
        await ShellMenu.ShowAsync(new WindowInteropHelper(window).Handle, many, new ShellMenu.Placement(new Point(30, 30), Rect.Empty), () => false, _ => multiPrepared = true).WaitAsync(TimeSpan.FromSeconds(30));
        Check(multiPrepared, "同一目录一次为 513 个条目建立真正的 Windows 原生菜单");

        var prepared = new TaskCompletionSource<ShellMenu.Preparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var continuePreparation = new ManualResetEventSlim();
        bool allowMenu = true;
        var delayed = ShellMenu.ShowAsync(new WindowInteropHelper(window).Handle, file, new ShellMenu.Placement(new Point(30, 30), Rect.Empty), () => window.Dispatcher.Invoke(() => allowMenu), measures =>
        {
            prepared.TrySetResult(measures);
            continuePreparation.Wait(TimeSpan.FromSeconds(3));
        });
        try
        {
            var duration = await prepared.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!delayed.IsCompleted && ShellMenu.TrackingWindow == IntPtr.Zero, $"原生菜单准备等待期间界面继续执行 (解析 {duration.Parse}／绑定 {duration.Bind}／获取处理器 {duration.Handler}／生成菜单项 {duration.Items} 毫秒)");
            allowMenu = false;
        }
        finally
        {
            continuePreparation.Set();
        }
        Check(await delayed.WaitAsync(TimeSpan.FromSeconds(4)) && ShellMenu.TrackingWindow == IntPtr.Zero, "已取消的请求在准备完成后不打开迟到的原生菜单");

        async Task VerifyMenu(BrowserTab current, bool selected)
        {
            window.Activate();
            var menu = window.FileMenu(current);
            menu.PlacementTarget = current.List;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Center;
            menu.IsOpen = true;
            var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Tag, "NativeShellSubmenu"));
            await WaitFor(() => item.IsLoaded && item.ActualHeight > 0, "等待原生菜单触发行");
            await window.Dispatcher.InvokeAsync(() => menu.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            item.ApplyTemplate();
            Check(item.Template.FindName("arrow", item) is TextBlock { Visibility: Visibility.Visible }, (selected ? "文件" : "空白") + "菜单右侧默认显示箭头");
            var observation = Task.Run(async () =>
            {
                IntPtr worker = IntPtr.Zero;
                try
                {
                    for (int i = 0; i < 140; i++)
                    {
                        worker = ShellMenu.TrackingWindow;
                        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
                        if (worker != IntPtr.Zero && GetGUIThreadInfo(GetWindowThreadProcessId(worker, IntPtr.Zero), ref info))
                        {
                            if ((info.Flags & 0x14) != 0 && info.MenuOwner == worker)
                            {
                                await window.Dispatcher.InvokeAsync(() => menu.IsOpen = false);
                                await Task.Delay(500);
                                return ShellMenu.TrackingWindow == worker && GetGUIThreadInfo(GetWindowThreadProcessId(worker, IntPtr.Zero), ref info) && (info.Flags & 0x14) != 0 && info.MenuOwner == worker;
                            }
                        }
                        await Task.Delay(25);
                    }
                    return false;
                }
                finally
                {
                    ShellMenu.Dismiss(worker);
                }
            });
            try
            {
                item.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                Check(await observation, (selected ? "文件" : "空白") + "菜单悬停展开后，关闭第一层，Windows 原生菜单仍持续跟踪输入");
                await WaitFor(() => !menu.IsOpen && ShellMenu.TrackingWindow == IntPtr.Zero, "等待原生菜单关闭完成");
            }
            finally
            {
                menu.IsOpen = false;
            }
        }
    }

    private static async Task WaitFor(Func<bool> condition, string name)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(30);
        }
        throw new TimeoutException(name);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
}
