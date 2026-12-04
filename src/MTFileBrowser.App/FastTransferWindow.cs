using System.Diagnostics;
using System.Windows.Threading;

namespace MTFileBrowser.App;

internal sealed class FastTransferWindow : IDisposable
{
    private const double LabelWidth = 64;
    private readonly DispatcherTimer timer;
    private readonly CancellationTokenSource cancellation;
    private readonly Window owner;
    private readonly string action;
    private readonly string[] sources;
    private readonly string destination;
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private ThemedWindow? window;
    private TextBlock? label;
    private readonly (TextBlock Caption, TextBlock Value)[] metrics = new (TextBlock, TextBlock)[8];
    private readonly Queue<(long Timestamp, long CopiedBytes, long ProcessedBytes, int Items)> samples = new();
    private readonly Dictionary<(bool Replace, bool Merge), TransferConflictAction> conflictChoices = [];
    private string? lastPhase;
    private ProgressBar? bar;
    private Button? cancelButton;
    private int workersAtCancel = -1;
    private bool disposed;
    private bool dismissed;

    internal FastTransferProgress Progress { get; }

    internal FastTransferWindow(Window owner, string action, string[] sources, string destination, CancellationTokenSource cancellation)
    {
        this.owner = owner;
        this.action = action;
        this.sources = sources;
        this.destination = destination;
        this.cancellation = cancellation;
        Progress = new() { Token = cancellation.Token, ResolveConflict = ResolveConflict };
        timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => Update();
        timer.Start();
    }

    private TransferConflictAction ResolveConflict(TransferConflict conflict) => owner.Dispatcher.Invoke(() =>
    {
        cancellation.Token.ThrowIfCancellationRequested();
        var kind = (conflict.CanReplace, conflict.CanMerge);
        if (conflictChoices.TryGetValue(kind, out var remembered))
        {
            return remembered;
        }
        var (action, repeat) = Dialogs.TransferConflict(owner, conflict);
        if (repeat && action != TransferConflictAction.Cancel)
        {
            conflictChoices.Add(kind, action);
        }
        return action;
    });

    private void Update()
    {
        if (dismissed || !owner.IsVisible)
        {
            return;
        }
        if (Volatile.Read(ref Progress.Phase) is not { } phase)
        {
            window?.Hide();
            return;
        }

        if (window == null)
        {
            label = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 10, Margin = new Thickness(0, 0, 0, 12) };
            cancelButton = Appearance.Button("取消", RequestCancel);
            cancelButton.HorizontalAlignment = HorizontalAlignment.Right;
            var content = new StackPanel { Margin = new Thickness(22, 2, 22, 18) };
            var paths = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            paths.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            paths.ColumnDefinitions.Add(new ColumnDefinition());
            paths.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            paths.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string source = sources.Length == 1 ? sources[0] : $"{sources.Length:N0} 项\n{SourcePreview(2)}";
            AddPath(0, "来源", source, sources.Length < 2 ? source : SourcePreview(12));
            AddPath(1, "目标", destination, destination);
            content.Children.Add(paths);
            content.Children.Add(label);
            content.Children.Add(bar);
            var table = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            table.ColumnDefinitions.Add(new ColumnDefinition());
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            table.ColumnDefinitions.Add(new ColumnDefinition());
            for (int row = 0; row < metrics.Length / 2; row++)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                metrics[row * 2] = (AddMetric(row, 0), AddMetric(row, 1));
                metrics[row * 2 + 1] = (AddMetric(row, 3), AddMetric(row, 4));
            }
            content.Children.Add(table);
            content.Children.Add(cancelButton);
            window = new ThemedWindow
            {
                Owner = owner,
                Title = "快速" + action,
                Width = 480,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowActivated = false,
                ShowInTaskbar = false,
                Content = content
            };
            window.Closing += (_, e) =>
            {
                if (!disposed)
                {
                    e.Cancel = true;
                    RequestCancel();
                }
            };
            window.Closed += (_, _) =>
            {
                dismissed = true;
                if (!disposed)
                {
                    cancellation.Cancel();
                }
                window = null;
            };
            window.Show();

            void AddPath(int row, string caption, string value, string tooltip)
            {
                var title = new TextBlock { Text = caption, Margin = new Thickness(0, 0, 14, 6) };
                var path = new TextBlock { Text = value, ToolTip = tooltip, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
                Grid.SetRow(title, row);
                Grid.SetRow(path, row);
                Grid.SetColumn(path, 1);
                paths.Children.Add(title);
                paths.Children.Add(path);
            }

            TextBlock AddMetric(int row, int column)
            {
                var cell = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                table.Children.Add(cell);
                return cell;
            }
        }

        int scannedFiles = Volatile.Read(ref Progress.ScannedFiles);
        int scannedFolders = Volatile.Read(ref Progress.ScannedFolders);
        var (done, total, unit) = phase switch
        {
            FastTransferProgress.Scanning => (scannedFiles + scannedFolders, 0, "项"),
            FastTransferProgress.CheckingReuse => (Volatile.Read(ref Progress.ResumeFilesChecked), Progress.ResumeFilesToCheck, "个文件"),
            FastTransferProgress.CreatingFolders => (Volatile.Read(ref Progress.CreatedFolders), Progress.FolderCount, "个目录"),
            FastTransferProgress.Copying => (Volatile.Read(ref Progress.Completed), Progress.Total, "个文件"),
            FastTransferProgress.FinalizingFolders => (Volatile.Read(ref Progress.FinalizedFolders), Progress.FolderCount, "个目录"),
            FastTransferProgress.Publishing => (Volatile.Read(ref Progress.Published), Progress.TopCount, "项"),
            FastTransferProgress.RemovingFiles => (Volatile.Read(ref Progress.RemovedFiles), Progress.Total, "个文件"),
            FastTransferProgress.RemovingFolders => (Volatile.Read(ref Progress.RemovedFolders), Progress.SourceFolderCount, "个目录"),
            FastTransferProgress.Retaining => (Volatile.Read(ref Progress.RetainedFiles), Progress.RetainTotal, "个文件"),
            FastTransferProgress.CountingCleanup => (Volatile.Read(ref Progress.CleanupFound), 0, "项"),
            FastTransferProgress.CleaningUp => (Volatile.Read(ref Progress.CleanupDone), Progress.CleanupTotal, "项"),
            _ => (0, 0, "项")
        };
        bool copying = phase == FastTransferProgress.Copying;
        bool scanning = phase == FastTransferProgress.Scanning;
        string countLabel = unit switch { "个文件" => "文件", "个目录" => "目录", _ => "进度" };
        string? counter = total > 0 ? $"{done:N0} / {total:N0}" : null;
        string? parallel = phase is FastTransferProgress.Scanning or FastTransferProgress.CheckingReuse or FastTransferProgress.Copying or FastTransferProgress.FinalizingFolders
            or FastTransferProgress.RemovingFiles or FastTransferProgress.RemovingFolders
            ? Volatile.Read(ref Progress.Workers).ToString("N0") : null;
        bool cancelled = cancellation.IsCancellationRequested;
        bool finalizing = IsFinalizing(phase);
        cancelButton!.IsEnabled = !cancelled && !finalizing;
        bool stopping = cancelled && !finalizing;
        long bytes = copying ? Interlocked.Read(ref Progress.CopiedBytes) : 0;
        long reusedBytes = copying ? Interlocked.Read(ref Progress.ReusedBytes) : 0;
        long totalBytes = copying ? Interlocked.Read(ref Progress.TotalBytes) : 0;
        int reusedFiles = Volatile.Read(ref Progress.ReusedFiles);
        string? amount = totalBytes > 0 ? $"{FileEntry.FormatSize(bytes + reusedBytes)} / {FileEntry.FormatSize(totalBytes)}" : null;
        int reusedFolders = Volatile.Read(ref Progress.ReusedFolders);
        string? reuse = copying && reusedFiles > 0 ? $"{reusedFiles:N0} 个文件"
            : phase == FastTransferProgress.CreatingFolders && reusedFolders > 0 ? $"{reusedFolders:N0} 个目录" : null;
        if (phase == FastTransferProgress.CountingCleanup)
        {
            countLabel = "已发现";
            counter = $"{done:N0} 项";
        }

        label!.Text = phase;
        if (stopping)
        {
            int active = Volatile.Read(ref Progress.Workers);
            workersAtCancel = Math.Max(workersAtCancel, active);
            (done, total, totalBytes) = (workersAtCancel - active, workersAtCancel, 0);
            label.Text = workersAtCancel > 0 ? "正在停止传输" : "正在停止当前步骤";
            countLabel = "已退出";
            counter = workersAtCancel > 0 ? $"{done:N0} / {total:N0} 个工作线程" : null;
            amount = parallel = reuse = null;
        }
        string? remaining = null;
        string? itemsPerSecond = null;
        long processedBytes = bytes + reusedBytes;
        if (phase != lastPhase)
        {
            lastPhase = phase;
            samples.Clear();
        }
        string? rate = (scanning || total > 0) && !stopping
            ? MeasureSpeed(done, bytes, processedBytes, Math.Max(0, total - done), Math.Max(0, totalBytes - processedBytes), copying, unit, out remaining, out itemsPerSecond)
            : null;
        string elapsed = FormatDuration(Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
        var count = scanning && !stopping ? ("文件", scannedFiles.ToString("N0")) : (countLabel, counter);
        var detail = scanning && !stopping ? ("目录", scannedFolders.ToString("N0"))
            : copying ? ("数据", amount) : ("已沿用", reuse);
        ShowMetrics(count, detail,
            ("并行", parallel), ("已复用", copying ? reuse : null),
            (copying ? "传输速度" : "速度", rate), ("文件速度", itemsPerSecond),
            ("已用", elapsed), ("预计剩余", remaining));

        bar!.IsIndeterminate = total == 0;
        bar.Value = totalBytes > 0 ? Math.Clamp((bytes + reusedBytes) * 100d / totalBytes, 0, 100) : total > 0 ? done * 100d / total : 0;
    }

    private void ShowMetrics(params (string Caption, string? Value)[] values)
    {
        for (int i = 0; i + 1 < values.Length; i += 2)
        {
            if (values[i].Value == null)
            {
                (values[i], values[i + 1]) = (values[i + 1], values[i]);
            }
        }
        for (int i = 0; i < metrics.Length; i++)
        {
            var (caption, value) = i < values.Length ? values[i] : ("", null);
            var (captionBlock, valueBlock) = metrics[i];
            captionBlock.Text = caption;
            valueBlock.Text = value ?? "";
            captionBlock.Visibility = valueBlock.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private string SourcePreview(int limit)
    {
        string preview = string.Join('\n', sources.Take(limit));
        return sources.Length > limit ? preview + $"\n另有 {sources.Length - limit:N0} 项" : preview;
    }

    private void RequestCancel()
    {
        if (!cancellation.IsCancellationRequested && !IsFinalizing(Volatile.Read(ref Progress.Phase)))
        {
            workersAtCancel = Volatile.Read(ref Progress.Workers);
            cancellation.Cancel();
        }
    }

    private static bool IsFinalizing(string? phase) => phase is FastTransferProgress.Retaining or FastTransferProgress.SavingResume
        or FastTransferProgress.CountingCleanup or FastTransferProgress.CleaningUp;

    private string MeasureSpeed(int items, long bytes, long processedBytes, int itemsLeft, long bytesLeft,
        bool copying, string unit, out string? remaining, out string? itemsPerSecond)
    {
        long now = Stopwatch.GetTimestamp();
        samples.Enqueue((now, bytes, processedBytes, items));
        while (samples.Count > 1 && Stopwatch.GetElapsedTime(samples.Peek().Timestamp, now).TotalSeconds > 8)
        {
            samples.Dequeue();
        }

        var oldest = samples.Peek();
        double interval = Stopwatch.GetElapsedTime(oldest.Timestamp, now).TotalSeconds;
        int itemsProcessed = items - oldest.Items;
        long bytesProcessed = processedBytes - oldest.ProcessedBytes;
        double itemEstimate = itemsProcessed > 0 ? itemsLeft * interval / itemsProcessed : 0;
        double byteEstimate = bytesProcessed > 0 ? bytesLeft * interval / bytesProcessed : 0;
        double estimate = Math.Max(itemEstimate, byteEstimate);
        remaining = interval >= 1 && estimate > 0 ? FormatDuration(estimate) : null;

        var previous = samples.First(sample => Stopwatch.GetElapsedTime(sample.Timestamp, now).TotalSeconds <= 2.25);
        double seconds = Stopwatch.GetElapsedTime(previous.Timestamp, now).TotalSeconds;
        itemsPerSecond = null;
        if (seconds < .75)
        {
            previous = oldest;
            seconds = interval;
        }
        if (seconds < .75)
        {
            itemsPerSecond = copying ? "采样中…" : null;
            return "采样中…";
        }

        double itemFrequency = Math.Max(0, items - previous.Items) / seconds;
        string itemRate = $"{itemFrequency:N1} {unit}/秒";
        if (copying)
        {
            itemsPerSecond = itemRate;
            return $"{FileEntry.FormatSize((long)(Math.Max(0, bytes - previous.CopiedBytes) / seconds))}/秒";
        }
        return itemRate;
    }

    private static string FormatDuration(double seconds)
    {
        seconds = Math.Ceiling(seconds);
        if (seconds >= 86400)
        {
            return $"{Math.Floor(seconds / 86400):N0} 天 {Math.Floor(seconds / 3600) % 24:N0} 小时";
        }
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{time.Hours} 小时 {time.Minutes} 分"
            : time.TotalMinutes >= 1 ? $"{time.Minutes} 分 {time.Seconds} 秒" : $"{time.Seconds} 秒";
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        window?.Close();
    }
}
