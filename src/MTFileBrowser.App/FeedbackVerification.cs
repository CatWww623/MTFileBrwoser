using System.Reflection;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal static class FeedbackVerification
{
    internal static async Task Run(BrowserApplication app, MainWindow window, string fixture, List<string> results)
    {
        void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }

            results.Add(label + "：通过");
        }

        string parent = Path.Combine(fixture, "反馈验证");
        string child = Path.Combine(parent, "子目录");
        Directory.CreateDirectory(child);
        string document = Path.Combine(parent, "预览测试.txt");
        File.WriteAllText(document, "预览窗口生命周期验证", new System.Text.UTF8Encoding(false));
        window.OpenLocation(parent);
        await WaitFor(() => window.Current?.Entries.Any(item => item.Location == document) == true, "等待反馈验证目录");
        var tab = window.Current!;
        var text = tab.Entries.Single(item => item.Location == document);
        tab.List.SelectedItem = text;
        tab.List.Focus();
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Space) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        await WaitFor(() => window.OwnedWindows.OfType<Window>().Any(item => item.Title.StartsWith("预览 — ") && item.Content is ScrollViewer), "等待空格预览加载");
        var preview = window.OwnedWindows.OfType<Window>().Single(item => item.Title.StartsWith("预览 — "));
        preview.Close();
        window.ShowPreview(text).Close();
        await Task.Delay(80);
        Check(!window.OwnedWindows.OfType<Window>().Any(item => item.Title.StartsWith("预览 — ")), "空格预览在读取完成后与读取中均可关闭");

        tab.List.SelectedItem = tab.Entries.Single(item => item.IsFolder);
        int previousCount = window.TabCount;
        var menu = window.FileMenu(tab, tab.List.ContextMenu);
        Click(menu, "在新标签打开");
        await WaitFor(() => window.CurrentLocation == child && window.Current?.List.ItemsSource != null, "等待右键菜单打开新标签");
        Check(ReferenceEquals(menu, tab.List.ContextMenu) && window.TabCount == previousCount + 1, "右键菜单保持当前实例并打开子目录新标签");
        var childTab = window.Current!;
        window.UpdateLayout();
        var header = childTab.List.InputHitTest(new Point(75, 10)) as DependencyObject;
        var blank = childTab.List.InputHitTest(new Point(75, Math.Min(180, childTab.List.ActualHeight - 10))) as DependencyObject;
        Check(!window.HandleFileListDoubleClick(childTab, header), "双击表头不触发上一级");
        if (!window.HandleFileListDoubleClick(childTab, blank))
        {
            throw new InvalidOperationException($"空白点击未返回上一级；命中：{blank?.GetType().Name ?? "无"}，文件区高度：{childTab.List.ActualHeight:0}");
        }

        Check(true, "双击实际列表空白触发上一级");
        await WaitFor(() => window.Current == tab, "等待返回上一级并激活已有标签");
        tab.List.SelectedItem = tab.Entries.Single(item => item.IsFolder);
        Click(window.FileMenu(tab, tab.List.ContextMenu), "在新标签打开");
        Check(window.Current == childTab && window.TabCount == previousCount + 1, "在新标签打开激活相同路径的已有标签");
        window.ActivateLocation(parent);
        await window.Navigate(tab, parent);
        tab.List.SelectedItem = tab.Entries.Single(item => item.Location == document);
        Click(window.FileMenu(tab, tab.List.ContextMenu), "在标签中定位文件");
        await WaitFor(() => window.Current?.List.SelectedItem is FileEntry entry && entry.Location == document, "等待定位普通文件");
        Check(window.TabCount == previousCount + 1, "普通文件在所在目录的标签定位且不新开重复标签");

        var tree = Visuals<TreeView>(window).First();
        var devices = tree.Items.OfType<TreeViewItem>().Single(item => System.Windows.Automation.AutomationProperties.GetName(item) == "移动设备与系统位置");
        devices.IsExpanded = true;
        await WaitFor(() => !devices.Items.OfType<TreeViewItem>().Any(item => Equals(item.Header, "正在读取…")), "等待系统位置展开");
        var drives = tree.Items.OfType<TreeViewItem>().Where(item => item != devices).Select(item => (string)item.Tag).ToArray();
        Check(devices.Items.OfType<TreeViewItem>().All(item => item.Tag is string path && !drives.Any(drive => Locations.Same(path, drive))), "移动设备与系统位置不再重复列出盘符");
        Check(tree.Items.OfType<TreeViewItem>().Concat(devices.Items.OfType<TreeViewItem>()).All(item => item.Header is StackPanel row && row.Children.OfType<FileIconImage>().Single().Source != null), "盘符和系统位置树节点显示图标");

        var scope = (ComboBox)typeof(MainWindow).GetField("searchMode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        scope.SelectedIndex = 2;
        Check(await window.Navigate(tab, parent, false) && scope.SelectedIndex == 2 && tab.Entries.Count > 0 && !tab.IsSearch, "切换目录保留搜索范围，空搜索仍显示文件");
        window.ActivateLocation(child);
        Check(scope.SelectedIndex == 2, "切换标签保留当前窗口的搜索范围");
        window.ActivateLocation(parent);
        scope.SelectedIndex = 0;

        bool cancelled = false;
        try
        {
            FileOperations.CheckResult(unchecked((int)0x80270000), true, 0);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Check(cancelled, "回收确认取消码被识别为取消");
        bool failed = false;
        try
        {
            FileOperations.CheckResult(unchecked((int)0x80070005), true, 0);
        }
        catch (Exception error)when (error is not OperationCanceledException)
        {
            failed = true;
        }

        Check(failed, "回收真正失败时仍保留错误");

        var actualIcon = await Native.ResolveIcon(new FileEntry("MTFileBrowser.exe", Environment.ProcessPath!, false), () => true).WaitAsync(TimeSpan.FromSeconds(4));
        app.Settings.Favorites.Add(new Favorite { Name = "程序验证收藏", Location = Environment.ProcessPath!, Group = "程序", IsFolder = false });
        app.RefreshFavorites();
        window.UpdateLayout();
        var bookmarks = (StackPanel)Visuals<ScrollViewer>(window).Single(viewer => viewer.Name == "FavoritesBar").Content;
        Check(bookmarks.Children.OfType<Button>().All(button => button.Content is string label && (label.StartsWith("▾ ") || label == "＋ 收藏")) &&
            bookmarks.Children.OfType<Button>().Count(button => Equals(button.Content, "＋ 收藏")) == 1 &&
            !Visuals<StackPanel>(window).Single(panel => panel.Name == "OperationsBar").Children.OfType<Button>().Any(button => Equals(button.Content, "☆ 收藏")), "顶部收藏栏只显示分组并保留唯一的添加入口");
        var sidebar = (StackPanel)typeof(MainWindow).GetField("sidebar", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var groupPanel = (StackPanel)sidebar.Children.OfType<Expander>().Single(item => Equals(item.Header, "程序")).Content;
        var favoriteRow = (StackPanel)groupPanel.Children.OfType<Button>().Single().Content;
        var favoriteIcon = favoriteRow.Children.OfType<FileIconImage>().Single();
        await WaitFor(() => actualIcon != null && ReferenceEquals(favoriteIcon.Source, actualIcon), "等待程序收藏加载原始图标");
        Check(true, "程序收藏显示实际文件图标");
        await VerifyFavoriteGroups(app, window, bookmarks, sidebar, document, Check);

        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single(item => item.Title == "收藏分组验证");
            dialog.UpdateLayout();
            Visuals<ComboBox>(dialog).Single().SelectedItem = "程序";
            Visuals<Button>(dialog).Single(button => Equals(button.Content, "确定")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        Check(Dialogs.Input(window, "收藏分组验证", "选择已有分组，或填写新分组。", "常用", ["常用", "程序"]) == "程序", "收藏分组选择已有选项后可确认");

        bool actionsFit = false;
        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single(item => item.Title == "重命名验证");
            dialog.UpdateLayout();
            var actions = Visuals<Button>(dialog).Where(button => Equals(button.Content, "确定") || Equals(button.Content, "取消")).ToArray();
            var panel = (FrameworkElement)dialog.Content;
            actionsFit = actions.Length == 2 && actions.All(button => button.ActualHeight >= 28 && button.TranslatePoint(new Point(0, button.ActualHeight), panel).Y <= panel.ActualHeight);
            actions.Single(button => Equals(button.Content, "确定")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        string? result = Dialogs.Input(window, "重命名验证", string.Concat(Enumerable.Repeat("这是一段会自动换行的提示文字。", 6)), "验证.txt");
        Check(actionsFit && result == "验证.txt", "多行提示的输入对话框显示完整按钮并可确定");

        var executable = new FileEntry("MTFileBrowser.exe", Environment.ProcessPath!, false);
        Check(await Native.ResolveIcon(executable, () => true).WaitAsync(TimeSpan.FromSeconds(4)) is BitmapSource { PixelWidth: > 0 }, "按实际程序路径读取系统图标");
        Check(Native.Icon(new FileEntry("未知类型.no-icon-test", Path.Combine(parent, "未知类型.no-icon-test"), false)) != null, "未注册文件类型有默认图标");
    }

    private static async Task VerifyFavoriteGroups(BrowserApplication app, MainWindow window, StackPanel bookmarks, StackPanel sidebar, string document, Action<bool, string> check)
    {
        const string oldName = "GroupTest";
        const string newName = "grouptest";
        string folder = Path.GetDirectoryName(document)!;
        app.Settings.Favorites.Add(new Favorite { Name = "分组验证文件", Location = document, Group = oldName, IsFolder = false });
        app.Settings.Favorites.Add(new Favorite { Name = "分组验证目录", Location = folder, Group = oldName, IsFolder = true });
        app.RefreshFavorites();
        window.UpdateLayout();
        Button Top(string group) => bookmarks.Children.OfType<Button>().Single(button => Equals(button.Content, "▾ " + group));
        Expander Side(string group) => sidebar.Children.OfType<Expander>().Single(expander => Equals(expander.Header, group));
        string[] MenuNames(ContextMenu menu) => menu.Items.OfType<MenuItem>().Select(item => (string)item.Header).ToArray();
        string[] SideOrder() => sidebar.Children.OfType<Expander>().Select(expander => (string)expander.Header).ToArray();
        string[] TopOrder() => bookmarks.Children.OfType<Button>().Select(button => (string)button.Content).Where(label => label.StartsWith("▾ ")).Select(label => label[2..]).ToArray();
        var identities = app.Settings.Favorites.Select(favorite => (favorite.Id, favorite.Name, favorite.Location, favorite.IsFolder)).ToArray();
        var firstOrder = SideOrder();
        check(firstOrder.SequenceEqual(TopOrder()) && MenuNames(Top(oldName).ContextMenu).SequenceEqual(MenuNames(Side(oldName).ContextMenu)), "顶部与左侧使用一致的分组顺序和右键菜单");

        void WithDialog(ContextMenu menu, string action, string title, Action<Window> inspect)
        {
            _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single(item => item.Title == title);
                dialog.UpdateLayout();
                inspect(dialog);
            }));
            Click(menu, action);
        }

        static void Press(Window dialog, string label) => Visuals<Button>(dialog).Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool nameValidated = false;
        WithDialog(Top(oldName).ContextMenu, "重命名分组", "重命名收藏分组", dialog =>
        {
            var input = Visuals<TextBox>(dialog).Single();
            nameValidated = input.Text == oldName && input.SelectedText == oldName;
            input.Text = "  ";
            Press(dialog, "确定");
            nameValidated &= dialog.IsVisible && Visuals<TextBlock>(dialog).Any(text => text.IsVisible && text.Text.Contains("请输入分组名称"));
            input.Text = " 程序 ";
            Press(dialog, "确定");
            nameValidated &= dialog.IsVisible && Visuals<TextBlock>(dialog).Any(text => text.IsVisible && text.Text.Contains("同名分组"));
            input.Text = " " + newName + " ";
            Press(dialog, "确定");
        });
        check(nameValidated, "分组重命名预填旧名称并拦截空名和同名");
        check(SideOrder().SequenceEqual(firstOrder.Select(group => group == oldName ? newName : group)) && SideOrder().SequenceEqual(TopOrder()), "改名允许调整大小写并保留两处的分组位置");
        check(app.Store.Load().Favorites.Where(favorite => favorite.Group == newName).Select(favorite => favorite.Name).SequenceEqual(new[] { "分组验证文件", "分组验证目录" }) && identities.SequenceEqual(app.Settings.Favorites.Select(favorite => (favorite.Id, favorite.Name, favorite.Location, favorite.IsFolder))), "改名保存分组且不改变任何收藏的身份、路径、名称和顺序");
        WithDialog(Side(newName).ContextMenu, "重命名分组", "重命名收藏分组", dialog =>
        {
            Visuals<TextBox>(dialog).Single().Text = "不保存";
            Press(dialog, "取消");
        });
        check(SideOrder().Contains(newName) && !SideOrder().Contains("不保存"), "取消重命名保留原分组");

        var createDrop = typeof(DragEventArgs).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)!;
        bool Drop(FrameworkElement target, IDataObject data, Point point)
        {
            var args = (DragEventArgs)createDrop.Invoke([data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, point]);
            args.RoutedEvent = DragDrop.DropEvent;
            target.RaiseEvent(args);
            return args.Handled && args.Effects == DragDropEffects.Move;
        }

        window.UpdateLayout();
        var topTarget = Top(firstOrder[0]);
        var groupDrag = new DataObject("MTFileBrowser.FavoriteGroup", newName);
        check(Drop(topTarget, groupDrag, new Point(topTarget.ActualWidth / 4, 5)) && SideOrder()[0] == newName && SideOrder().SequenceEqual(TopOrder()), "顶部左半边接收分组拖放并同步到左侧");
        window.UpdateLayout();
        var targetExpander = Side(firstOrder[^2]);
        var sideTarget = Visuals<System.Windows.Controls.Primitives.ToggleButton>(targetExpander).Single(button => button.TemplatedParent == targetExpander);
        check(Drop(sideTarget, groupDrag, new Point(5, sideTarget.ActualHeight * 3 / 4)) && SideOrder()[^1] == newName && SideOrder().SequenceEqual(TopOrder()), "左侧下半边接收分组拖放并同步到顶部");
        check(app.Store.Load().FavoriteGroupOrder.SequenceEqual(TopOrder()) && identities.SequenceEqual(app.Settings.Favorites.Select(favorite => (favorite.Id, favorite.Name, favorite.Location, favorite.IsFolder))), "分组顺序写入配置且不改变收藏列表");

        Button[] FavoriteRows() => ((StackPanel)Side(newName).Content).Children.OfType<Button>().ToArray();
        static string Label(StackPanel row) => row.Children.OfType<TextBlock>().Single().Text;
        var originalItems = app.Settings.Favorites.Where(favorite => favorite.Group == newName).ToArray();
        var otherIds = app.Settings.Favorites.Where(favorite => favorite.Group != newName).Select(favorite => favorite.Id).ToArray();
        var groupOrder = TopOrder();
        var favoriteDrag = new DataObject("MTFileBrowser.Favorite", originalItems[0].Id);
        window.UpdateLayout();
        var lastRow = FavoriteRows()[1];
        check(Drop(lastRow, favoriteDrag, new Point(5, lastRow.ActualHeight * 3 / 4)), "左侧收藏可以拖到组内最后一项后面");
        var reversedNames = originalItems.Reverse().Select(favorite => favorite.Name).ToArray();
        check(FavoriteRows().Select(row => Label((StackPanel)row.Content)).SequenceEqual(reversedNames) && app.Store.Load().Favorites.Where(favorite => favorite.Group == newName).Select(favorite => favorite.Id).SequenceEqual(originalItems.Reverse().Select(favorite => favorite.Id)), "组内拖放更新左侧顺序并写入可重新载入的配置");
        check(TopOrder().SequenceEqual(groupOrder) && app.Settings.Favorites.Where(favorite => favorite.Group != newName).Select(favorite => favorite.Id).SequenceEqual(otherIds), "组内排序保留其他收藏和分组顺序");

        window.UpdateLayout();
        Top(newName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();
        var topItems = PresentationSource.CurrentSources.Cast<PresentationSource>().Where(source => source.RootVisual != null).SelectMany(source => Visuals<ContextMenu>(source.RootVisual)).Where(menu => menu.IsOpen).SelectMany(menu => menu.Items.OfType<MenuItem>()).Where(entry => entry.Header is StackPanel row && reversedNames.Contains(Label(row))).ToArray();
        check(topItems.Select(entry => Label((StackPanel)entry.Header)).SequenceEqual(reversedNames), "顶部收藏菜单立即显示左侧拖放后的组内顺序");
        var item = topItems[1];
        var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent };
        item.RaiseEvent(rightClick);
        await WaitFor(() => item.ContextMenu.IsOpen, "等待顶部收藏打开右键菜单");
        var sideFavorite = ((StackPanel)Side(newName).Content).Children.OfType<Button>().First();
        check(rightClick.Handled && MenuNames(item.ContextMenu).SequenceEqual(MenuNames(sideFavorite.ContextMenu)), "顶部展开后的收藏项支持与左侧一致的右键操作");
        item.ContextMenu.IsOpen = false;
        window.UpdateLayout();
        var firstRow = FavoriteRows()[0];
        check(Drop(firstRow, favoriteDrag, new Point(5, firstRow.ActualHeight / 4)) && app.Store.Load().Favorites.Where(favorite => favorite.Group == newName).Select(favorite => favorite.Id).SequenceEqual(originalItems.Select(favorite => favorite.Id)), "左侧收藏可插到目标项前面并保存顺序");

        bool warning = false;
        var beforeDelete = SettingsStore.ExportFavorites(app.Settings.Favorites);
        var beforeDeleteOrder = TopOrder();
        WithDialog(Side(newName).ContextMenu, "删除分组", "删除收藏分组", dialog =>
        {
            warning = Visuals<TextBlock>(dialog).Any(text => text.Text.Contains(newName) && text.Text.Contains("2 条收藏快捷方式") && text.Text.Contains("原文件和文件夹不受影响")) && Visuals<Button>(dialog).Single(button => Equals(button.Content, "取消")).IsDefault;
            Press(dialog, "取消");
        });
        check(warning && beforeDelete == SettingsStore.ExportFavorites(app.Settings.Favorites) && beforeDeleteOrder.SequenceEqual(TopOrder()), "删除提示分组和快捷方式数量，默认取消且不改变任何内容");
        WithDialog(Top(newName).ContextMenu, "删除分组", "删除收藏分组", dialog => Press(dialog, "确认删除"));
        check(!app.Store.Load().Favorites.Any(favorite => favorite.Group == newName) && TopOrder().SequenceEqual(beforeDeleteOrder.Where(group => group != newName)) && TopOrder().SequenceEqual(SideOrder()) && File.Exists(document) && Directory.Exists(folder), "确认只删除所选分组的收藏快捷方式，保留其他分组和真实文件");
    }

    internal static async Task VerifyPermanentDelete(MainWindow window, string fixture, List<string> results)
    {
        string id = Guid.NewGuid().ToString("N");
        string file = Path.Combine(fixture, $"delete-file-{id}.txt");
        string folder = Directory.CreateDirectory(Path.Combine(fixture, $"delete-folder-{id}")).FullName;
        string untouched = Path.Combine(fixture, "untouched.txt");
        File.WriteAllText(file, "fixture");
        File.WriteAllText(Path.Combine(folder, "nested.txt"), "fixture");
        File.WriteAllText(untouched, "fixture");
        var tab = window.Current!;
        await window.Navigate(tab, fixture);
        tab.List.SelectedItem = tab.Entries.Single(entry => entry.Location == file);
        var items = window.FileMenu(tab).Items.OfType<MenuItem>().ToArray();
        int recycle = Array.FindIndex(items, item => Equals(item.Header, "删除到回收站"));
        if (recycle < 0 || recycle + 1 >= items.Length || !Equals(items[recycle + 1].Header, "彻底删除")
            || items[recycle + 1].InputGestureText != "Shift+Delete")
        {
            throw new InvalidOperationException("彻底删除入口或快捷键提示位置错误");
        }
        results.Add("右键彻底删除紧接删除到回收站，并显示 Shift+Delete");
        var permanent = items[recycle + 1];
        var undoCount = FileOperations.Undo.Count;
        Task ClickMenu()
        {
            permanent.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            return Task.CompletedTask;
        }

        async Task Confirm(Func<Task> invoke, bool accept)
        {
            var answer = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().SingleOrDefault(candidate => candidate.Title == "彻底删除");
                if (dialog == null) return false;
                var cancel = Visuals<Button>(dialog).Single(button => Equals(button.Content, "取消"));
                var confirm = Visuals<Button>(dialog).Single(button => Equals(button.Content, "彻底删除"));
                (accept ? confirm : cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return cancel.IsDefault;
            }, DispatcherPriority.Background);
            await invoke();
            if (!await answer) throw new InvalidOperationException("未显示彻底删除确认框，或取消未设为默认按钮");
        }

        await Confirm(ClickMenu, false);
        if (!File.Exists(file)) throw new InvalidOperationException("取消后文件丢失");
        results.Add("确认框默认取消，取消后原文件仍在");
        await Confirm(ClickMenu, true);
        await WaitFor(() => !File.Exists(file) && tab.Entries.All(entry => entry.Location != file), "等待右键彻底删除文件后刷新");
        results.Add("右键确认后删除所选文件并刷新列表");

        tab.List.SelectedItem = tab.Entries.Single(entry => entry.Location == folder);
        await Confirm(() => window.DeleteSelected(ModifierKeys.Shift), true);
        await WaitFor(() => !Directory.Exists(folder) && tab.Entries.All(entry => entry.Location != folder), "等待 Shift+Delete 彻底删除文件夹");
        results.Add("Shift+Delete 走同一确认流程并删除包含文件的目录");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var recycled = await ShellAccess.Read(Locations.RecycleBin, true, timeout.Token);
        if (recycled.Any(entry => entry.Name.Contains(id, StringComparison.OrdinalIgnoreCase))
            || FileOperations.Undo.Count != undoCount || !File.Exists(untouched))
        {
            throw new InvalidOperationException("彻底删除影响了回收站、撤销记录或未选中的文件");
        }
        results.Add("彻底删除的项目未进入回收站或撤销记录，未选文件保留");
    }

    internal static async Task VerifySearchSizes(BrowserApplication app, MainWindow window, string fixture, List<string> results)
    {
        string scope = Path.Combine(fixture, "search-sizes");
        string nested = Directory.CreateDirectory(Path.Combine(scope, "nested")).FullName;
        string nonempty = Path.Combine(nested, "full-size-check.txt");
        string empty = Path.Combine(nested, "empty-size-check.txt");
        string missing = Path.Combine(nested, "missing-size-check.txt");
        string outside = Path.Combine(fixture, "outside-size-check.txt");
        File.WriteAllBytes(nonempty, new byte[17]);
        File.WriteAllBytes(empty, []);
        File.WriteAllBytes(outside, new byte[31]);
        await window.Navigate(window.Current!, scope);
        var mode = (ComboBox)typeof(MainWindow).GetField("searchMode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var box = (TextBox)typeof(MainWindow).GetField("search", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        FileEntry? Row(string path) => window.Current?.List.Items.OfType<FileEntry>().SingleOrDefault(entry => entry.Location == path);

        mode.SelectedIndex = 1;
        box.Text = "size-check.txt";
        await WaitFor(() => Row(nonempty)?.SizeText == "17 B" && Row(empty)?.SizeText == "0 B", "递归扫描显示实际大小和空文件");
        results.Add("包含子目录的直接扫描显示实际大小和空文件");

        var snapshot = new SearchIndex();
        snapshot.Replace(fixture, new[] { nonempty, empty, missing, outside }.Select(path => new IndexedName(path, false)));
        string saved = Path.Combine(fixture, "search-sizes.mtidx");
        snapshot.SaveSource(fixture, saved);
        app.Index.LoadSource(saved);
        box.Text = "size-check";
        await WaitFor(() => Row(nonempty)?.SizeText == "17 B" && Row(empty)?.SizeText == "0 B"
            && Row(missing)?.SizeText == "" && Row(outside) == null, "包含子目录使用已有索引时显示文件大小");
        results.Add("包含子目录使用原格式索引时区分非空、空文件和失效记录");

        mode.SelectedIndex = 2;
        await WaitFor(() => Row(nonempty)?.SizeText == "17 B" && Row(empty)?.SizeText == "0 B"
            && Row(missing)?.SizeText == "" && Row(outside)?.SizeText == "31 B", "全盘索引显示文件大小");
        results.Add("全盘索引跨目录显示实际大小，失效记录留空");
    }

    private static void Click(ContextMenu menu, string header)
    {
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T match)
        {
            yield return match;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            foreach (var item in Visuals<T>(VisualTreeHelper.GetChild(parent, i)))
            {
                yield return item;
            }
        }
    }

    private static async Task WaitFor(Func<bool> condition, string label, CancellationToken cancellation = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(cancellation.CanBeCanceled ? TimeSpan.FromSeconds(18) : TimeSpan.FromSeconds(5));
        while (!condition())
        {
            try
            {
                await Task.Delay(30, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(label);
            }
        }
    }
}
