using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;

internal static class OperationQueueVerification
{
    internal static async Task Run(MainWindow window, string fixture, List<string> results)
    {
        var queues = new ShellWorkQueues();
        void Check(bool condition, string name)
        {
            if (!condition)
            {
                throw new InvalidOperationException(name);
            }
            results.Add(name + "：通过");
        }

        int Workers()
        {
            using var process = Process.GetCurrentProcess();
            return process.Threads.Count;
        }

        int idle = Workers();
        using var started = new CountdownEvent(ShellWorkQueues.ParallelLimit);
        using var release = new ManualResetEventSlim();
        var saturation = Enumerable.Range(0, ShellWorkQueues.ParallelLimit + 1).Select(i => queues.Submit(ShellQueue.Location, () =>
        {
            if (i < ShellWorkQueues.ParallelLimit)
            {
                started.Signal();
                release.Wait(TimeSpan.FromSeconds(30));
            }
            return Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
        })).ToArray();
        try
        {
            Check(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(15))), "系统位置队列可以按需启动 255 笔");
            Check(!saturation[^1].IsCompleted, $"第 256 笔等待（测试进程线程数从 {idle} 增至 {Workers()}）");
        }
        finally
        {
            release.Set();
        }
        Check((await Task.WhenAll(saturation).WaitAsync(TimeSpan.FromSeconds(15))).All(value => value), "释放名额后继续执行，所有任务使用 STA 线程");

        string path = Path.Combine(fixture, "待删除");
        var deletion = FileOperations.Claims("delete", [path], null, null);
        var sibling = FileOperations.Claims("folder", [], fixture, "保留");
        var childCopy = FileOperations.Claims("copy", [Path.Combine(path, "文件.txt")], fixture, null);
        var sameTarget = FileOperations.Claims("copy", [Path.Combine(fixture, "其他", "文件.txt")], fixture, null);
        Check(!deletion.Conflicts(sibling) && deletion.Conflicts(childCopy) && childCopy.Conflicts(sameTarget), "路径冲突涵盖父子目录与同名目标，相邻目录独立");

        using var firstStarted = new ManualResetEventSlim();
        using var firstRelease = new ManualResetEventSlim();
        var held = ShellAccess.Queues.Submit(ShellQueue.Delete, () =>
        {
            firstStarted.Set();
            return firstRelease.Wait(TimeSpan.FromSeconds(30));
        }, deletion);
        try
        {
            Check(await Task.Run(() => firstStarted.Wait(TimeSpan.FromSeconds(5))), "第一笔删除占用执行名额");
            var conflicting = ShellAccess.Queues.Submit(ShellQueue.Transfer, () => true, childCopy);
            await Task.Delay(50);
            Check(!conflicting.IsCompleted, "冲突的传输等待删除释放路径");

            window.OpenLocation(fixture);
            var tab = window.Current!;
            Check(await window.Navigate(tab, fixture, false), "打开并行测试目录");
            var hwnd = new WindowInteropHelper(window).Handle;
            string file = Path.Combine(fixture, "测试文件.txt");
            string folder = Path.Combine(fixture, "测试文件夹");
            File.WriteAllText(file, "测试");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "子项.txt"), "测试");
            string copyTo = Directory.CreateDirectory(Path.Combine(fixture, "副本")).FullName;
            string moveTo = Directory.CreateDirectory(Path.Combine(fixture, "移动目标")).FullName;
            string moving = Path.Combine(fixture, "待移动.txt");
            File.WriteAllText(moving, "测试");
            string anotherDelete = Path.Combine(fixture, "另一次删除.txt");
            File.WriteAllText(anotherDelete, "");
            var copy = FileOperations.Execute(hwnd, "copy", [file, folder], copyTo);
            var move = FileOperations.Execute(hwnd, "move", [moving], moveTo);
            string deletePhase = "尚未调度";
            var delete = FileOperations.Execute(hwnd, "delete", [anotherDelete], deletion: new DeleteBatch([anotherDelete]), report: running => Volatile.Write(ref deletePhase, running ? "已进入 Windows 执行" : "排队"));
            var list = ShellAccess.Read(Locations.Computer, false, CancellationToken.None);
            var menu = window.FileMenu(tab);
            var create = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "新建"));
            var input = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single(item => item.Title == "新建");
                var panel = (StackPanel)dialog.Content;
                panel.Children.OfType<TextBox>().Single().Text = "保留";
                var ok = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => button.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, ok));
            }, DispatcherPriority.Loaded);
            create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, create));
            await input.Task;
            try
            {
                await Task.WhenAll(copy, move, delete, list).WaitAsync(TimeSpan.FromSeconds(18));
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException($"复制 {copy.Status}，移动 {move.Status}，删除 {delete.Status}（{Volatile.Read(ref deletePhase)}），系统位置 {list.Status}", ex);
            }
            string created = Path.Combine(fixture, "保留");
            var clock = Stopwatch.StartNew();
            while (!tab.Selected.Any(item => item.Location == created) && clock.Elapsed < TimeSpan.FromSeconds(6))
            {
                await Task.Delay(30);
            }

            Check(Directory.Exists(created) && tab.Selected.Any(item => item.Location == created), "第一笔删除等待时，新建目录落盘并自动选中");
            Check(File.Exists(Path.Combine(copyTo, "测试文件.txt")) && File.Exists(Path.Combine(copyTo, "测试文件夹", "子项.txt")), "混选文件和目录的复制逐项落盘");
            Check(!File.Exists(moving) && File.Exists(Path.Combine(moveTo, "待移动.txt")), "独立移动在第一笔删除结束前完成");
            Check(!File.Exists(anotherDelete) && list.Result.Count > 0 && !held.IsCompleted, "第二笔删除和系统位置读取在第一笔删除结束前完成");

            firstRelease.Set();
            Check(await conflicting.WaitAsync(TimeSpan.FromSeconds(5)), "冲突请求在释放路径后继续");
        }
        finally
        {
            firstRelease.Set();
        }
        await held.WaitAsync(TimeSpan.FromSeconds(5));

        using var explorerRelease = new ManualResetEventSlim();
        var firstExplorer = queues.Submit(ShellQueue.Explorer, () => explorerRelease.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            var secondExplorer = queues.Submit(ShellQueue.Explorer, () => true);
            Check(!secondExplorer.IsCompleted, "Explorer 交接队列仍只允许一笔");
            explorerRelease.Set();
            Check(await firstExplorer.WaitAsync(TimeSpan.FromSeconds(5)) && await secondExplorer.WaitAsync(TimeSpan.FromSeconds(5)), "Explorer 交接按顺序完成");
        }
        finally
        {
            explorerRelease.Set();
        }
    }
}
