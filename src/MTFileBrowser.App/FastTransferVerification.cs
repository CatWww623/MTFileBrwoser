using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows.Interop;

namespace MTFileBrowser.App;

internal static class FastTransferVerification
{
    internal static async Task VerifyResume(string fixture, string destination, List<string> results)
    {
        foreach (var (operation, modified) in new[] { ("copy", true), ("move", true), ("copy", false), ("move", false) })
        {
            string name = operation + (modified ? "-modified" : "-unchanged");
            string source = Directory.CreateDirectory(Path.Combine(fixture, "resume-" + name)).FullName;
            string target = Directory.CreateDirectory(Path.Combine(destination, name)).FullName;
            for (int i = 0; i < 32; i++)
            {
                string directory = Directory.CreateDirectory(Path.Combine(source, "only", i.ToString())).FullName;
                for (int j = 0; j < 64; j++)
                {
                    File.WriteAllText(Path.Combine(directory, j + ".txt"), new string((char)('a' + j % 26), 4096));
                }
            }

            using var stop = new CancellationTokenSource();
            var partial = new FastTransferProgress { Token = stop.Token };
            var copying = Task.Run(() => FastTransfer.TryRun("copy", [source], target, [], null, partial));
            while (!copying.IsCompleted && Volatile.Read(ref partial.Completed) < 12)
            {
                await Task.Delay(5);
            }
            stop.Cancel();
            try
            {
                await copying;
                throw new InvalidOperationException("预期在发布正式目标前取消");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

            string output = Path.Combine(target, Path.GetFileName(source));
            if (partial.RetainedFiles < 3 || Directory.Exists(output))
            {
                throw new InvalidOperationException("取消未保留足够的已完整复制文件");
            }
            string stage = Directory.GetDirectories(target, ".mtf-transfer-*").Single();
            if (modified)
            {
                string[] saved = Directory.GetFiles(stage, "*.txt", SearchOption.AllDirectories);
                string changedSource = Path.Combine(source, Path.GetRelativePath(Path.Combine(stage, Path.GetFileName(source)), saved[0]));
                var previousWrite = File.GetLastWriteTimeUtc(changedSource);
                File.WriteAllText(changedSource, new string('z', 4096));
                File.SetLastWriteTimeUtc(changedSource, previousWrite);
                File.WriteAllText(saved[1], "changed-cache-which-must-not-be-reused");
                if (operation == "copy")
                {
                    File.WriteAllText(Path.Combine(stage, Path.GetFileName(source), "untracked.dat"), "untracked cache file");
                }
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(source, "added-on-resume"));
            }
            var expected = Directory.EnumerateFiles(source, "*.txt", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(source, file), File.ReadAllText);

            var retry = new FastTransferProgress();
            var undo = await Task.Run(() => FastTransfer.TryRun(operation, [source], target, [], null, retry));
            if (undo?.Count != 1 || retry.ReusedFiles != partial.RetainedFiles - (modified ? 2 : 0) || Directory.Exists(source) != (operation == "copy")
                || (modified ? retry.ReusedFolders != 0 : retry.ReusedFolders != 34 || !Directory.Exists(Path.Combine(output, "added-on-resume")))
                || File.Exists(Path.Combine(output, "untracked.dat"))
                || Directory.GetFiles(output, "*.txt", SearchOption.AllDirectories).Length != expected.Count
                || !expected.All(pair => File.ReadAllText(Path.Combine(output, pair.Key)) == pair.Value))
            {
                throw new InvalidOperationException($"重试没有正确复用或排除变更文件，保留 {partial.RetainedFiles}，复用 {retry.ReusedFiles}");
            }
            results.Add(modified
                ? $"重试{operation}时源和暂存改动各排除 1 项，使用新暂存并复用 {retry.ReusedFiles} 个文件，目标内容一致"
                : $"重试{operation}时直接沿用 {retry.ReusedFolders} 个暂存目录，复用 {retry.ReusedFiles} 个文件，仅补建缺少的目录，目标内容一致");
        }
    }

    internal static async Task VerifyScan(string fixture, List<string> results)
    {
        int disk = TransferWindows.PhysicalDisk(Path.GetPathRoot(fixture)!) ?? throw new InvalidOperationException("测试卷未找到物理磁盘");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var childStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int completed = 0;
        int peak = 0;
        var stopwatch = Stopwatch.StartNew();
        await TransferScheduler.Shared.RunScan<int>([disk], [0], (item, enqueue) =>
        {
            if (item == 0)
            {
                enqueue(1);
                childStarted.Task.WaitAsync(timeout.Token).GetAwaiter().GetResult();
            }
            else if (item == 1)
            {
                enqueue(2);
                childStarted.SetResult();
            }
            Interlocked.Increment(ref completed);
        }, timeout.Token, (_, active) => peak = Math.Max(peak, active));
        Check(completed == 3 && peak >= 2, $"父目录仍在扫描时子目录已开始，并能继续发现后代，峰值 {peak}，耗时 {stopwatch.Elapsed.TotalSeconds:F2}s");

        using var stop = new CancellationTokenSource();
        int started = 0;
        var cancelling = TransferScheduler.Shared.RunScan<int>([disk], [0], (_, enqueue) =>
        {
            Interlocked.Increment(ref started);
            enqueue(1);
            stop.Cancel();
        }, stop.Token, null);
        try
        {
            await cancelling;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check(cancelling.IsCanceled && started == 1, "取消扫描后，已经入队的子目录没有启动");

        string source = Directory.CreateDirectory(Path.Combine(fixture, "scan-source")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(fixture, "scan-target")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(source, "only", "layer", "branches")).FullName;
        for (int i = 0; i < 24; i++)
        {
            string dir = Directory.CreateDirectory(Path.Combine(nested, i.ToString())).FullName;
            File.WriteAllText(Path.Combine(dir, "sample.txt"), i.ToString());
            Directory.CreateDirectory(Path.Combine(dir, "empty"));
        }
        File.WriteAllText(Path.Combine(source, "root.txt"), "root");
        string output = Path.Combine(target, Path.GetFileName(source));
        var progress = new FastTransferProgress();
        var undo = await Task.Run(() => FastTransfer.TryRun("copy", [source], target, null, null, progress));
        string[] original = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        Check(undo?.Count == 1 && progress.ScannedFiles == 25 && progress.ScannedFolders == 52
            && Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length == original.Length
            && Directory.GetDirectories(output, "*", SearchOption.AllDirectories).Length == 51
            && original.All(file => File.ReadAllText(file) == File.ReadAllText(Path.Combine(output, Path.GetRelativePath(source, file)))),
            "深层目录复制的文件内容、空目录及扫描数量一致");

        string special = Path.Combine(nested, "Windows-only.txt");
        File.WriteAllText(special, "special");
        File.SetAttributes(special, FileAttributes.System);
        string rejectedTarget = Directory.CreateDirectory(Path.Combine(fixture, "scan-fallback")).FullName;
        try
        {
            undo = await Task.Run(() => FastTransfer.TryRun("copy", [source], rejectedTarget, null, null, new FastTransferProgress()));
            Check(undo == null && !Directory.EnumerateFileSystemEntries(rejectedTarget).Any(), "深层扫描发现需由 Windows 处理的文件时，快速路径未在目标写入任何项目");
        }
        finally
        {
            File.SetAttributes(special, FileAttributes.Normal);
        }

        void Check(bool condition, string result)
        {
            if (!condition)
            {
                throw new InvalidOperationException(result);
            }
            results.Add(result);
        }
    }

    internal static async Task VerifySpeedDisplay(MainWindow owner, List<string> results)
    {
        using var cancellation = new CancellationTokenSource();
        using var window = new FastTransferWindow(owner, "移动", [@"X:\示例\来源"], @"Z:\示例\目标", cancellation);
        var progress = window.Progress;
        progress.Total = 120;
        progress.TotalBytes = 100 * 1024L * 1024L;
        progress.FolderCount = 10;
        progress.Workers = 3;
        progress.Phase = FastTransferProgress.Copying;

        TextBlock[] Blocks(string title = "快速移动")
        {
            var popup = owner.OwnedWindows.OfType<ThemedWindow>().Single(item => item.Title == title);
            return TextIn((Panel)popup.Content!).ToArray();

            static IEnumerable<TextBlock> TextIn(Panel panel)
            {
                foreach (UIElement child in panel.Children)
                {
                    if (child is TextBlock label && label.Visibility == Visibility.Visible)
                    {
                        yield return label;
                    }
                    else if (child is Panel nested)
                    {
                        foreach (var text in TextIn(nested)) yield return text;
                    }
                }
            }
        }

        string[] Labels(string title = "快速移动") => Blocks(title).Select(label => label.Text).ToArray();

        void CheckAlignment(string description, string title = "快速移动")
        {
            var popup = owner.OwnedWindows.OfType<ThemedWindow>().Single(item => item.Title == title);
            popup.UpdateLayout();
            var grids = ((Panel)popup.Content!).Children.OfType<Grid>().ToArray();
            var paths = grids[0];
            var table = grids[1];
            Point At(UIElement element) => element.TranslatePoint(new Point(0, 0), popup);
            double left = At(paths.Children[0]).X;
            double value = At(paths.Children[1]).X;
            double rightOffset = table.ColumnDefinitions.Take(3).Sum(column => column.ActualWidth);
            bool aligned = table.Children.OfType<TextBlock>().Where(block => block.IsVisible)
                .GroupBy(Grid.GetRow).All(row =>
                {
                    var cells = row.OrderBy(Grid.GetColumn).Select(At).ToArray();
                    return cells.Length is 2 or 4 && Math.Abs(cells[0].X - left) < .5 && Math.Abs(cells[1].X - value) < .5
                        && cells.All(cell => Math.Abs(cell.Y - cells[0].Y) < .5)
                        && (cells.Length == 2 || Math.Abs(cells[2].X - left - rightOffset) < .5
                            && Math.Abs(cells[3].X - value - rightOffset) < .5);
                });
            var leftCaptions = table.Children.OfType<TextBlock>().Where(block => block.IsVisible
                && block.Text is "已用" or "并行" or "速度" or "传输速度").ToArray();
            Check(aligned && leftCaptions.Any(block => block.Text == "已用")
                && leftCaptions.All(block => Math.Abs(At(block).X - left) < .5), description);
        }

        void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }

            results.Add(message);
        }

        async Task<bool> WaitForLabel(string text)
        {
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                if (Labels().Any(label => label.Contains(text)))
                {
                    return true;
                }
                await Task.Delay(60);
            }
            return false;
        }

        using (var copyCancellation = new CancellationTokenSource())
        using (var copy = new FastTransferWindow(owner, "复制", [@"X:\a.txt", @"Y:\b.txt", @"Y:\c.txt"], @"C:\其他目标", copyCancellation))
        {
            copy.Progress.Phase = FastTransferProgress.Scanning;
            var wait = Stopwatch.StartNew();
            while (owner.OwnedWindows.OfType<ThemedWindow>().Count(item => item.Title is "快速复制" or "快速移动") < 2
                && wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(60);
            }
            Check(Labels().Contains(@"X:\示例\来源") && Labels().Contains(@"Z:\示例\目标"), "单项移动显示完整来源和目标路径");
            var copyLabels = Labels("快速复制");
            Check(copyLabels.Any(text => text.Contains("3 项") && text.Contains(@"X:\a.txt") && text.Contains(@"Y:\b.txt"))
                && copyLabels.Contains(@"C:\其他目标"), "并发复制窗口显示自己的来源预览和目标路径");
            CheckAlignment("多来源换行时路径和扫描指标对齐", "快速复制");
        }

        for (int i = 1; i <= 6; i++)
        {
            await Task.Delay(230);
            progress.Completed = i * 3;
            progress.CopiedBytes = i * 3 * 1024L * 1024L;
        }

        var speeds = Labels();
        Check(speeds.Contains("传输速度") && speeds.Any(text => text.Contains("MB/秒")) && speeds.Any(text => text.Contains("个文件/秒"))
            && speeds.All(text => !text.Contains('·')), "复制阶段分别显示字节和文件速度，指标之间无点号");
        Check(await WaitForLabel("预计剩余"), "复制阶段取得进度样本后显示剩余时间");
        CheckAlignment("复制阶段的数据量、双速度和用时分别对齐");
        progress.Phase = FastTransferProgress.FinalizingFolders;
        await Task.Delay(430);
        Check(Labels().Contains("正在整理目标目录属性") && Labels().Contains("目录"), "复制完成后单独显示目录属性收尾");
        for (int i = 1; i <= 5; i++)
        {
            progress.FinalizedFolders = i;
            await Task.Delay(240);
        }

        Check(Labels().Any(text => text.Contains("个目录/秒")) && !Labels().Any(text => text.Contains("MB/秒")), "目录阶段独立计速，不沿用文件复制速度");
        CheckAlignment("目标目录属性整理阶段对齐");
        progress.Phase = FastTransferProgress.RemovingFiles;
        progress.RemovedFiles = 24;
        await Task.Delay(420);
        Check(Labels().Contains("24 / 120") && Labels().Contains("正在核对并移除源文件") && Labels().Contains("并行") && Labels().Contains("3"), "移动收尾显示实际已移除文件数和并行数");
        CheckAlignment("移除源文件阶段对齐");
        progress.Phase = FastTransferProgress.RemovingFolders;
        progress.RemovedFolders = 7;
        progress.SourceFolderCount = 10;
        await Task.Delay(420);
        Check(Labels().Contains("7 / 10") && Labels().Contains("正在清理源目录"), "源目录清理单独计数");
        CheckAlignment("清理源目录阶段对齐");
        progress.Phase = FastTransferProgress.Scanning;
        progress.ScannedFiles = 105;
        progress.ScannedFolders = 10;
        await Task.Delay(420);
        Check(Labels().Contains("105") && Labels().Contains("10"), "扫描期间显示已发现数量");
        Check(Labels().Contains("已用") && !Labels().Contains("预计剩余"), "扫描阶段显示已用时间");
        Check(Labels().Contains("速度"), "扫描第一轮采样期间保留速度行");
        CheckAlignment("扫描阶段的路径和统计值对齐");
        Thread.Sleep(2400);
        progress.ScannedFiles += 100;
        await owner.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Check(Labels().Any(text => text.EndsWith(" 项/秒")), "进度窗刷新短暂延迟后仍可用已有样本计算速度");

        progress.Workers = 0;
        await VerifyPhase(FastTransferProgress.CheckingReuse, "暂存核对还没有计数时，单独的并行数靠左");
        progress.ResumeFilesToCheck = 100;
        progress.ResumeFilesChecked = 24;
        progress.Workers = 4;
        Check(await WaitForLabel("24 / 100"), "暂存核对取得总数后显示文件计数");
        CheckAlignment("暂存核对取得计数后，文件和并行都与路径标签左对齐");
        progress.CreatedFolders = 6;
        progress.ReusedFolders = 4;
        await VerifyPhase(FastTransferProgress.CreatingFolders, "创建和沿用暂存目录阶段对齐");
        await VerifyPhase(FastTransferProgress.CheckingLayout, "核对提交清单阶段对齐");
        progress.TopCount = 2;
        progress.Published = 1;
        await VerifyPhase(FastTransferProgress.Publishing, "提交目标阶段对齐");
        await VerifyPhase(FastTransferProgress.ResolvingConflicts, "处理冲突时进度窗对齐");

        async Task VerifyPhase(string phase, string check)
        {
            progress.Phase = phase;
            if (!await WaitForLabel(phase))
            {
                throw new InvalidOperationException($"未显示传输阶段 {phase}");
            }
            CheckAlignment(check);
        }

        foreach (bool folder in new[] { false, true })
        {
            string action = folder ? "合并文件夹" : "覆盖目标文件";
            var click = owner.Dispatcher.InvokeAsync(() =>
            {
                var dialog = owner.OwnedWindows.OfType<ThemedWindow>().Single(item => item.Title == "处理同名冲突");
                var panel = ((StackPanel)dialog.Content!).Children.OfType<WrapPanel>().Single();
                var buttons = panel.Children.OfType<Button>().ToArray();
                var selection = buttons.SingleOrDefault(button => Equals(button.Content, action));
                var cancel = buttons.Single(button => Equals(button.Content, "取消任务"));
                (selection ?? cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return selection != null && buttons.Any(button => Equals(button.Content, "保留两份"))
                    && buttons.Any(button => Equals(button.Content, "跳过"));
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            var response = Dialogs.TransferConflict(owner, new(@"C:\源\同名", @"X:\目标\同名", !folder, folder));
            Check(await click && response.Action == (folder ? TransferConflictAction.Merge : TransferConflictAction.Replace),
                $"MTF 冲突窗口可选择{action}、保留两份或跳过");
        }

        cancellation.Cancel();
        Check(await WaitForLabel("正在停止传输"), "取消请求后显示工作线程退出进度");
        CheckAlignment("等待工作线程退出阶段对齐");
        progress.RetainTotal = 80;
        progress.RetainedFiles = 35;
        progress.Phase = FastTransferProgress.Retaining;
        Check(await WaitForLabel("35 / 80"), "取消时显示已记录的完整文件进度");
        CheckAlignment("记录可复用文件阶段对齐");
        await VerifyPhase(FastTransferProgress.SavingResume, "保存复用记录阶段对齐");
        progress.CleanupFound = 100;
        await VerifyPhase(FastTransferProgress.CountingCleanup, "统计待清理暂存阶段对齐");
        progress.CleanupTotal = 100;
        progress.CleanupDone = 56;
        progress.Phase = FastTransferProgress.CleaningUp;
        Check(await WaitForLabel("56 / 100"), "取消后清理阶段显示实际处理进度");
        CheckAlignment("清理传输暂存阶段对齐");
    }

    internal static async Task Run(MainWindow window, string fixture, List<string> results)
    {
        string? argument = Environment.GetCommandLineArgs().SkipWhile(arg => arg != "--fast-verify-destination").Skip(1).FirstOrDefault();
        if (argument == null)
        {
            throw new ArgumentException("此项测试需要独立的跨卷目标目录");
        }

        string target = Directory.CreateDirectory(Path.Combine(argument, Guid.NewGuid().ToString("N"))).FullName;
        var owner = new WindowInteropHelper(window).Handle;
        void Check(bool condition, string result)
        {
            if (!condition)
            {
                throw new InvalidOperationException(result);
            }
            results.Add(result);
        }

        string Data(string name, int count, int length)
        {
            string root = Directory.CreateDirectory(Path.Combine(fixture, name)).FullName;
            byte[] bytes = new byte[Math.Min(length, 65536)];
            new Random(321).NextBytes(bytes);
            for (int i = 0; i < count; i++)
            {
                string directory = Directory.CreateDirectory(Path.Combine(root, $"d{i / 32:000}")).FullName;
                using var stream = File.Create(Path.Combine(directory, $"f{i:00000}.bin"));
                for (int offset = 0; offset < length; offset += bytes.Length)
                {
                    stream.Write(bytes.AsSpan(0, Math.Min(length - offset, bytes.Length)));
                }
            }
            return root;
        }

        static string Hash(string file)
        {
            using var stream = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        static Dictionary<string, string> Snapshot(string path) =>
            Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(path, file), Hash);

        void FilesMatch(string path, Dictionary<string, string> expected, string label)
        {
            var actual = Snapshot(path);
            Check(actual.Count == expected.Count && expected.All(pair => actual.GetValueOrDefault(pair.Key) == pair.Value), label);
        }

        async Task<double> RunJob(string operation, string source, FastTransferProgress progress, int expectedRoots = 1)
        {
            bool incomplete = false;
            var completed = new HashSet<string>();
            var clock = Stopwatch.StartNew();
            var records = await FileOperations.Execute(owner, operation, [source], target, completedPaths: completed, transferIncomplete: value => incomplete = value, fast: progress);
            double seconds = clock.Elapsed.TotalSeconds;
            Check(!incomplete && records.Count == expectedRoots && completed.Count == expectedRoots && progress.Phase != null, $"快速{operation}已提交，可撤销 ({progress.Phase}, {records.Count}, {incomplete})");
            return seconds;
        }

        string smallCopy = Data("small-copy", 4096, 8192);
        string smallMove = Data("small-move", 4096, 8192);
        string big = Data("one-large", 1, 256 * 1024 * 1024);
        string mixedCopy = Data("mixed-copy", 4096, 4096);
        string mixedMove = Data("mixed-move", 4096, 4096);
        string mixedLarge = Data("mixed-large", 1, 256 * 1024 * 1024);

        var copyManifest = Snapshot(smallCopy);
        var moveManifest = Snapshot(smallMove);
        var largeManifest = Snapshot(big);
        var mixedCopyManifest = Snapshot(mixedCopy);
        var mixedMoveManifest = Snapshot(mixedMove);
        var mixedLargeManifest = Snapshot(mixedLarge);

        var copy = new FastTransferProgress();
        var written = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(smallCopy, written);
        double copyTime = await RunJob("copy", smallCopy, copy);
        Check(copy.Completed == 4096 && copy.PeakWorkers > 1 && Directory.Exists(smallCopy), $"4096 个小文件复制 {copyTime:F3}s，峰值 {copy.PeakWorkers}，保留源");
        FilesMatch(Path.Combine(target, "small-copy"), copyManifest, "小文件复制逐项哈希一致");
        Check(Directory.GetLastWriteTimeUtc(Path.Combine(target, "small-copy")) == written, "并行整理目录时保留源目录修改时间");
        var move = new FastTransferProgress();
        double moveTime = await RunJob("move", smallMove, move);
        Check(move.Completed == 4096 && move.PeakWorkers > 1 && !Directory.Exists(smallMove) && move.RemovedFiles == 4096,
            $"4096 个小文件跨卷移动 {moveTime:F3}s，复制峰值 {move.PeakWorkers}，收尾峰值 {move.CleanupPeakWorkers}，源已移走");
        FilesMatch(Path.Combine(target, "small-move"), moveManifest, "小文件移动逐项哈希一致");
        var large = new FastTransferProgress();
        double largeTime = await RunJob("copy", big, large);
        Check(large.Completed == 1 && large.PeakWorkers == 1, $"256 MiB 单文件复制 {largeTime:F3}s，始终使用一条传输线程");
        FilesMatch(Path.Combine(target, "one-large"), largeManifest, "单大文件哈希一致");

        var mixedC = new FastTransferProgress();
        var mixedM = new FastTransferProgress();
        var mixedL = new FastTransferProgress();
        var mixing = Stopwatch.StartNew();
        var first = RunJob("copy", mixedCopy, mixedC);
        var second = RunJob("move", mixedMove, mixedM);
        var third = RunJob("copy", mixedLarge, mixedL);
        int simultaneous = 0;
        int peak = 0;
        while (!first.IsCompleted || !second.IsCompleted || !third.IsCompleted)
        {
            int[] current = [Volatile.Read(ref mixedC.Workers), Volatile.Read(ref mixedM.Workers), Volatile.Read(ref mixedL.Workers)];
            simultaneous = Math.Max(simultaneous, current.Count(number => number > 0));
            peak = Math.Max(peak, current.Sum());
            await Task.Delay(15);
        }

        double[] times = await Task.WhenAll(first, second, third);
        Check(simultaneous >= 2 && peak <= Environment.ProcessorCount && mixedL.PeakWorkers == 1,
            $"三任务混跑 {mixing.Elapsed.TotalSeconds:F3}s，单笔 {string.Join("/", times.Select(time => time.ToString("F3")))}s，实测同时活跃 {simultaneous} 笔、总线程峰值 {peak}，大文件 1 线程");
        FilesMatch(Path.Combine(target, "mixed-copy"), mixedCopyManifest, "混跑复制哈希一致");
        FilesMatch(Path.Combine(target, "mixed-move"), mixedMoveManifest, "混跑移动哈希一致");
        FilesMatch(Path.Combine(target, "mixed-large"), mixedLargeManifest, "混跑大文件哈希一致");
        Check(Directory.Exists(mixedCopy) && !Directory.Exists(mixedMove), "混跑复制保留源、移动移走源");

        string cancelSource = Data("cancel", 4096, 2048);
        using var cancel = new CancellationTokenSource();
        var cancelProgress = new FastTransferProgress { Token = cancel.Token };
        var cancelling = FileOperations.Execute(owner, "move", [cancelSource], target, fast: cancelProgress);
        while (!cancelling.IsCompleted && Volatile.Read(ref cancelProgress.Completed) < 8)
        {
            await Task.Delay(10);
        }
        cancel.Cancel();
        try
        {
            await cancelling;
            throw new InvalidOperationException("预期正在进行的快速移动被取消");
        }
        catch (OperationCanceledException)
        {
        }

        Check(Directory.GetFiles(cancelSource, "*", SearchOption.AllDirectories).Length == 4096 && !Directory.Exists(Path.Combine(target, "cancel"))
            && cancelProgress.RetainedFiles >= 8 && Directory.EnumerateDirectories(target, ".mtf-transfer-*").Any(),
            "取消进行中的移动后，所有源项在，正式目标未提交，完整暂存已保留");

        string stopSource = Data("cancel-cleanup", 512, 2048);
        using var stop = new CancellationTokenSource();
        var stopProgress = new FastTransferProgress { Token = stop.Token };
        bool incompleteOnStop = false;
        var cleaning = FileOperations.Execute(owner, "move", [stopSource], target, completedPaths: [],
            transferIncomplete: value => incompleteOnStop = value, fast: stopProgress);
        while (!cleaning.IsCompleted && Volatile.Read(ref stopProgress.RemovedFiles) == 0)
        {
            await Task.Delay(10);
        }
        stop.Cancel();
        await cleaning;
        Check(incompleteOnStop && Directory.Exists(stopSource) && stopProgress.RemovedFiles is > 0 and < 512
            && Directory.GetFiles(Path.Combine(target, "cancel-cleanup"), "*", SearchOption.AllDirectories).Length == 512,
            "并行移除源文件期间取消时，正式目标完整，尚未移除的源文件保留");

        await VerifyConflicts(owner, fixture, target, Check);
        await VerifyResume(fixture, target, results);
    }

    private static async Task VerifyConflicts(IntPtr owner, string fixture, string target, Action<bool, string> check)
    {
        string source = Directory.CreateDirectory(Path.Combine(fixture, "merge")).FullName;
        string merged = Directory.CreateDirectory(Path.Combine(target, "merge")).FullName;
        string sourceNested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        string targetNested = Directory.CreateDirectory(Path.Combine(merged, "nested")).FullName;
        foreach (string name in new[] { "both.txt", "replace.txt", "skip.txt" })
        {
            File.WriteAllText(Path.Combine(sourceNested, name), "来自源");
            File.WriteAllText(Path.Combine(targetNested, name), "原目标");
        }
        File.WriteAllText(Path.Combine(targetNested, "existing-only.txt"), "目标独有");
        File.WriteAllText(Path.Combine(sourceNested, "incoming-only.txt"), "源独有");
        Directory.CreateDirectory(Path.Combine(sourceNested, "empty"));

        bool incomplete = false;
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var progress = new FastTransferProgress
        {
            ResolveConflict = conflict => conflict.CanMerge ? TransferConflictAction.Merge : Path.GetFileName(conflict.Source) switch
            {
                "both.txt" => TransferConflictAction.KeepBoth,
                "replace.txt" when conflict.CanReplace => TransferConflictAction.Replace,
                "skip.txt" => TransferConflictAction.Skip,
                _ => throw new Exception("出现意外的冲突：" + conflict.Source)
            }
        };
        var undo = await FileOperations.Execute(owner, "move", [source], target, completedPaths: completed, transferIncomplete: x => incomplete = x, fast: progress);
        check(incomplete && undo.Count == 0 && completed.SetEquals([merged]) && progress.RemovedFiles == 3,
            $"嵌套合并只移除已提交的文件，合并不登记整体撤销 ({progress.Detail})");
        check(File.ReadAllText(Path.Combine(targetNested, "both.txt")) == "原目标"
            && File.ReadAllText(Path.Combine(targetNested, "both-1.txt")) == "来自源"
            && File.ReadAllText(Path.Combine(targetNested, "replace.txt")) == "来自源"
            && File.ReadAllText(Path.Combine(targetNested, "skip.txt")) == "原目标"
            && File.ReadAllText(Path.Combine(targetNested, "incoming-only.txt")) == "源独有"
            && File.ReadAllText(Path.Combine(targetNested, "existing-only.txt")) == "目标独有"
            && Directory.Exists(Path.Combine(targetNested, "empty")), "保留两份、覆写、跳过、合并后的目标内容正确");
        check(Directory.EnumerateFileSystemEntries(sourceNested).Select(Path.GetFileName).SequenceEqual(["skip.txt"])
            && !Directory.EnumerateDirectories(merged, ".mtf-transfer-*", SearchOption.AllDirectories).Any(), "跳过的源文件保留，合并暂存已清理");

        string replaceSource = Path.Combine(fixture, "replace-race.txt");
        string replaceTarget = Path.Combine(target, "replace-race.txt");
        File.WriteAllText(replaceSource, "新文件");
        File.WriteAllText(replaceTarget, "旧文件");
        var racing = new FastTransferProgress
        {
            ResolveConflict = conflict =>
            {
                File.WriteAllText(conflict.Target, "刚修改过的目标");
                return TransferConflictAction.Replace;
            }
        };
        try
        {
            await FileOperations.Execute(owner, "move", [replaceSource], target, fast: racing);
            throw new InvalidOperationException("应阻止覆盖随后被改动的目标");
        }
        catch (IOException) { }
        check(File.ReadAllText(replaceSource) == "新文件" && File.ReadAllText(replaceTarget) == "刚修改过的目标",
            "覆盖确认后目标变化时保留源和目标");

        string sameVolumeSource = Path.Combine(fixture, "same-volume.txt");
        string sameVolumeDirectory = Directory.CreateDirectory(Path.Combine(fixture, "same-volume-target")).FullName;
        string sameVolumeTarget = Path.Combine(sameVolumeDirectory, "same-volume.txt");
        File.WriteAllText(sameVolumeSource, "同卷源");
        File.WriteAllText(sameVolumeTarget, "同卷目标");
        var sameVolumeProgress = new FastTransferProgress { ResolveConflict = _ => TransferConflictAction.Replace };
        await FileOperations.Execute(owner, "move", [sameVolumeSource], sameVolumeDirectory, fast: sameVolumeProgress);
        check(File.ReadAllText(sameVolumeTarget) == "同卷源" && !File.Exists(sameVolumeSource) && sameVolumeProgress.CopiedBytes == 0,
            "同卷冲突覆盖使用改名，无需复制文件内容");
    }
}
