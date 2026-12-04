using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private readonly DispatcherTimer watchDelay = new(DispatcherPriority.Background);
    private readonly DispatcherTimer directoryFallback = new(DispatcherPriority.Background);
    private readonly HashSet<BrowserTab> refreshing = [];
    private readonly Dictionary<BrowserTab, bool> deferredRefresh = [];
    private BrowserTab? pendingRefresh;
    private BrowserTab? watchedTab;
    private FileSystemWatcher? watcher;
    private CancellationTokenSource? refreshScope;
    private long dirtySince = -1;
    private int directoryFailures;
    private bool watchNetwork;

    private readonly DispatcherTimer overlayDelay = new(DispatcherPriority.Background);

    private int overlayPass;

    private void QueueOverlayRefresh()
    {
        overlayPass = 0;
        overlayDelay.Stop();
        overlayDelay.Interval = TimeSpan.FromMilliseconds(450);
        overlayDelay.Start();
    }

    private void RefreshOverlays()
    {
        Native.InvalidatePathIcons();
        if (Current is { } tab)
        {
            ReloadVisible(tab.List);
        }

        static void ReloadVisible(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is FileIconImage icon)
                {
                    icon.ReloadOverlay();
                }
                else
                {
                    ReloadVisible(child);
                }
            }
        }
    }

    private void InitializeDirectoryRefresh()
    {
        overlayDelay.Tick += (_, _) =>
        {
            overlayDelay.Stop();
            RefreshOverlays();
            // SVN 命令返回后，状态缓存可能稍晚才更新。
            if (++overlayPass < 3 && IsVisible && IsActive)
            {
                overlayDelay.Interval = TimeSpan.FromSeconds(overlayPass == 1 ? 2 : 4);
                overlayDelay.Start();
            }
        };
        watchDelay.Tick += (_, _) =>
        {
            watchDelay.Stop();
            var tab = pendingRefresh;
            pendingRefresh = null;
            dirtySince = -1;
            if (tab != null)
            {
                _ = RefreshDirectory(tab, quiet: true);
            }
        };
        directoryFallback.Tick += (_, _) =>
        {
            if (Current is { IsSearch: false } tab && IsActive && IsVisible)
            {
                if (watchNetwork && watcher == null)
                {
                    AttachDirectoryWatch(tab);
                }

                ScheduleDirectoryRefresh(tab, 1);
                UpdateDirectoryFallback();
            }
        };
    }

    private void StopDirectoryWatch()
    {
        watchDelay.Stop();
        directoryFallback.Stop();
        pendingRefresh = null;
        dirtySince = -1;
        if (watchedTab != null)
        {
            deferredRefresh.Remove(watchedTab);
        }

        watchedTab = null;
        watcher?.Dispose();
        watcher = null;
        refreshScope?.Cancel();
        refreshScope?.Dispose();
        refreshScope = null;
    }

    private void WatchCurrent()
    {
        StopDirectoryWatch();
        if (Current is not { IsSearch: false } tab || ShellRouting.IsNativeNetworkLocation(tab.Location))
        {
            return;
        }

        watchedTab = tab;
        refreshScope = new CancellationTokenSource();
        directoryFailures = 0;
        watchNetwork = Locations.IsNetwork(tab.Location);
        if (!watchNetwork && !Locations.IsShell(tab.Location) && !Locations.IsZip(tab.Location))
        {
            try
            {
                watchNetwork = new DriveInfo(tab.Location).DriveType == DriveType.Network;
            }
            catch (ArgumentException)
            {
            }
        }

        AttachDirectoryWatch(tab);
        UpdateDirectoryFallback();
        if (tab.OperationSelection.HasValue || App.PendingTransferSelections.ContainsKey(tab.Location))
        {
            ScheduleDirectoryRefresh(tab, 1);
        }
    }

    private void AttachDirectoryWatch(BrowserTab tab)
    {
        if (Locations.IsShell(tab.Location) || Locations.IsZip(tab.Location) || Locations.IsServerRoot(tab.Location))
        {
            return;
        }

        FileSystemWatcher? source = null;
        try
        {
            source = new FileSystemWatcher(tab.Location)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
            };
            int notificationQueued = 0;
            void Changed(object? _, FileSystemEventArgs __)
            {
                if (Interlocked.Exchange(ref notificationQueued, 1) != 0)
                {
                    return;
                }
                Dispatcher.BeginInvoke(() =>
                {
                    Volatile.Write(ref notificationQueued, 0);
                    if (ReferenceEquals(watcher, source) && !deletingLocations.ContainsKey(tab.Location))
                    {
                        ScheduleDirectoryRefresh(tab, 150);
                    }
                });
            }
            source.Created += Changed;
            source.Deleted += Changed;
            source.Changed += Changed;
            source.Renamed += Changed;
            source.Error += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(watcher, source))
                {
                    watcher = null;
                    source.Dispose();
                    AttachDirectoryWatch(tab);
                    ScheduleDirectoryRefresh(tab, 1);
                    UpdateDirectoryFallback();
                }
            });
            watcher = source;
            source.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher = null;
            source?.Dispose();
        }
    }

    private void UpdateDirectoryFallback()
    {
        directoryFallback.Stop();
        if (IsActive && IsVisible && Current is { IsSearch: false } tab && tab == watchedTab)
        {
            bool virtualPage = tab.Location is Locations.RecycleBin or Locations.Computer;
            if (virtualPage || watchNetwork && watcher == null)
            {
                directoryFallback.Interval = TimeSpan.FromSeconds(directoryFailures > 0 ? 15 : virtualPage ? 10 : 3);
                directoryFallback.Start();
            }
        }
    }

    private void ScheduleDirectoryRefresh(BrowserTab tab, int debounce)
    {
        if (tab != Current || tab != watchedTab || tab.IsSearch)
        {
            return;
        }

        pendingRefresh = tab;
        long now = Environment.TickCount64;
        if (dirtySince < 0)
        {
            dirtySince = now;
        }

        watchDelay.Stop();
        watchDelay.Interval = TimeSpan.FromMilliseconds(Math.Clamp(600 - (now - dirtySince), 1, debounce));
        watchDelay.Start();
    }

    private async Task RefreshDirectory(BrowserTab tab, bool quiet)
    {
        if (tab != Current || tab.IsSearch || quiet && deletingLocations.ContainsKey(tab.Location))
        {
            return;
        }

        if (tab.Navigating || !refreshing.Add(tab))
        {
            deferredRefresh[tab] = quiet && deferredRefresh.GetValueOrDefault(tab, true);
            return;
        }

        string location = tab.Location;
        var navigation = tab.Loading;
        var copied = App.PendingTransferSelections.GetValueOrDefault(location);
        var token = refreshScope?.Token ?? CancellationToken.None;
        try
        {
            if (!quiet && watcher == null && watchedTab == tab)
            {
                AttachDirectoryWatch(tab);
            }

            var entries = await ShellAccess.Read(location, App.Settings.ShowHidden, token, quiet ? IntPtr.Zero : new WindowInteropHelper(this).Handle);
            if (!StillCurrent())
            {
                return;
            }

            directoryFailures = 0;
            if (!entries.SequenceEqual(tab.Entries))
            {
                ApplyDirectoryRefresh(tab, entries);
                UpdateDevicePage(tab);
            }

            SelectOperationResult(tab);
            SelectCopiedItems(tab, copied);
            SetStatus(tab.DeleteSummary ?? (tab.Filter.Length == 0 ? $"{entries.Count:N0} 个项目  ·  {location}" : $"仅当前层：{tab.List.Items.Count:N0} / {entries.Count:N0} 项  ·  {location}"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (StillCurrent())
            {
                directoryFailures++;
                if (!quiet)
                {
                    ReportNavigationError(location, ex, false);
                }
                else if (directoryFailures == 1)
                {
                    SetStatus("暂时无法刷新：" + location + " · " + ex.Message);
                }
            }
        }
        finally
        {
            refreshing.Remove(tab);
            if (tab == Current)
            {
                UpdateDirectoryFallback();
                RunDeferredDirectoryRefresh(tab);
            }
        }

        bool StillCurrent() => (!quiet || !deletingLocations.ContainsKey(location)) && !token.IsCancellationRequested && tab == Current && !tab.IsSearch && !tab.Navigating && ReferenceEquals(navigation, tab.Loading) && Locations.Same(location, tab.Location);
    }

    private void RunDeferredDirectoryRefresh(BrowserTab tab)
    {
        if (!tab.Navigating && !refreshing.Contains(tab) && deferredRefresh.Remove(tab, out bool quiet) && tab == Current && !tab.IsSearch)
        {
            _ = RefreshDirectory(tab, quiet);
        }
    }

    private void SelectOperationResult(BrowserTab tab)
    {
        if (tab.OperationSelection is not { } target)
        {
            return;
        }
        if (!ReferenceEquals(target.Navigation, tab.Loading))
        {
            tab.OperationSelection = null;
            return;
        }
        var entry = tab.Entries.FirstOrDefault(item => Locations.Same(item.Location, target.Path));
        if (entry == null)
        {
            return;
        }
        tab.OperationSelection = null;
        SelectDirectoryItems(tab, [entry]);
    }

    private void SelectCopiedItems(BrowserTab tab, HashSet<string>? copied)
    {
        if (copied == null || Current != tab || !ReferenceEquals(copied, App.PendingTransferSelections.GetValueOrDefault(tab.Location)))
        {
            return;
        }

        App.PendingTransferSelections.Remove(tab.Location);
        SelectDirectoryItems(tab, tab.Entries.Where(entry => copied.Contains(entry.Location)).ToArray());
    }

    private void SelectDirectoryItems(BrowserTab tab, FileEntry[] entries)
    {
        if (entries.Length == 0)
        {
            return;
        }
        if (tab.Filter.Length > 0 && !tab.IsSearch && entries.Any(entry => !tab.List.Items.Contains(entry)))
        {
            searchDelay.Stop();
            changing = true;
            search.Text = "";
            changing = false;
            tab.ApplyFilter("");
        }
        var first = entries[0];
        tab.List.CurrentCell = new DataGridCellInfo(first, tab.List.Columns[0]);
        tab.List.ReplaceSelection(entries);
        tab.List.ScrollIntoView(first);
    }

    private static void ApplyDirectoryRefresh(BrowserTab tab, List<FileEntry> entries)
    {
        var selected = tab.Selected.Select(entry => entry.Location).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scroll = FindDirectoryScroll(tab.List);
        double offset = scroll?.VerticalOffset ?? 0;
        double horizontal = scroll?.HorizontalOffset ?? 0;
        string? anchor = scroll != null && scroll.CanContentScroll && (int)offset < tab.List.Items.Count ? (tab.List.Items[(int)offset] as FileEntry)?.Location : null;
        tab.Display(entries);
        int index = 0;
        int anchorIndex = -1;
        var retained = new List<FileEntry>(Math.Min(selected.Count, entries.Count));
        foreach (FileEntry entry in tab.List.Items)
        {
            if (selected.Contains(entry.Location))
            {
                retained.Add(entry);
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(entry.Location, anchor))
            {
                anchorIndex = index;
            }

            index++;
        }

        tab.List.ReplaceSelection(retained);
        scroll?.ScrollToVerticalOffset(anchorIndex >= 0 ? anchorIndex : offset);
        scroll?.ScrollToHorizontalOffset(horizontal);
    }

    private static ScrollViewer? FindDirectoryScroll(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindDirectoryScroll(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
