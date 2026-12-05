using System.IO.Compression;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    internal ContextMenu FileMenu(BrowserTab tab, ContextMenu? existing = null)
    {
        var menu = existing ?? new ContextMenu();
        var selectedEntries = tab.Selected;
        if (selectedEntries.Length == 0)
        {
            return DirectoryMenu(tab, menu);
        }

        menu.Items.Clear();
        AddMenu(menu, "打开", () =>
        {
            foreach (var item in selectedEntries)
            {
                OpenEntry(item);
            }
        }, "Enter");
        var tabEntries = selectedEntries.Where(item => item.IsFolder || !item.IsVirtual && Locations.IsArchiveFile(item.Name)).ToArray();
        if (tabEntries.Length > 0)
        {
            AddMenu(menu, "在新标签打开", () =>
            {
                foreach (var item in tabEntries)
                {
                    OpenLocation(item.IsFolder ? item.Location : "zip:" + item.Location + "|");
                }
            });
        }

        var fileEntries = selectedEntries.Except(tabEntries).ToArray();
        if (fileEntries.Length > 0)
        {
            AddMenu(menu, "在标签中定位文件", async () =>
            {
                var locations = fileEntries.Where(item => !Locations.IsShell(item.Location)).GroupBy(item => Locations.Parent(item.Location) ?? tab.Location, StringComparer.OrdinalIgnoreCase);
                foreach (var location in locations)
                {
                    await ReceiveExternal(location.Key, location.Select(item => item.Location).ToArray());
                }
            });
        }

        if (selectedEntries.FirstOrDefault() is { } selected)
        {
            AddMenu(menu, "打开所在位置", () => OpenLocation(Locations.Parent(selected.Location) ?? Locations.Computer));
        }
        menu.Items.Add(new Separator());
        AddMenu(menu, "剪切", () => Copy(true), "Ctrl+X");
        AddMenu(menu, "复制", () => Copy(false), "Ctrl+C");
        AddMenu(menu, "粘贴", Paste, "Ctrl+V");
        AddMenu(menu, "复制完整路径", () => Clipboard.SetText(string.Join(Environment.NewLine, tab.Selected.Select(x => x.Location))));
        AddMenu(menu, "重命名", Rename, "F2");
        if (Locations.Same(tab.Location, Locations.RecycleBin))
        {
            AddMenu(menu, "永久删除…", () => DeleteRecycled(tab, selectedEntries), "Delete");
        }
        else
        {
            AddMenu(menu, "删除到回收站", Delete, "Delete");
            if (selectedEntries.All(CanDeletePermanently))
            {
                AddMenu(menu, "彻底删除", () => _ = DeleteSelection(tab, selectedEntries, permanently: true), "Shift+Delete");
            }
        }
        AddMenu(menu, "添加收藏", AddFavorite, "Ctrl+D");
        AddMenu(menu, "弹窗预览", PreviewPopup, "Space");
        AddMenu(menu, "属性", () => ShellMenu.ShowProperties(this, selectedEntries));
        menu.Items.Add(new Separator());
        AddNativeShellMenu(menu, selectedEntries.Select(entry => entry.Location).ToArray(), ShellMenu.RecycleIds(selectedEntries));
        return menu;
    }

    private ContextMenu DirectoryMenu(BrowserTab tab, ContextMenu? existing)
    {
        var menu = existing ?? new ContextMenu();
        menu.Items.Clear();
        AddMenu(menu, "新建", NewItem);
        AddMenu(menu, "粘贴", Paste, "Ctrl+V");
        AddMenu(menu, "刷新", Refresh, "F5");
        AddMenu(menu, "全选", () => SelectAllVisible(null), "Ctrl+A");
        menu.Items.Add(new Separator());
        AddMenu(menu, "收藏此位置", AddFavorite, "Ctrl+D");
        AddNativeShellMenu(menu, [tab.Location]);
        return menu;
    }

    private void AddNativeShellMenu(ContextMenu menu, string[] paths, string?[]? recycleIds = null)
    {
        string path = paths.Length == 1 ? paths[0] : $"{paths[0]} 等 {paths.Length} 项";
        var item = new MenuItem { Header = "显示系统原生菜单…", Tag = "NativeShellSubmenu", StaysOpenOnClick = true };
        var timer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        var origin = Current;
        string? location = origin?.Location;
        CancellationTokenSource? lifetime = null;
        TaskCompletionSource<bool>? request = null;
        bool hovering = false;
        bool explicitOpen = false;
        Exception? prepareError = null;

        bool IsCurrent() => menu.IsOpen && item.IsLoaded && menu.Items.Contains(item) && Current == origin && Current?.Location == location;

        bool invalidated = false;
        bool handedToWindows = false;
        void Invalidate()
        {
            timer.Stop();
            invalidated = true;
            lifetime?.Cancel();
            request?.TrySetResult(false);
        }

        void SelectionChanged(object sender, SelectionChangedEventArgs e) => Invalidate();
        void ParentClosed()
        {
            timer.Stop();
            // Windows 接管菜单输入时，WPF 可能同步关闭第一层；此后由原生菜单结束交互。
            if (!handedToWindows)
            {
                Invalidate();
            }
        }
        void Closed(object sender, RoutedEventArgs e) => ParentClosed();

        async void Prepare()
        {
            if (lifetime != null || !IsCurrent())
            {
                return;
            }
            using var session = new CancellationTokenSource();
            var intent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lifetime = session;
            request = intent;
            explicitOpen = false;
            handedToWindows = false;
            try
            {
                Point first = menu.PointToScreen(new Point(0, 0));
                Point last = menu.PointToScreen(new Point(menu.ActualWidth, menu.ActualHeight));
                Point row = item.PointToScreen(new Point(0, 0));
                var placement = new ShellMenu.Placement(new Point(last.X, row.Y), new Rect(first, last));
                IntPtr owner = new WindowInteropHelper(this).Handle;
                await ShellMenu.ShowAsync(owner, paths, placement, () =>
                {
                    if (!ShellMenu.WaitForRequest(intent.Task) || session.IsCancellationRequested || Dispatcher.HasShutdownStarted)
                    {
                        return false;
                    }
                    return Dispatcher.Invoke(() => handedToWindows = !session.IsCancellationRequested && IsCurrent() && IsActive && (explicitOpen || hovering));
                }, duration => RecordSlowNativeMenu(path, duration), recycleIds, session.Token);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!session.IsCancellationRequested)
                {
                    prepareError = ex;
                    App.Store.Log(ex, "打开 Windows 原生菜单 " + path);
                }
            }
            finally
            {
                lifetime = null;
                request = null;
                if (IsCurrent() && !session.IsCancellationRequested && intent.Task.IsCompletedSuccessfully && intent.Task.Result)
                {
                    SetStatus(prepareError == null ? CurrentLocation : "无法打开 Windows 原生菜单：" + prepareError.Message);
                }
                if (handedToWindows && menu.Items.Contains(item))
                {
                    menu.IsOpen = false;
                    QueueOverlayRefresh();
                }
                handedToWindows = false;
                if (!item.IsLoaded && origin != null)
                {
                    origin.List.SelectionChanged -= SelectionChanged;
                }
            }
        }

        void Open(bool explicitRequest)
        {
            timer.Stop();
            if (invalidated || !IsCurrent() || lifetime?.IsCancellationRequested == true)
            {
                return;
            }
            if (prepareError != null)
            {
                SetStatus("无法打开 Windows 原生菜单：" + prepareError.Message);
                prepareError = null;
            }
            Prepare();
            explicitOpen |= explicitRequest;
            SetStatus("正在加载 Windows 原生菜单…");
            request?.TrySetResult(true);
        }

        item.Loaded += (_, _) =>
        {
            menu.Closed += Closed;
            if (origin != null)
            {
                origin.List.SelectionChanged += SelectionChanged;
            }
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!invalidated && prepareError == null)
                {
                    Prepare();
                }
            }, DispatcherPriority.Background);
        };
        item.Unloaded += (_, _) =>
        {
            ParentClosed();
            menu.Closed -= Closed;
            if (!handedToWindows && origin != null)
            {
                origin.List.SelectionChanged -= SelectionChanged;
            }
        };
        timer.Tick += (_, _) => Open(false);
        item.MouseEnter += (_, _) =>
        {
            hovering = true;
            timer.Start();
        };
        item.MouseLeave += (_, _) =>
        {
            hovering = false;
            timer.Stop();
        };
        item.Click += (_, _) => Open(true);
        item.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Right)
            {
                e.Handled = true;
                Open(true);
            }
        };
        menu.Items.Add(item);
    }

    private void RecordSlowNativeMenu(string path, ShellMenu.Preparation duration)
    {
        if (duration.Total < 300)
        {
            return;
        }

        try
        {
            File.AppendAllText(Path.Combine(App.Store.Root, "native-menu.log"), $"{DateTimeOffset.Now:O} 准备={duration.Total}毫秒，解析={duration.Parse}，绑定={duration.Bind}，获取菜单处理器={duration.Handler}，生成菜单项={duration.Items}，路径={path}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Copy(bool cut)
    {
        if (Current == null)
        {
            return;
        }

        var entries = Current.Selected;
        if (entries.Any(x => x.IsVirtual))
        {
            SetStatus("特殊位置请使用系统原生菜单复制或移动");
            return;
        }

        var files = new System.Collections.Specialized.StringCollection();
        files.AddRange(entries.Select(x => x.Location).ToArray());
        if (files.Count == 0)
        {
            return;
        }

        var data = new DataObject();
        data.SetFileDropList(files);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        Clipboard.SetDataObject(data, true);
        FileIconImage.SetCutPaths(cut ? entries.Select(entry => entry.Location) : [], Native.GetClipboardSequenceNumber());
        SetStatus($"已{(cut ? "剪切" : "复制")} {files.Count} 个项目");
    }

    private void Paste()
    {
        if (!Clipboard.ContainsFileDropList())
        {
            return;
        }

        bool move = false;
        if (Clipboard.GetData("Preferred DropEffect")is MemoryStream stream)
        {
            move = stream.ToArray().FirstOrDefault() == 2;
        }

        _ = Transfer(Clipboard.GetFileDropList().Cast<string>().ToArray(), CurrentLocation, move, Native.GetClipboardSequenceNumber());
    }

    private async Task Transfer(string[] paths, string destination, bool move, uint? clipboardSequence = null)
    {
        if (!Directory.Exists(destination))
        {
            SetStatus("目标位置请使用系统原生菜单进行文件操作");
            return;
        }

        if (paths.Any(x => Directory.Exists(x) && Locations.IsWithin(destination, x)))
        {
            SetStatus("不能把文件夹放入自身或其子目录");
            return;
        }

        var origin = Current;
        var completedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool transferIncomplete = false;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(App.Lifetime.Token);
        destination = Locations.Normalize(destination);
        string[] sources = move ? FileOperations.MoveSources(paths, destination) : paths;
        using var progressWindow = new FastTransferWindow(this, move ? "移动" : "复制", sources, destination, cancellation);
        try
        {
            var undo = await FileOperations.Execute(new WindowInteropHelper(this).Handle, move ? "move" : "copy", paths, destination, completedPaths: completedPaths, report: FileOperationStatus(origin, move ? "移动" : "复制"), transferIncomplete: value => transferIncomplete = value, fast: progressWindow.Progress);
            if (undo.Count > 0)
            {
                FileOperations.Undo.Add(undo);
            }

            if (move && !transferIncomplete && clipboardSequence == Native.GetClipboardSequenceNumber())
            {
                Clipboard.Clear();
            }

            if (Current == origin)
            {
                if (move && origin != null && !Locations.Same(origin.Location, destination))
                {
                    Refresh();
                }
                SetStatus(transferIncomplete
                    ? "部分项目未完成，请核对源目录和目标目录" + (progressWindow.Progress.Detail is { } detail ? " · " + detail : "")
                    : "文件操作结束；Ctrl+Z 撤销未覆盖的项目，覆盖或目录合并不进入应用撤销记录");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("文件操作已取消" + (progressWindow.Progress.Detail is { } detail ? " · " + detail : ""));
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
        finally
        {
            // 目录合并也可能报告子孙项目，列表里只选中目标目录的直接子项。
            completedPaths.RemoveWhere(path => !string.Equals(Path.GetDirectoryName(path), destination, StringComparison.OrdinalIgnoreCase));
            if (completedPaths.Count > 0)
            {
                if (App.PendingTransferSelections.TryGetValue(destination, out var previous))
                {
                    completedPaths.UnionWith(previous);
                }
                App.PendingTransferSelections[destination] = completedPaths;
                var targetWindow = App.Browsers.FirstOrDefault(window => window.IsActive && window.Current is { } tab && Locations.Same(tab.Location, destination));
                targetWindow ??= Current is { } current && Locations.Same(current.Location, destination) ? this : null;
                targetWindow?.Refresh();
            }
        }
    }

    private async void Rename()
    {
        if (Current is not { } tab || tab.Selected.FirstOrDefault() is not { } entry)
        {
            return;
        }

        if (entry.IsVirtual)
        {
            SetStatus("特殊位置请使用系统原生菜单重命名");
            return;
        }

        var navigation = tab.Loading;
        string? name = Dialogs.Input(this, "重命名", "新名称", entry.Name);
        if (string.IsNullOrWhiteSpace(name) || name == entry.Name)
        {
            return;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
        {
            SetStatus("文件名包含无效字符");
            return;
        }

        try
        {
            var undo = await FileOperations.Execute(new WindowInteropHelper(this).Handle, "rename", [entry.Location], newName: name, report: FileOperationStatus(tab, "重命名"));
            if (undo.Count > 0)
            {
                FileOperations.Undo.Add(undo);
            }

            if (ReferenceEquals(navigation, tab.Loading))
            {
                tab.OperationSelection = undo.LastOrDefault() is { } result ? (navigation, result.Destination) : null;
                if (Current == tab)
                {
                    Refresh();
                }
            }
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
    }

    private readonly Dictionary<string, int> deletingLocations = new(StringComparer.OrdinalIgnoreCase);

    private Action<bool> FileOperationStatus(BrowserTab? tab, string activity)
    {
        string? location = tab?.Location;
        return running => _ = Dispatcher.InvokeAsync(() =>
        {
            if (Current == tab && Current?.Location == location)
            {
                SetStatus(running ? "正在" + activity : activity + "等待执行");
            }
        });
    }

    private async void DeleteRecycled(BrowserTab tab, FileEntry[] entries)
    {
        if (!Locations.Same(tab.Location, Locations.RecycleBin) || entries.Length == 0 || entries.Any(entry => entry.RecycleIdentity == null))
        {
            return;
        }

        string message = $"确定永久删除选中的 {entries.Length} 个项目吗？删除后无法从回收站还原。";
        if (!Dialogs.Confirm(this, "永久删除", message, "永久删除"))
        {
            return;
        }

        try
        {
            await FileOperations.Execute(new WindowInteropHelper(this).Handle, "purge", entries.Select(entry => entry.RecycleIdentity!).ToArray(), report: FileOperationStatus(tab, "永久删除"));
        }
        catch (OperationCanceledException)
        {
            SetStatus("已取消永久删除");
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
        finally
        {
            if (Current == tab && Locations.Same(tab.Location, Locations.RecycleBin))
            {
                await RefreshDirectory(tab, false);
            }
        }
    }

    private static bool CanDeletePermanently(FileEntry entry) => !entry.IsVirtual && Path.IsPathFullyQualified(entry.Location)
        && !string.Equals(entry.Location.TrimEnd('\\', '/'), Path.GetPathRoot(entry.Location)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Delete() => _ = DeleteSelected(ModifierKeys.None);

    internal Task DeleteSelected(ModifierKeys modifiers, bool isRepeat = false)
    {
        bool permanently = modifiers == ModifierKeys.Shift;
        if (Current is not { } tab || modifiers.HasFlag(ModifierKeys.Shift) && (!permanently || isRepeat))
        {
            return Task.CompletedTask;
        }

        return DeleteSelection(tab, tab.Selected, permanently);
    }

    private async Task DeleteSelection(BrowserTab tab, FileEntry[] entries, bool permanently = false)
    {
        if (entries.Length == 0)
        {
            return;
        }
        if (Locations.Same(tab.Location, Locations.RecycleBin))
        {
            DeleteRecycled(tab, entries);
            return;
        }
        if (entries.Any(entry => entry.IsVirtual))
        {
            SetStatus("特殊设备请使用系统原生菜单删除或还原");
            return;
        }

        var paths = entries.Select(entry => entry.Location).ToArray();
        string action = permanently ? "彻底删除" : "删除";
        if (permanently)
        {
            if (!entries.All(CanDeletePermanently))
            {
                SetStatus("请选择要彻底删除的普通文件或文件夹");
                return;
            }

            string selection = paths.Length == 1 ? $"以下项目吗？\n{paths[0]}" : $"选中的 {paths.Length:N0} 个项目吗？";
            if (!Dialogs.Confirm(this, action, $"确定彻底删除{selection}\n删除后无法从回收站还原。", action))
            {
                return;
            }
        }

        var batch = new DeleteBatch(paths);
        var navigation = tab.Loading;
        string location = tab.Location;
        deletingLocations[location] = deletingLocations.GetValueOrDefault(location) + 1;
        string summary;
        try
        {
            try
            {
                await FileOperations.Execute(new WindowInteropHelper(this).Handle, permanently ? "delete-permanent" : "delete", paths,
                    deletion: batch, report: FileOperationStatus(tab, $"{action} {paths.Length:N0} 个项目"));
            }
            catch (Exception ex)
            {
                batch.Finish(ex.HResult, true);
                App.Store.Log(ex, action + " " + location);
            }
            if (batch.Undo.Count > 0)
            {
                FileOperations.Undo.Add(batch.Undo);
            }
            summary = batch.Summary();
            string details = string.Join(Environment.NewLine, batch.Problems());
            if (details.Length > 0)
            {
                await Task.Run(() => App.Store.Log(new IOException(details), summary));
                summary += " · 详情见 errors.log";
            }
        }
        finally
        {
            if (--deletingLocations[location] == 0)
            {
                deletingLocations.Remove(location);
            }
        }

        if (Current == tab && ReferenceEquals(navigation, tab.Loading))
        {
            tab.DeleteSummary = summary;
            Refresh();
            SetStatus(summary);
        }
        else if (Current is { } visible && Locations.Same(visible.Location, location) && !visible.IsSearch)
        {
            Refresh();
        }
    }

    private async void NewItem()
    {
        if (Current is not { } tab)
        {
            return;
        }
        var navigation = tab.Loading;
        string destination = tab.Location;
        if (!Directory.Exists(destination))
        {
            SetStatus("请在普通目录中新建项目");
            return;
        }

        if (Dialogs.NewEntry(this) is not { } entry)
        {
            return;
        }

        try
        {
            var undo = await FileOperations.Execute(new WindowInteropHelper(this).Handle, entry.IsFolder ? "folder" : "file", [], destination, entry.Name, report: FileOperationStatus(tab, "新建"));
            if (undo.Count > 0)
            {
                FileOperations.Undo.Add(undo);
            }

            if (ReferenceEquals(navigation, tab.Loading))
            {
                tab.OperationSelection = undo.LastOrDefault() is { } result ? (navigation, result.Destination) : null;
                if (Current == tab)
                {
                    Refresh();
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (Current == tab)
            {
                SetStatus("已取消新建");
            }
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
    }

    private async void Undo()
    {
        if (FileOperations.UndoRunning)
        {
            SetStatus("正在撤销上一笔操作");
            return;
        }

        int index = FileOperations.Undo.Count - 1;
        if (index < 0)
        {
            SetStatus("当前没有可以撤销的操作；已删除项目也可从回收站还原");
            return;
        }

        var operations = FileOperations.Undo[index];
        FileOperations.Undo.RemoveAt(index);
        FileOperations.UndoRunning = true;
        try
        {
            foreach (var record in operations.AsEnumerable().Reverse().ToArray())
            {
                if (record.Operation == "copy")
                {
                    await FileOperations.Execute(new WindowInteropHelper(this).Handle, "delete", [record.Destination], canStart: record.CanUndo);
                }
                else
                {
                    string? parent = Path.GetDirectoryName(record.Source);
                    if (parent == null)
                    {
                        throw new IOException("无法确定原始位置");
                    }

                    await FileOperations.Execute(new WindowInteropHelper(this).Handle, "move", [record.Destination], parent, Path.GetFileName(record.Source));
                }

                operations.Remove(record);
            }

            Refresh();
            SetStatus("撤销完成");
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
        finally
        {
            if (operations.Count > 0)
            {
                FileOperations.Undo.Insert(index, operations);
            }
            FileOperations.UndoRunning = false;
        }
    }

    private async Task OpenZipEntry(FileEntry entry)
    {
        try
        {
            string directory = Path.Combine(App.Store.Root, "preview-cache", Guid.NewGuid().ToString("N"));
            string output = await Task.Run(() => FileCatalog.ExtractForOpen(entry.Location, directory, App.Lifetime.Token));
            ShellAccess.OpenFile(output);
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
    }
}
