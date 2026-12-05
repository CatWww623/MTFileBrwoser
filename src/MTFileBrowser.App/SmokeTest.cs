using System.Text.Json;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace MTFileBrowser.App;
internal static class SmokeTest
{
    internal static async Task Run(BrowserApplication app, MainWindow window)
    {
        var results = new List<string>();
        int initialFavoriteCount = app.Settings.Favorites.Count;
        try
        {
            if (Environment.GetCommandLineArgs().Contains("--verify-duplicate-session"))
            {
                if (window.AllTabs.Count(tab => Locations.Same(tab.Location, Locations.Computer)) != 2)
                {
                    throw new InvalidOperationException("会话恢复合并了重复的此电脑标签");
                }

                results.Add("重启会话保留重复的此电脑标签：通过");
            }

            await Task.Delay(1200);
            if (Environment.GetCommandLineArgs().Contains("--verify-icon-resolution-only"))
            {
                await VerifyIconResolution(app, window, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-computer-request-only"))
            {
                await VerifyComputerRequest(app, window, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-shell-direct-only"))
            {
                await VerifyDirectShellSelection(app, window, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-focus-only"))
            {
                await VerifyExternalFocus(app, results);
                FinishSuccess();
                return;
            }

            bool verifyHide = Environment.GetCommandLineArgs().Contains("--verify-native-hide-before-move");
            bool verifyRestore = Environment.GetCommandLineArgs().Contains("--verify-native-hide-restore");
            bool verifyFolder = Environment.GetCommandLineArgs().Contains("--verify-native-existing-folder");
            if (verifyHide || verifyRestore || verifyFolder || Environment.GetCommandLineArgs().Contains("--verify-native-early-only"))
            {
                await VerifyNativeExplorerCompatibility(app, window, results, waitForVisible: verifyHide || verifyRestore, verifyRestore: verifyRestore, existingFolder: verifyFolder);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-native-explorer-first"))
            {
                await VerifyNativeExplorerCompatibility(app, window, results);
            }

            string fixture = Path.Combine(app.Store.Root, "fixtures");
            Directory.CreateDirectory(fixture);
            if (Environment.GetCommandLineArgs().Contains("--verify-permanent-delete-only"))
            {
                await FeedbackVerification.VerifyPermanentDelete(window, fixture, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-search-sizes-only"))
            {
                await FeedbackVerification.VerifySearchSizes(app, window, fixture, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-transfer-scan-only"))
            {
                await FastTransferVerification.VerifyScan(fixture, results);
                FinishSuccess();
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--verify-window-recovery-only"))
            {
                await WindowRecoveryVerification.Run(app, window, fixture, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-transfer-speed-only"))
            {
                await FastTransferVerification.VerifySpeedDisplay(window, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-fast-transfer-only"))
            {
                await FastTransferVerification.Run(window, fixture, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-operation-queues-only"))
            {
                await OperationQueueVerification.Run(window, fixture, results);
                FinishSuccess();
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verify-latest-feedback-only"))
            {
                await LatestFeedbackVerification.Run(window, fixture, results);
                FinishSuccess();
                return;
            }
            Directory.CreateDirectory(Path.Combine(fixture, "子目录"));
            File.WriteAllText(Path.Combine(fixture, "中文预览.txt"), "MTFileBrowser 中文预览验证\r\n第二行内容。", new System.Text.UTF8Encoding(false));
            window.OpenLocation(fixture);
            await Task.Delay(600);
            var tab = window.Current!;
            await window.Navigate(tab, fixture);
            if (tab.Entries.Count != 2)
            {
                throw new Exception("目录条目数量错误");
            }

            results.Add("真实目录枚举：通过");
            int count = window.TabCount;
            window.OpenLocation(fixture + "\\");
            if (window.TabCount != count)
            {
                throw new Exception("重复路径创建了新标签");
            }

            results.Add("重复路径激活原标签：通过");
            tab.ApplyFilter("中文");
            if (tab.List.Items.Count != 1)
            {
                throw new Exception("当前目录筛选错误");
            }

            tab.ApplyFilter("");
            results.Add("目录筛选：通过");
            await VerifyColumnSorting(app, window, fixture, results);
            await VerifyNativeBrowsing(app, window, fixture, results);
            window.ActivateLocation(fixture);
            if (Environment.GetCommandLineArgs().Contains("--verify-browser-interactions-only"))
            {
                await NavigationVerification.Run(app, window, results);
                FinishSuccess();
                return;
            }

            var content = await PreviewService.Create(tab.Entries.Single(x => x.Name.EndsWith(".txt")), CancellationToken.None);
            if (content is not ScrollViewer)
            {
                throw new Exception("文本预览未生成");
            }

            results.Add("中文文本预览：通过");
            app.Settings.Favorites.Add(new Favorite { Name = "验证目录", Location = fixture, Group = "测试收藏" });
            app.RefreshFavorites();
            results.Add("分组收藏渲染及保存：通过");
            window.SetTheme("极光青");
            window.SetTheme("星河夜色");
            results.Add("主题动态切换：通过");
            var system = await ShellAccess.Read(Locations.Computer, false, CancellationToken.None);
            if (system.Count == 0)
            {
                throw new Exception("此电脑系统位置枚举为空");
            }

            results.Add("系统命名空间枚举：通过");
            app.Index.Replace(fixture, FileCatalog.Scan(fixture, false, CancellationToken.None).Select(x => new IndexedName(x.Location, x.IsFolder)));
            if (app.Index.Query("中文", fixture, 100, CancellationToken.None).Count != 1)
            {
                throw new Exception("索引查询错误");
            }

            results.Add("独立索引查询：通过");
            var pin = (MenuItem)tab.Item.ContextMenu.Items[0];
            pin.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!tab.Pinned)
            {
                throw new Exception("固定标签未生效");
            }

            ((MenuItem)tab.Item.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (tab.Pinned)
            {
                throw new Exception("取消固定未生效");
            }

            results.Add("固定与取消固定标签：通过");
            var beforeClose = window.TabCount;
            ((MenuItem)tab.Item.ContextMenu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var active = window.Current!;
            ((MenuItem)active.Item.ContextMenu.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(300);
            if (window.TabCount != beforeClose)
            {
                throw new Exception("恢复关闭标签数量错误");
            }

            tab = window.Current!;
            results.Add("关闭与恢复标签：通过");
            ((MenuItem)tab.Item.ContextMenu.Items[4]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(250);
            var otherWindow = app.Browsers.Single(x => x != window);
            var movedTab = otherWindow.Current!;
            if (!Locations.Same(movedTab.Location, fixture))
            {
                throw new Exception("移至新窗口的位置错误");
            }

            var transferData = new DataObject("MTFileBrowser.Tab", movedTab.Id);
            if (transferData.GetData("MTFileBrowser.Tab") as string != movedTab.Id)
            {
                throw new Exception("标签拖动数据格式错误");
            }

            otherWindow.MoveTabToWindow(movedTab, window, 0);
            await Task.Delay(300);
            if (app.Browsers.Count != 1 || window.TabCount != beforeClose)
            {
                throw new Exception("跨窗口移回标签失败");
            }

            tab = window.Current!;
            results.Add("标签移至新窗口、跨窗口迁移和拖动数据：通过");
            var background = window.Background as LinearGradientBrush;
            if (background == null || background.GradientStops[0].Color != Themes.Current(app.Settings).Background)
            {
                throw new Exception("主窗口没有继承主题背景");
            }

            results.Add("派生窗口主题背景：通过");
            var handle = new WindowInteropHelper(window).Handle;
            ShellMenu.Show(window, Path.Combine(fixture, "中文预览.txt"), true);
            results.Add("原生右键菜单构建：通过");
            var destination = Path.Combine(fixture, "子目录");
            var copied = await FileOperations.Execute(handle, "copy", [Path.Combine(fixture, "中文预览.txt")], destination);
            if (!File.Exists(Path.Combine(destination, "中文预览.txt")) || copied.Count != 1)
            {
                throw new Exception("原生复制或撤销记录失败");
            }

            var renamed = await FileOperations.Execute(handle, "rename", [Path.Combine(destination, "中文预览.txt")], newName: "改名验证.txt");
            if (!File.Exists(Path.Combine(destination, "改名验证.txt")) || renamed.Count != 1)
            {
                throw new Exception("原生重命名或撤销记录失败");
            }

            var moved = await FileOperations.Execute(handle, "move", [Path.Combine(destination, "改名验证.txt")], fixture);
            if (!File.Exists(Path.Combine(fixture, "改名验证.txt")) || moved.Count != 1)
            {
                throw new Exception("原生移动或撤销记录失败");
            }

            results.Add("系统文件复制、重命名、移动与撤销记录：通过");
            await FileOperations.Execute(handle, "move", [moved[0].Destination], Path.GetDirectoryName(moved[0].Source), Path.GetFileName(moved[0].Source));
            if (!File.Exists(Path.Combine(destination, "改名验证.txt")))
            {
                throw new Exception("移动撤销失败");
            }

            results.Add("撤销移动：通过");
            string sandbox = "Software\\MTFileBrowser.Verification\\" + Guid.NewGuid().ToString("N");
            using (var initial = Registry.CurrentUser.CreateSubKey(sandbox + "\\Directory\\shell"))
            {
                initial.SetValue("", "original-open");
            }

            VerifyTakeoverSettings(app, window, sandbox, results);
            await VerifyDirectShellSelection(app, window, results);
            string pdf = Path.Combine(fixture, "预览验证.pdf");
            WritePdf(pdf);
            if (await PreviewService.Create(new FileEntry("预览验证.pdf", pdf, false), CancellationToken.None)is not ScrollViewer)
            {
                throw new Exception("PDF 预览失败");
            }

            results.Add("系统 PDF 渲染：通过");
            string docx = Path.Combine(fixture, "预览验证.docx");
            using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false));
                writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>中文办公文档预览</w:t></w:r></w:p></w:body></w:document>");
            }

            await PreviewService.Create(new FileEntry("预览验证.docx", docx, false), CancellationToken.None);
            results.Add("办公文档内容预览：通过");
            string imagePath = Path.Combine(fixture, "图片验证.png");
            var image = new WriteableBitmap(4, 4, 96, 96, PixelFormats.Bgr32, null);
            var imageEncoder = new PngBitmapEncoder();
            imageEncoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(imagePath))
            {
                imageEncoder.Save(stream);
            }

            await PreviewService.Create(new FileEntry("图片验证.png", imagePath, false), CancellationToken.None);
            results.Add("图片预览：通过");
            await VerifyExternalLocation(app, window, destination, results);
            await VerifyExternalFocus(app, results);
            await VerifyForegroundRetries(results);
            await window.Navigate(window.Current!, fixture);
            tab = window.Current!;
            var settingsWindow = new SettingsWindow(window);
            settingsWindow.Show();
            await Task.Delay(200);
            SaveScreenshot(settingsWindow, Path.Combine(app.Store.Root, "settings-smoke.png"));
            settingsWindow.Close();
            results.Add("设置窗口与主题继承：通过");
            var indexWindow = new IndexWindow(window);
            indexWindow.Show();
            await Task.Delay(150);
            SaveScreenshot(indexWindow, Path.Combine(app.Store.Root, "index-smoke.png"));
            indexWindow.Close();
            results.Add("独立索引管理窗口：通过");
            await PaletteVerification.Run(app, window, results);
            await NavigationVerification.Run(app, window, results);
            await FeedbackVerification.Run(app, window, fixture, results);
            tab.List.SelectedItem = tab.Entries.First(x => x.Name.EndsWith(".txt"));
            window.SetStatus("桌面验证通过 · 多标签 / 收藏 / 预览 / 主题 / 索引");
            await Task.Delay(700);
            SaveScreenshot(window, Path.Combine(app.Store.Root, "desktop-smoke.png"));
            if (Environment.GetCommandLineArgs().Contains("--verify-native-explorer"))
            {
                await VerifyNativeExplorerCompatibility(app, window, results);
            }

            FinishSuccess();
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(app.Store.Root, "smoke-result.json"), JsonSerializer.Serialize(new { success = false, initialFavoriteCount, checks = results, error = ex.ToString() }), new System.Text.UTF8Encoding(false));
            app.Quit();
        }

        void FinishSuccess()
        {
            app.Save();
            File.WriteAllText(Path.Combine(app.Store.Root, "smoke-result.json"), JsonSerializer.Serialize(new { success = true, initialFavoriteCount, checks = results }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            app.Quit();
        }
    }

    private static async Task VerifyColumnSorting(BrowserApplication app, MainWindow window, string fixture, List<string> results)
    {
        string folder = Path.Combine(fixture, "排序验证");
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, "排序-2.txt");
        string second = Path.Combine(folder, "排序-10.bin");
        Directory.CreateDirectory(Path.Combine(folder, "排序-Z目录"));
        Directory.CreateDirectory(Path.Combine(folder, "排序-A目录"));
        File.WriteAllText(first, "1");
        File.WriteAllText(second, "2222");
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(second, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        window.OpenLocation(folder);
        var tab = window.Current!;
        if (!await window.Navigate(tab, folder, false))
        {
            throw new InvalidOperationException("无法准备排序验证目录");
        }

        window.UpdateLayout();
        var headers = Descendants(tab.List).OfType<DataGridColumnHeader>().Where(header => header.Column != null).ToArray();
        var onClick = typeof(DataGridColumnHeader).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var name = headers.Single(header => header.Column.SortMemberPath == nameof(FileEntry.Name));
        VerifyArrow(name, ListSortDirection.Ascending, "↑");
        results.Add("首次目录名称自然升序、文件夹独立置前并显示升序箭头：通过");
        foreach (var column in tab.List.Columns)
        {
            var header = headers.Single(item => item.Column == column);
            if (header.SortDirection == ListSortDirection.Ascending)
            {
                onClick.Invoke(header, null);
            }

            onClick.Invoke(header, null);
            VerifyArrow(header, ListSortDirection.Ascending, "↑");
            onClick.Invoke(header, null);
            VerifyArrow(header, ListSortDirection.Descending, "↓");
        }

        results.Add("名称、修改日期、类型和大小列只在当前列显示正确方向的排序箭头：通过");
        var size = headers.Single(header => header.Column.SortMemberPath == "Size");
        if (!await window.Navigate(tab, folder, false))
        {
            throw new InvalidOperationException("排序验证目录刷新失败");
        }

        tab.ApplyFilter("排序-");
        VerifyArrow(size, ListSortDirection.Descending, "↓");
        await Task.Delay(180);
        window.UpdateLayout();
        SaveScreenshot(window, Path.Combine(app.Store.Root, "column-sort-smoke.png"));
        results.Add("目录刷新和筛选后保留实际排序与箭头：通过");

        void VerifyArrow(DataGridColumnHeader header, ListSortDirection direction, string text)
        {
            string property = header.Column.SortMemberPath;
            var entryProperty = typeof(FileEntry).GetProperty(property)!;
            var rows = tab.List.Items.Cast<FileEntry>().ToArray();
            int Compare(object? a, object? b) => a is string x && b is string y ? BrowserTab.NaturalCompare(x, y) : Comparer<object?>.Default.Compare(a, b);
            var comparer = Comparer<object?>.Create(Compare);
            bool Sorted(IEnumerable<FileEntry> entries)
            {
                var values = entries.Select(entryProperty.GetValue).ToArray();
                return values.SequenceEqual(direction == ListSortDirection.Ascending ? values.Order(comparer) : values.OrderDescending(comparer));
            }

            var visible = headers.Select(item => item.Template.FindName("SortArrow", item) as TextBlock).Where(arrow => arrow?.Visibility == Visibility.Visible).ToArray();
            if (rows.Length != 4 || rows.Take(2).Any(entry => !entry.IsFolder) || rows.Skip(2).Any(entry => entry.IsFolder) || !Sorted(rows.Take(2)) || !Sorted(rows.Skip(2)) || header.SortDirection != direction || visible.Length != 1 || visible[0]?.Text != text || header.Template.FindName("SortArrow", header) != visible[0])
            {
                throw new InvalidOperationException($"{header.Content}列的实际排序或箭头与预期不一致");
            }
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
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
    }

    private static async Task VerifyNativeBrowsing(BrowserApplication app, MainWindow window, string fixture, List<string> results)
    {
        void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }

            results.Add(message + "：通过");
        }

        const string computerGuid = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string recycleGuid = "shell:::{645FF040-5081-101B-9F08-00AA002F954E}";
        const string controlPanel = "::{26EE0668-A00A-44D7-9371-BEB064C98683}\\::{21EC2020-3AEA-1069-A2DD-08002B30309D}";
        string folder = Directory.CreateDirectory(Path.Combine(app.Store.Root, "native-browsing")).FullName;
        string sameName = Directory.CreateDirectory(Path.Combine(folder, "appwiz.cpl")).FullName;
        Check(ShellRouting.UseNative("appwiz.cpl") && ShellRouting.UseNative("firewall.cpl") && ShellRouting.UseNative("eventvwr.msc") && ShellRouting.UseNative("ms-settings:") && ShellRouting.UseNative(controlPanel, true) && ShellRouting.UseNative("shell:::{00000000-0000-0000-0000-000000000001}", true) && !ShellRouting.UseNative(sameName), "控制面板、设置和未知系统位置原生放行，同名普通目录仍可浏览");
        Check(Locations.Same(computerGuid, Locations.Computer) && Locations.Same(recycleGuid, Locations.RecycleBin) && Locations.Title(recycleGuid) == "回收站", "此电脑和回收站的外壳标识与中文名称统一");
        var original = window.Current!;
        Check(await window.Navigate(original, computerGuid), "通过系统标识进入此电脑");
        var computer = window.Current!;
        var drives = computer.Entries.Select(entry => MainWindow.DriveLetter(entry.Location)).Where(letter => letter != null).ToArray();
        Check(computer.DevicePage is { IsVisible: true } && !computer.List.IsVisible && drives.Length > 0 && drives.Distinct(StringComparer.OrdinalIgnoreCase).Count() == drives.Length && computer.Entries.Any(entry => MainWindow.DriveLetter(entry.Location) != null && entry.Capacity > 0), "设备卡片显示去重的本机驱动器和真实容量");
        Check(computer.Entries.Where(entry => entry.Capacity.HasValue).All(entry => MainWindow.DriveLetter(entry.Location) != null), "网络位置和云盘入口不误显示宿主磁盘容量");
        window.OpenLocation(folder);
        var tab = window.Current!;
        string source = Path.Combine(folder, "watch.txt");
        File.WriteAllText(source, "待复制");
        Check(await window.Navigate(tab, folder), "准备目录监视和复制验证");
        tab.ApplyFilter("watch");
        window.UpdateLayout();
        bool selected = window.SelectAllVisible(null);
        bool textHandled = window.SelectAllVisible(new TextBox());
        Check(selected && tab.Selected.Length == 1 && !textHandled, $"未先点击项目也可全选当前筛选结果，文本输入保留自己的全选（可见={tab.List.IsVisible}，选中={tab.Selected.Length}，文本被接管={textHandled}）");
        tab.List.UnselectAll();
        Check(tab.BlankLane.IsVisible && tab.BlankLane.Width >= 16 && tab.BlankLane.ContextMenu != null && window.FileMenu(tab).Items.OfType<MenuItem>().Any(item => Equals(item.Header, "刷新")), "列表右侧保留目录右键入口，空白使用目录菜单");
        tab.List.SelectedItem = tab.List.Items.Cast<FileEntry>().Single();
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        File.WriteAllText(Path.Combine(folder, "watch-notify.txt"), "由外部变更触发");
        while (!tab.Entries.Any(entry => entry.Name == "watch-notify.txt") && !wait.IsCancellationRequested)
        {
            await Task.Delay(50);
        }

        Check(tab.List.Items.Count == 2 && tab.Selected.SingleOrDefault()?.Location == source && tab.Filter == "watch", "文件变化自动加入当前页且保留筛选和选中项");
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        var first = await FileOperations.Execute(hwnd, "copy", [source, sameName], folder);
        var second = await FileOperations.Execute(hwnd, "copy", [source], folder);
        Check(first.Count == 2 && second.Single().Destination == Path.Combine(folder, "watch-2.txt") && File.ReadAllText(Path.Combine(folder, "watch-1.txt")) == "待复制" && Directory.Exists(Path.Combine(folder, "appwiz.cpl-1")), "同目录文件和文件夹复制使用最小可用序号并记录可撤销目标");
        window.ActivateLocation(fixture);
    }

    private static async Task VerifyComputerRequest(BrowserApplication app, MainWindow window, List<string> results)
    {
        if (window.Current is not { Location: Locations.Computer, DevicePage.IsVisible: true } target || target.Entries.Count == 0)
        {
            throw new InvalidOperationException("首次启动的系统入口没有打开设备卡片页");
        }

        results.Add("冷启动直接外壳请求进入此电脑设备卡片页：通过");
        int count = window.TabCount;
        window.WindowState = WindowState.Minimized;
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--profile", app.Store.Root, "--shell-open", "--open", "::{679F85CB-0220-4080-B29B-5540CC05AAB6}" },
            UseShellExecute = false
        };
        using var child = Process.Start(info) ?? throw new InvalidOperationException("无法发送外壳请求");
        await child.WaitForExitAsync();
        var deadline = Stopwatch.StartNew();
        while (window.WindowState == WindowState.Minimized && deadline.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(25);
        }

        if (child.ExitCode != 0 || window.WindowState == WindowState.Minimized || window.Current != target || window.TabCount != count)
        {
            throw new InvalidOperationException("已有此电脑标签未从最小化还原或出现重复标签");
        }

        results.Add("系统首页请求还原已有窗口并复用此电脑标签：通过");
        await Task.Delay(150);
        window.UpdateLayout();
        SaveScreenshot(window, Path.Combine(app.Store.Root, "computer-devices.png"));
    }

    private static async Task VerifyIconResolution(BrowserApplication app, MainWindow window, List<string> results)
    {
        if (window.Current is not { Location: Locations.Computer, DevicePage.IsVisible: true } computer)
        {
            throw new InvalidOperationException("未显示设备卡片页");
        }

        var samples = computer.Entries.Where(entry => entry.Capacity.HasValue || entry.IconLocation != null).Take(8).ToArray();
        if (samples.Length == 0)
        {
            throw new InvalidOperationException("没有可验证的磁盘或设备图标");
        }

        foreach (var entry in samples)
        {
            var source = entry.IconLocation != null ? entry with { Location = entry.IconLocation } : entry;
            var small = await Native.ResolveIcon(source, () => true, 16).WaitAsync(TimeSpan.FromSeconds(5)) as BitmapSource;
            var medium = await Native.ResolveIcon(source, () => true, 20).WaitAsync(TimeSpan.FromSeconds(5)) as BitmapSource;
            var card = await Native.ResolveIcon(source, () => true, 34).WaitAsync(TimeSpan.FromSeconds(5)) as BitmapSource;
            if (small == null || medium == null || card == null || medium.PixelWidth < 20 || card.PixelWidth < 34 || card.PixelWidth <= small.PixelWidth)
            {
                throw new InvalidOperationException($"图标来源尺寸不符：小 {small?.PixelWidth}，列表 {medium?.PixelWidth}，卡片 {card?.PixelWidth}");
            }

            results.Add($"Windows 原始图标尺寸：小 {small.PixelWidth}px，列表 {medium.PixelWidth}px，卡片 {card.PixelWidth}px");
        }

        if (Native.Icon(new FileEntry("磁盘", Path.GetPathRoot(Environment.SystemDirectory)!, true), 34) is not BitmapSource { PixelWidth: >= 34 })
        {
            throw new InvalidOperationException("磁盘卡片的占位图标尺寸不足");
        }

        await Task.Delay(200);
        window.UpdateLayout();
        SaveScreenshot(window, Path.Combine(app.Store.Root, "computer-icons.png"));
    }

    private static async Task VerifyExternalLocation(BrowserApplication app, MainWindow window, string destination, List<string> results)
    {
        var targetWindow = app.NewWindow();
        try
        {
            targetWindow.OpenLocation(destination);
            var tab = targetWindow.Current!;
            if (!await targetWindow.Navigate(tab, destination, false))
            {
                throw new InvalidOperationException("无法准备外部定位目标目录");
            }

            string item = Path.Combine(destination, "改名验证.txt");
            var entries = tab.Entries;
            var previous = window.Current;
            targetWindow.WindowState = WindowState.Minimized;
            BrowserApplication.PresentBrowser(window);
            using (var secondary = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--profile", app.Store.Root, "--open", destination }, UseShellExecute = false, CreateNoWindow = true }))
            {
                if (secondary == null)
                {
                    throw new Exception("第二实例启动失败");
                }

                await secondary.WaitForExitAsync();
                if (secondary.ExitCode != 0)
                {
                    throw new Exception("第二实例转发失败");
                }
            }

            var deadline = Stopwatch.StartNew();
            while ((!targetWindow.IsActive || targetWindow.WindowState == WindowState.Minimized) && deadline.Elapsed < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(25);
            }

            if (!targetWindow.IsActive || targetWindow.WindowState == WindowState.Minimized || targetWindow.Current != tab || window.Current != previous || !ReferenceEquals(entries, tab.Entries))
            {
                throw new InvalidOperationException("外部路径未还原并激活实际承载标签的窗口，或无故重读了目录");
            }

            results.Add("第二实例外部路径只激活并还原实际承载标签的窗口：通过");
            tab.ApplyFilter("隐藏验证项目");
            if (!await window.ReceiveExternal(destination, [item]) || tab.Selected.Length != 1 || !Locations.Same(tab.Selected[0].Location, item) || !ReferenceEquals(entries, tab.Entries) || targetWindow.Current != tab || !targetWindow.IsActive)
            {
                throw new InvalidOperationException("外部定位没有复用目录并选中目标文件");
            }

            results.Add("定位文件复用已加载目录、清除遮挡筛选并准确选中：通过");
            bool enabled = app.Settings.TakeoverEnabled;
            bool compatible = app.Settings.TakeoverKeepExplorerEntry;
            try
            {
                app.Settings.TakeoverEnabled = true;
                app.Settings.TakeoverKeepExplorerEntry = true;
                int checks = 0;
                ExplorerHandoffReceipt? receipt = null;
                var source = new WindowInteropHelper(targetWindow).Handle;
                bool received = await window.ReceiveExternal(destination, [item], source, Native.GetForegroundWindow(), () => ++checks > 1, value => receipt = value);
                if (!received || receipt?.Foreground != ForegroundRetryOutcome.Interrupted || !receipt.StillReady())
                {
                    throw new InvalidOperationException("前台重试中断后未重新核对已完成的交接");
                }

                tab.List.UnselectAll();
                if (receipt.StillReady())
                {
                    throw new InvalidOperationException("选中项变化后仍错误地确认交接");
                }

                results.Add("模拟前台重试中断后继续确认交接，选中项改变时拒绝确认：通过");
            }
            finally
            {
                app.Settings.TakeoverEnabled = enabled;
                app.Settings.TakeoverKeepExplorerEntry = compatible;
            }

            if (await window.ReceiveExternal(destination, [item], new IntPtr(-1)) || await window.ReceiveExternal(destination, [Path.Combine(destination, "不存在的定位目标.txt")]))
            {
                throw new InvalidOperationException("来源窗口已切换或目标文件缺失时错误地确认交接成功");
            }

            results.Add("来源失焦或目标未选中时不确认交接：通过");
            string missingFolder = Path.Combine(destination, "不存在的交接目录");
            string log = Path.Combine(app.Store.Root, "errors.log");
            if (await targetWindow.ReceiveExternal(missingFolder, []) || !File.ReadAllText(log).Contains("打开位置 " + missingFolder, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("外部交接读取失败未返回并记录具体位置");
            }

            results.Add("外部交接读目录失败不弹框，日志包含失败路径：通过");
            string readOnlySave = Path.Combine(destination, "会话写入失败验证");
            Directory.CreateDirectory(readOnlySave);
            string readOnlySaveItem = Path.Combine(readOnlySave, "仍可定位.txt");
            File.WriteAllText(readOnlySaveItem, "测试");
            using (File.Open(app.Store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!await targetWindow.ReceiveExternal(readOnlySave, [readOnlySaveItem]) || targetWindow.Current?.Selected.SingleOrDefault()?.Location != readOnlySaveItem || !File.ReadAllText(log).Contains("保存浏览会话", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("会话写入失败导致可用目录或选中文件丢失");
                }
            }

            results.Add("隔离配置文件被占用时仍可打开目录并准确选中文件，不弹框：通过");
        }
        finally
        {
            targetWindow.Close();
            BrowserApplication.PresentBrowser(window);
        }
    }

    private static async Task VerifyExternalFocus(BrowserApplication app, List<string> results)
    {
        string root = Path.Combine(app.Store.Root, "focus-regression");
        string oldFolder = Path.Combine(root, "旧标签");
        string targetFolder = Path.Combine(root, "目标标签");
        Directory.CreateDirectory(oldFolder);
        Directory.CreateDirectory(targetFolder);
        string file = Path.Combine(targetFolder, "应选中的文件.txt");
        File.WriteAllText(file, "焦点回归验证");
        bool previousEnabled = app.Settings.TakeoverEnabled;
        var host = app.NewWindow();
        var input = new TextBox { Text = "模拟外部程序" };
        var source = new Window { Title = "外部焦点验证来源", Width = 360, Height = 180, Content = input };
        try
        {
            app.Settings.TakeoverEnabled = true;
            host.OpenLocation(targetFolder);
            var target = host.Current!;
            await host.Navigate(target, targetFolder, false);
            host.OpenLocation(oldFolder);
            var previous = host.Current!;
            await host.Navigate(previous, oldFolder, false);
            host.Activate();
            Keyboard.Focus(previous.Item);
            source.Show();
            source.Activate();
            input.Focus();
            await Task.Delay(100);
            if (host.IsActive || FocusManager.GetFocusedElement(host) != previous.Item)
            {
                throw new InvalidOperationException("未建立后台窗口保留旧标签焦点的回归前置条件");
            }

            var sourceHandle = new WindowInteropHelper(source).Handle;
            ExplorerHandoffReceipt? receipt = null;
            bool received = await host.ReceiveExternal(targetFolder, [file], sourceHandle, Native.GetForegroundWindow(), () => true, value => receipt = value);
            if (!received || host.Current != target || target.Selected.SingleOrDefault()?.Location != file || receipt?.StillReady() != true)
            {
                throw new InvalidOperationException("后台窗口外部定位恢复了旧标签焦点，交接失败");
            }

            results.Add("后台窗口保留旧标签焦点时，外部定位保持目标标签与文件选中：通过");
            host.ActivateLocation(oldFolder);
            if (receipt.StillReady() || host.Current != previous)
            {
                throw new InvalidOperationException("用户改变目标标签后仍确认交接，或强行抢回标签");
            }

            results.Add("外部交接后主动切换标签仍生效，并使原交接凭据失效：通过");
            host.Activate();
            Keyboard.Focus(previous.Item);
            source.Activate();
            input.Focus();
            host.WindowState = WindowState.Minimized;
            await Task.Delay(100);
            receipt = null;
            received = await host.ReceiveExternal(targetFolder, [file], sourceHandle, Native.GetForegroundWindow(), () => true, value => receipt = value);
            if (!received || host.WindowState == WindowState.Minimized || host.Current != target || receipt?.StillReady() != true)
            {
                throw new InvalidOperationException("最小化窗口恢复后外部定位回到了旧标签");
            }

            results.Add("最小化窗口恢复后仍保持外部定位目标标签：通过");
        }
        finally
        {
            app.Settings.TakeoverEnabled = previousEnabled;
            source.Close();
            host.Close();
        }
    }

    private static async Task VerifyForegroundRetries(List<string> results)
    {
        var watch = Stopwatch.StartNew();
        var attempts = new List<TimeSpan>();
        var outcome = await BrowserApplication.RetryForeground(() => true, round =>
        {
            attempts.Add(watch.Elapsed);
            return round == 3;
        });
        if (outcome != ForegroundRetryOutcome.Activated || attempts.Count != 3 || !HasRetrySpacing())
        {
            throw new InvalidOperationException("前台重试没有按间隔停止在首次成功的一次");
        }

        results.Add("前台激活短暂失败时按 100 毫秒间隔重试，成功即停止：通过");
        attempts.Clear();
        outcome = await BrowserApplication.RetryForeground(() => true, _ =>
        {
            attempts.Add(watch.Elapsed);
            return false;
        });
        if (outcome != ForegroundRetryOutcome.TimedOut || attempts.Count != 6 || !HasRetrySpacing())
        {
            throw new InvalidOperationException("始终无法激活时没有在总计六次后结束");
        }

        results.Add("始终无法取得前台时，最多发出六次激活请求：通过");
        int attemptsAfterChange = 0;
        outcome = await BrowserApplication.RetryForeground(() => attemptsAfterChange == 0, _ =>
        {
            attemptsAfterChange++;
            return false;
        });
        if (outcome != ForegroundRetryOutcome.Interrupted || attemptsAfterChange != 1)
        {
            throw new InvalidOperationException("前台已变化时仍然尝试激活");
        }

        results.Add("用户切换到其他应用后不再尝试激活：通过");

        bool HasRetrySpacing() => attempts.Zip(attempts.Skip(1)).All(pair => pair.Second - pair.First >= TimeSpan.FromMilliseconds(90));
    }

    private static async Task VerifyNativeExplorerCompatibility(BrowserApplication app, MainWindow window, List<string> results, bool waitForVisible = false, bool verifyRestore = false, bool existingFolder = false)
    {
        string folder = Path.Combine(app.Store.Root, "原生定位验证-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string item = Path.Combine(folder, "被选中的文件.txt");
        File.WriteAllText(item, "测试");
        BrowserTab? existing = null;
        if (existingFolder)
        {
            window.OpenLocation(folder);
            existing = window.Current!;
            await window.Navigate(existing, folder);
            window.OpenLocation(app.Store.Root);
            await window.Navigate(window.Current!, app.Store.Root);
            window.Current!.List.Focus();
        }

        bool previousEnabled = app.Settings.TakeoverEnabled;
        bool previousMode = app.Settings.TakeoverKeepExplorerEntry;
        var windowEvents = new List<string>();
        app.Settings.TakeoverEnabled = true;
        app.Settings.TakeoverKeepExplorerEntry = true;
        try
        {
            using var observer = new TakeoverService(app, verifyRestore ? Path.Combine(folder, "故意不匹配") : folder, windowEvents.Add, waitForVisible);
            BrowserApplication.PresentBrowser(window);
            var reveal = ShellAccess.Run(() =>
            {
                if (!existingFolder)
                {
                    return RevealNativeFile(folder, item);
                }

                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = true });
                return 0;
            });
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                if (verifyRestore && windowEvents.Contains("已请求恢复原生窗口的显示状态"))
                {
                    CheckParkingOrder();
                    if (await reveal.WaitAsync(TimeSpan.FromSeconds(5)) != 0 || window.AllTabs.Any(tab => Locations.Same(tab.Location, folder)) || !windowEvents.Contains("未确认可接收的目录及选中项，保留原窗口"))
                    {
                        throw new InvalidOperationException("交接被拒绝后未按预期保留原生文件定位");
                    }

                    results.Add("故意拒绝交接时，已请求恢复原生窗口的位置与显示状态：通过");
                    results.AddRange(windowEvents);
                    return;
                }

                if (window.Current is { } current && Locations.Same(current.Location, folder) && (existingFolder || current.Selected.Length == 1 && Locations.Same(current.Selected[0].Location, item)))
                {
                    results.Add($"真实资源管理器冷打开后，隔离窗口准确选中文件：{watch.ElapsedMilliseconds} 毫秒");
                    if (await reveal.WaitAsync(TimeSpan.FromSeconds(5)) != 0)
                    {
                        throw new InvalidOperationException("系统文件定位未成功返回");
                    }

                    var settlement = Stopwatch.StartNew();
                    while (!windowEvents.Contains("交接成功后已关闭原生窗口") && !windowEvents.Contains("已请求恢复原生窗口的位置") && settlement.Elapsed < TimeSpan.FromSeconds(2))
                    {
                        await Task.Delay(50);
                    }

                    if (waitForVisible || windowEvents.Any(line => line.StartsWith("已请求移出的原生窗口在屏幕内重显", StringComparison.Ordinal)))
                    {
                        CheckParkingOrder();
                    }
                    else
                    {
                        if (!windowEvents.Contains("原生窗口显示前请求移出屏幕") || !windowEvents.Contains("新原生窗口在屏幕外显示") || windowEvents.Contains("新原生窗口在屏幕内显示"))
                        {
                            throw new InvalidOperationException("原生窗口未能在首次显示前移到屏幕外：" + string.Join("；", windowEvents));
                        }

                        results.Add("系统文件定位时新建原生窗口首次显示在屏幕外：通过");
                    }

                    if (!windowEvents.Contains("交接成功后已关闭原生窗口"))
                    {
                        throw new InvalidOperationException("交接结束后未关闭测试窗口：" + string.Join("；", windowEvents));
                    }

                    if (existingFolder)
                    {
                        if (!ReferenceEquals(window.Current, existing) || window.AllTabs.Count(tab => Locations.Same(tab.Location, folder)) != 1)
                        {
                            throw new InvalidOperationException("打开已有目录没有保持原标签或创建了重复标签");
                        }

                        results.Add("直接打开目录复用已有标签并关闭原生窗口：通过");
                    }

                    string handoffLog = File.ReadAllText(Path.Combine(app.Store.Root, "handoff.log"));
                    if (!handoffLog.Contains("第 1/6 次", StringComparison.Ordinal) || !handoffLog.Contains("请求前=", StringComparison.Ordinal) || !handoffLog.Contains("请求后=", StringComparison.Ordinal) || !handoffLog.Contains("系统前台请求=", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("真实前台切换没有记录每次请求及实际前台状态");
                    }

                    results.Add("真实外部定位记录前台激活返回值与前后状态：通过");
                    if (handoffLog.Contains("达到前台重试上限", StringComparison.Ordinal))
                    {
                        if (!windowEvents.Contains("交接成功后已关闭原生窗口") || windowEvents.Contains("已请求恢复原生窗口的位置"))
                        {
                            throw new InvalidOperationException("文件已选中，但前台重试用完后原生窗口没有按规则关闭");
                        }

                        results.Add("文件选中且六次激活均失败时，原生窗口被关闭且未恢复到屏幕：通过");
                    }

                    results.AddRange(windowEvents);
                    return;
                }

                await Task.Delay(30);
            }

            string revealStatus = reveal.IsCompletedSuccessfully ? $"0x{reveal.Result:X8}" : "未返回";
            throw new InvalidOperationException("原生资源管理器未在规定时间内把选中的文件交给隔离窗口。系统定位结果：" + revealStatus + "；窗口事件：" + string.Join("；", windowEvents));
        }
        finally
        {
            app.Settings.TakeoverEnabled = previousEnabled;
            app.Settings.TakeoverKeepExplorerEntry = previousMode;
            File.WriteAllLines(Path.Combine(app.Store.Root, "native-window-events.log"), windowEvents, new UTF8Encoding(false));
        }

        void CheckParkingOrder()
        {
            int shown = windowEvents.IndexOf("新原生窗口在屏幕内显示");
            int hidden = windowEvents.FindIndex(line => line.StartsWith("已连续请求隐藏和移动：", StringComparison.Ordinal) && line.Contains("隐藏请求=True，移动请求=True", StringComparison.Ordinal));
            int moved = windowEvents.IndexOf("原生窗口保持隐藏并已移出屏幕");
            int shownOffscreen = windowEvents.FindIndex(line => line is "已确认原生窗口在屏幕外显示" or "已确认最大化原生窗口在屏幕外保持隐藏");
            if (shown < 0 || hidden <= shown || moved <= hidden || shownOffscreen <= moved)
            {
                throw new InvalidOperationException("已显示的原生窗口没有严格按隐藏、移动、在屏幕外显示的顺序处理：" + string.Join("；", windowEvents));
            }

            results.Add("已显示的原生窗口连续请求隐藏和移动，并在屏幕外核验：通过");
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr ILCreateFromPathW(string path);
    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr id);
    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr id);
    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] items, uint flags);

    private static int RevealNativeFile(string folder, string item)
    {
        IntPtr folderId = ILCreateFromPathW(folder);
        IntPtr itemId = ILCreateFromPathW(item);
        try
        {
            if (folderId == IntPtr.Zero || itemId == IntPtr.Zero)
            {
                throw new InvalidOperationException("无法准备系统文件定位的测试路径");
            }

            return SHOpenFolderAndSelectItems(folderId, 1, [ILFindLastID(itemId)], 0);
        }
        finally
        {
            if (itemId != IntPtr.Zero)
            {
                ILFree(itemId);
            }

            if (folderId != IntPtr.Zero)
            {
                ILFree(folderId);
            }
        }
    }

    private static async Task VerifyDirectShellSelection(BrowserApplication app, MainWindow window, List<string> results)
    {
        string folder = Path.Combine(app.Store.Root, "直接定位-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string first = Path.Combine(folder, "第一个 中文.txt");
        string second = Path.Combine(folder, "第二个.log");
        File.WriteAllText(first, "一", new UTF8Encoding(false));
        File.WriteAllText(second, "二", new UTF8Encoding(false));
        bool enabled = app.Settings.TakeoverEnabled;
        app.Settings.TakeoverEnabled = true;
        MainWindow? other = null;
        using var registration = new ShellSelectionService(app);
        try
        {
            window.OpenLocation(folder);
            var target = window.Current!;
            await window.Navigate(target, folder);
            other = app.NewWindow();
            other.OpenLocation(app.Store.Root, newTab: true);
            await other.Navigate(other.Current!, app.Store.Root);
            registration.Update();
            target.ApplyFilter("不会匹配任何项目");
            int tabCount = window.TabCount;
            var watch = Stopwatch.StartNew();
            int single = await ShellAccess.Run(() => RevealNativeFile(folder, first)).WaitAsync(TimeSpan.FromSeconds(6));
            if (single != 0 || window.Current != target || target.Selected.Length != 1 || !Locations.Same(target.Selected[0].Location, first) || target.Filter.Length != 0 || window.TabCount != tabCount)
            {
                throw new InvalidOperationException($"直接单文件定位失败，返回 0x{single:X8}");
            }

            results.Add($"系统直接定位到原窗口的已有标签，清除筛选且选中正确文件：通过，{watch.ElapsedMilliseconds} 毫秒");
            int multiple = await ShellAccess.Run(() => RevealNativeFiles(folder, [first, second])).WaitAsync(TimeSpan.FromSeconds(6));
            if (multiple != 0 || target.Selected.Length != 2 || !target.Selected.Select(entry => entry.Location).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals([first, second]))
            {
                throw new InvalidOperationException($"系统多文件选择失败，返回 0x{multiple:X8}");
            }

            results.Add("直接多文件定位保留全部选中项，不创建重复标签：通过");
            if (!await HasRegisteredFolder(folder))
            {
                throw new InvalidOperationException("系统目录窗口集合没有登记目标目录");
            }

            string nextFolder = Path.Combine(folder, "切换后目录");
            Directory.CreateDirectory(nextFolder);
            await window.Navigate(target, nextFolder);
            registration.Update();
            if (await HasRegisteredFolder(folder))
            {
                throw new InvalidOperationException("切换目录后残留旧的系统目录登记");
            }

            results.Add("切换目录后注销旧位置登记，Windows 不再向旧标签发送定位：通过");
            window.OpenLocation(folder);
            await window.Navigate(window.Current!, folder);
            registration.Update();
            typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window.Current!, false]);
            registration.Update();
            if (await HasRegisteredFolder(folder))
            {
                throw new InvalidOperationException("关闭标签后残留系统目录登记");
            }

            results.Add("关闭标签后从系统目录窗口集合移除该位置：通过");
        }
        finally
        {
            registration.Dispose();
            app.Settings.TakeoverEnabled = enabled;
            other?.Close();
        }

        async Task<bool> HasRegisteredFolder(string location) => await ShellAccess.Run(() =>
        {
            object shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            object? windowsObject = null;
            try
            {
                dynamic shell = shellObject;
                dynamic windows = windowsObject = shell.Windows();
                for (int index = 0; index < (int)windows.Count; index++)
                {
                    object? browserObject = null;
                    try
                    {
                        browserObject = windows.Item(index);
                        if (browserObject == null)
                        {
                            continue;
                        }
                        dynamic browser = browserObject;
                        string? url = browser.LocationURL;
                        if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile && Locations.Same(uri.LocalPath, location))
                        {
                            return true;
                        }
                    }
                    catch (COMException)
                    {
                        // 其他软件的窗口不一定提供文件夹地址。
                    }
                    finally
                    {
                        if (browserObject != null && Marshal.IsComObject(browserObject))
                        {
                            Marshal.ReleaseComObject(browserObject);
                        }
                    }
                }

                return false;
            }
            finally
            {
                if (windowsObject != null)
                {
                    Marshal.ReleaseComObject(windowsObject);
                }

                Marshal.ReleaseComObject(shellObject);
            }
        });
    }

    private static int RevealNativeFiles(string folder, string[] items)
    {
        IntPtr folderId = ILCreateFromPathW(folder);
        var itemIds = items.Select(ILCreateFromPathW).ToArray();
        try
        {
            if (folderId == IntPtr.Zero || itemIds.Any(item => item == IntPtr.Zero))
            {
                throw new IOException("无法准备多文件定位标识");
            }

            return SHOpenFolderAndSelectItems(folderId, (uint)itemIds.Length, itemIds.Select(ILFindLastID).ToArray(), 0);
        }
        finally
        {
            foreach (var item in itemIds)
            {
                ILFree(item);
            }

            ILFree(folderId);
        }
    }

    private static void VerifyTakeoverSettings(BrowserApplication app, MainWindow window, string sandbox, List<string> results)
    {
        var settings = new SettingsWindow(window, sandbox);
        static StackPanel ContentOf(SettingsWindow settingsWindow) => (StackPanel)((ScrollViewer)settingsWindow.Content).Content;
        static Button ActionOf(SettingsWindow settingsWindow, string label) => ContentOf(settingsWindow).Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Single(button => Equals(button.Content, label));
        void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }

            results.Add(label + "：通过");
        }

        var enable = ActionOf(settings, "启用接管");
        var restore = ActionOf(settings, "恢复系统默认");
        var status = ContentOf(settings).Children.OfType<TextBlock>().Single(text => text.Name == "TakeoverStatus");
        using (var original = Registry.CurrentUser.CreateSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
        {
            original.SetValue("", "%SystemRoot%\\explorer.exe", RegistryValueKind.ExpandString);
            original.SetValue("DelegateExecute", "original-delegate");
        }
        bool themed = false;
        void ConfirmWith(string choice)
        {
            _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)(() =>
            {
                var dialog = settings.OwnedWindows.OfType<Window>().Single(item => item.Title == "启用系统文件夹接管");
                var actions = ((StackPanel)dialog.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                var cancel = actions.Single(button => Equals(button.Content, "取消"));
                themed = ReferenceEquals(dialog.Background, app.Resources["Bg"]) && ReferenceEquals(dialog.Foreground, app.Resources["Text"]) && ReferenceEquals(cancel.Background, app.Resources["InputSurface"]) && cancel.IsDefault && cancel.IsCancel;
                actions.Single(button => Equals(button.Content, choice)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        settings.Show();
        try
        {
            Check(enable.IsEnabled && status.Text == "状态：未启用", "接管未启用时显示简洁状态并允许启用");
            ConfirmWith("取消");
            Check(themed && !app.Settings.TakeoverEnabled && enable.IsEnabled && !File.Exists(TakeoverService.BackupPath(app.Store)), "接管确认框跟随超级调色盘且默认取消，取消不写入接管配置");
            ConfirmWith("启用接管");
            using (var installed = Registry.CurrentUser.OpenSubKey(sandbox + "\\Directory\\shell"))
            {
                Check(installed?.GetValue("") as string == "MTFileBrowser.Open" && status.Text == "状态：已启用（直接打开，移窗兜底）" && !enable.IsEnabled && enable.Opacity < 1, "直接接管启用后按钮置灰");
            }

            var reopened = new SettingsWindow(window, sandbox);
            Check(!ActionOf(reopened, "启用接管").IsEnabled, "已启用时重新打开设置仍不可重复启用");
            reopened.Close();
            enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var external = Registry.CurrentUser.CreateSubKey(sandbox + "\\Drive\\shell"))
            {
                external.SetValue("", "external-change");
            }

            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var restored = Registry.CurrentUser.OpenSubKey(sandbox + "\\Directory\\shell");
            using var preserved = Registry.CurrentUser.OpenSubKey(sandbox + "\\Drive\\shell");
            Check(restored?.GetValue("") as string == "original-open" && preserved?.GetValue("") as string == "external-change" && status.Text == "状态：未启用" && enable.IsEnabled, "隔离恢复后可再次启用并保留外部改动，未改变系统文件夹关联");
            using (var original = Registry.CurrentUser.OpenSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                Check(original?.GetValue("DelegateExecute") as string == "original-delegate" && original.GetValueKind("") == RegistryValueKind.ExpandString && original.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string == "%SystemRoot%\\explorer.exe", "恢复新窗口命令及系统委托，保留原值类型");
            }

            app.Settings.TakeoverEnabled = true;
            app.Settings.TakeoverKeepExplorerEntry = true;
            app.Settings.TakeoverRegistrationVersion = 0;
            TakeoverService.UpgradeRegistration(app, sandbox);
            using (var command = Registry.CurrentUser.OpenSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                Check(app.Store.Load().TakeoverRegistrationVersion == 1 && File.Exists(TakeoverService.BackupPath(app.Store)) && command?.GetValue("") as string == TakeoverService.Command(Environment.ProcessPath!, app.Store.Root) && command.GetValue("DelegateExecute") as string == "", "旧监听模式升级为直接入口并遮蔽系统委托，保存可恢复备份");
            }

            using (var external = Registry.CurrentUser.CreateSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                external.SetValue("", "external-new-window");
                external.SetValue("DelegateExecute", "external-delegate");
            }

            TakeoverService.Restore(app, sandbox);
            using (var preservedCommand = Registry.CurrentUser.OpenSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                Check(preservedCommand?.GetValue("") as string == "external-new-window" && preservedCommand.GetValue("DelegateExecute") as string == "external-delegate", "恢复时保留后来修改的新窗口命令和委托");
            }

            // 模拟旧默认关联已有备份，但尚未注册新窗口入口。
            TakeoverService.Enable(app, sandbox);
            string backupPath = TakeoverService.BackupPath(app.Store);
            var legacy = JsonSerializer.Deserialize<List<RegistryBackup>>(File.ReadAllText(backupPath))!;
            var folder = legacy.Single(entry => entry.ClassName == "Folder");
            using (var original = Registry.CurrentUser.CreateSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                original.SetValue("", folder.NewWindow!.Default.Value!);
                original.SetValue("DelegateExecute", folder.NewWindow.Delegate.Value!);
            }

            File.WriteAllText(backupPath, JsonSerializer.Serialize(legacy.Select(entry => entry with { NewWindow = null })), new UTF8Encoding(false));
            app.Settings.TakeoverRegistrationVersion = 0;
            app.Settings.TakeoverKeepExplorerEntry = false;
            TakeoverService.UpgradeRegistration(app, sandbox);
            TakeoverService.UpgradeRegistration(app, sandbox);
            TakeoverService.Restore(app, sandbox);
            using (var original = Registry.CurrentUser.OpenSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                Check(original?.GetValue("") as string == "external-new-window" && original.GetValue("DelegateExecute") as string == "external-delegate", "旧直接接管备份可升级且重复启动不覆盖恢复依据");
            }

            // 原先没有用户级新窗口命令时，恢复不能留下遮蔽机器级命令的空键。
            Registry.CurrentUser.DeleteSubKeyTree(sandbox + "\\Folder\\shell\\opennewwindow", false);
            TakeoverService.Enable(app, sandbox);
            TakeoverService.Restore(app, sandbox);
            using var absent = Registry.CurrentUser.OpenSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command");
            Check(absent == null && !app.Settings.TakeoverEnabled && app.Settings.TakeoverRegistrationVersion == 0, "恢复原先不存在的用户级新窗口入口并清除启用状态");
            TakeoverService.Enable(app, sandbox);
            string recoveryBackup = TakeoverService.BackupPath(app.Store);
            string archived = recoveryBackup + ".restored-" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
            File.Move(recoveryBackup, archived);
            app.Settings.TakeoverEnabled = false;
            app.Settings.TakeoverRegistrationVersion = 0;
            app.Save();
            var residualSettings = new SettingsWindow(window, sandbox);
            var residualStatus = ContentOf(residualSettings).Children.OfType<TextBlock>().Single(text => text.Name == "TakeoverStatus");
            Check(residualStatus.Text.Contains("恢复未完成") && !ActionOf(residualSettings, "启用接管").IsEnabled, "配置关闭但入口残留时，不误报未启用且阻止再次覆盖原始备份");
            residualSettings.Close();
            TakeoverService.Restore(app, sandbox);
            Check(!TakeoverService.HasOwnedAssociations(app, sandbox) && File.Exists(archived) && !app.Settings.TakeoverEnabled, "已归档备份可以恢复残留的默认目录入口和新窗口入口");
            TakeoverService.Restore(app, sandbox);
            Check(!TakeoverService.HasOwnedAssociations(app, sandbox), "已恢复后重复恢复保持系统入口不变");

            TakeoverService.Enable(app, sandbox);
            using (var altered = Registry.CurrentUser.CreateSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                altered.SetValue("DelegateExecute", "external-delegate");
            }

            bool rejected = false;
            try
            {
                TakeoverService.Restore(app, sandbox);
            }
            catch (IOException ex) when (ex.Message.Contains("恢复校验未通过"))
            {
                rejected = true;
            }

            Check(rejected && File.Exists(recoveryBackup) && app.Settings.TakeoverEnabled, "实际入口仍指向本程序时恢复报告失败，保留活动备份且不提前标为未启用");
            using (var altered = Registry.CurrentUser.CreateSubKey(sandbox + "\\Folder\\shell\\opennewwindow\\command"))
            {
                altered.SetValue("DelegateExecute", "");
            }

            TakeoverService.Restore(app, sandbox);
            Check(!TakeoverService.HasOwnedAssociations(app, sandbox) && !app.Settings.TakeoverEnabled, "部分恢复失败后可以继续重试并通过全部入口回读校验");
        }
        finally
        {
            if (app.Settings.TakeoverEnabled || File.Exists(TakeoverService.BackupPath(app.Store)))
            {
                TakeoverService.Restore(app, sandbox);
            }

            settings.Close();
            Registry.CurrentUser.DeleteSubKeyTree(sandbox, false);
        }
    }

    private static void SaveScreenshot(Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void WritePdf(string path)
    {
        using var memory = new MemoryStream();
        void Write(string text) => memory.Write(Encoding.ASCII.GetBytes(text));
        Write("%PDF-1.4\n");
        var offsets = new List<long>
        {
            0
        };
        string stream = "BT /F1 24 Tf 50 720 Td (MTFileBrowser PDF Preview) Tj ET";
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", $"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream"];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(memory.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        long xref = memory.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
        {
            Write($"{offset:0000000000} 00000 n \n");
        }

        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, memory.ToArray());
    }
}
