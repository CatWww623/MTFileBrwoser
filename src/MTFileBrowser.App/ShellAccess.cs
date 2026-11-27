using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MTFileBrowser.App;
internal static class ShellAccess
{
    private static readonly BlockingCollection<Action> queue = StartQueue("系统位置访问线程");
    private static readonly Lazy<BlockingCollection<Action>> explorerQueue = new(() => StartQueue("资源管理器交接线程"));

    private static BlockingCollection<Action> StartQueue(string name)
    {
        var work = new BlockingCollection<Action>();
        var thread = new Thread(() =>
        {
            foreach (var action in work.GetConsumingEnumerable())
            {
                action();
            }
        })
        {
            IsBackground = true,
            Name = name
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return work;
    }

    internal static Task<T> Run<T>(Func<T> action) => Run(action, queue);
    internal static Task<T> RunExplorer<T>(Func<T> action) => Run(action, explorerQueue.Value);

    private static Task<T> Run<T>(Func<T> action, BlockingCollection<Action> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Add(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    internal static async Task<List<FileEntry>> Read(string location, bool hidden, CancellationToken token, IntPtr owner = default)
    {
        location = Locations.Normalize(location);
        return await NetworkAccess.Read(location, owner, token, async () =>
        {
            try
            {
                var reading = ReadLocation(location, hidden, token);
                return Locations.IsLinuxShare(location) ? await reading.WaitAsync(TimeSpan.FromSeconds(15), token) : await reading.WaitAsync(token);
            }
            catch (TimeoutException)
            {
                throw new IOException("Linux发行版暂未响应。请确认发行版或Docker已启动后重试；也可以返回Linux入口选择其他发行版。");
            }
        });
    }

    private static async Task<List<FileEntry>> ReadLocation(string location, bool hidden, CancellationToken token)
    {
        if (Locations.IsLinuxShare(location) && !await LinuxAccess.IsRunning(location, token))
        {
            throw new IOException("Linux发行版“" + Locations.NetworkParts(location)[1] + "”目前未运行。请先启动该发行版或Docker Desktop，再重新打开；Linux入口仍可查看已注册的发行版。");
        }

        if (Locations.IsServerRoot(location))
        {
            return await Task.Run(() => NetworkAccess.ReadServer(location, token), token);
        }

        if (Locations.IsZip(location))
        {
            return await Task.Run(() => FileCatalog.ReadZip(location, token), token);
        }

        if (!Locations.IsShell(location) && !Locations.IsLinuxShare(location))
        {
            return await Task.Run(() => FileCatalog.ReadDirectory(location, hidden, token), token);
        }

        return await Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var result = new List<FileEntry>();
            object? shellObject = null;
            object? folderObject = null;
            object? itemsObject = null;
            bool recycleBin = Locations.Same(location, Locations.RecycleBin);
            bool computer = Locations.Same(location, Locations.Computer);
            try
            {
                dynamic shell = shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                string? networkShortcuts = computer ? NetworkShortcuts(shell) : null;
                dynamic folder = folderObject = shell.NameSpace(location);
                if (folderObject == null)
                {
                    throw new IOException("系统位置不可用，设备可能已断开");
                }

                dynamic items = itemsObject = folder.Items();
                int count = items.Count;
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    object? itemObject = null;
                    try
                    {
                        dynamic item = itemObject = items.Item(i);
                        string name = item.Name;
                        string path = item.Path;
                        bool isFolder = item.IsFolder;
                        if (!Path.IsPathFullyQualified(path) && !Locations.IsShell(path))
                        {
                            path = "shell:" + path;
                        }

                        long size = 0;
                        DateTime modified = default;
                        try
                        {
                            object? rawSize = item.ExtendedProperty("System.Size");
                            size = rawSize == null ? 0 : Math.Max(0, Convert.ToInt64(rawSize));
                            modified = Convert.ToDateTime(item.ModifyDate);
                            if (modified == DateTime.FromOADate(0))
                            {
                                modified = default;
                            }
                        }
                        catch
                        {
                        }

                        bool drive = computer && MainWindow.DriveLetter(path) != null;
                        bool network = computer && !drive && (Locations.IsNetwork(path) || networkShortcuts != null && Path.IsPathFullyQualified(path) && Locations.IsWithin(path, networkShortcuts));
                        long? capacity = null;
                        if (drive)
                        {
                            try
                            {
                                object? total = item.ExtendedProperty("System.Capacity");
                                object? free = item.ExtendedProperty("System.FreeSpace");
                                if (total != null && free != null && Convert.ToInt64(total) > 0)
                                {
                                    capacity = Convert.ToInt64(total);
                                    size = Math.Clamp(Convert.ToInt64(free), 0, capacity.Value);
                                }
                            }
                            catch
                            {
                            }
                        }

                        string? iconLocation = null;
                        if (computer && !network && !drive)
                        {
                            try
                            {
                                if (item.ExtendedProperty("System.NamespaceCLSID") is byte[] { Length: 16 } identity)
                                {
                                    iconLocation = "shell:::" + new Guid(identity).ToString("B");
                                }
                            }
                            catch
                            {
                            }
                        }

                        string kind = drive ? "驱动器" : network ? "网络位置" : "系统位置";
                        string? browseTarget = network && isFolder ? ResolveNetworkFolderTarget(path) : null;
                        result.Add(new FileEntry(name, Locations.Normalize(path), isFolder, size, modified, kind, true, capacity, iconLocation, browseTarget) { RecycleIdentity = recycleBin ? RecycleItem.Capture(itemObject!) : null, DeletedAtUtc = recycleBin ? RecycleItem.ReadDeletedAtUtc(itemObject!) : null });
                    }
                    finally
                    {
                        Release(itemObject);
                    }
                }
            }
            finally
            {
                Release(itemsObject);
                Release(folderObject);
                Release(shellObject);
            }

            if (computer)
            {
                var known = result.Select(entry => entry.Location).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (known.Add(drive.Name))
                    {
                        result.Add(new FileEntry(drive.Name, drive.Name, true, Kind: "驱动器", IsVirtual: true));
                    }
                }

                ShellRouting.RecognizeDeviceFolders(result);
                return result.DistinctBy(entry => entry.Location, StringComparer.OrdinalIgnoreCase).ToList();
            }

            return result;
        });
    }

    private static string? ResolveNetworkFolderTarget(string path)
    {
        if (Locations.IsNetwork(path))
        {
            return Locations.Normalize(path);
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return null;
        }

        string link = string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase) ? path : Path.Combine(path, "target.lnk");
        if (!File.Exists(link))
        {
            return null;
        }

        object? automation = null;
        object? shortcut = null;
        try
        {
            dynamic shell = automation = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic item = shortcut = shell.CreateShortcut(link);
            string target = item.TargetPath;
            return Locations.IsNetwork(target) || Path.IsPathFullyQualified(target) && MainWindow.DriveLetter(Path.GetPathRoot(target) ?? "") != null ? Locations.Normalize(target) : null;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            Release(shortcut);
            Release(automation);
        }
    }

    private static string? NetworkShortcuts(object shellObject)
    {
        object? folderObject = null;
        object? self = null;
        try
        {
            dynamic shell = shellObject;
            dynamic folder = folderObject = shell.NameSpace(19);
            if (folderObject != null)
            {
                dynamic item = self = folder.Self;
                return (string)item.Path;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            Release(self);
            Release(folderObject);
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return appData.Length == 0 ? null : Path.Combine(appData, "Microsoft", "Windows", "Network Shortcuts");
    }

    internal static Task OpenComputerItem(FileEntry entry) => Run(() =>
    {
        object? shellObject = null;
        object? folderObject = null;
        object? itemsObject = null;
        try
        {
            dynamic shell = shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic folder = folderObject = shell.NameSpace(Locations.Computer);
            dynamic items = itemsObject = folder.Items();
            int count = items.Count;
            for (int index = 0; index < count; index++)
            {
                object? itemObject = null;
                try
                {
                    dynamic item = itemObject = items.Item(index);
                    string name = item.Name;
                    string path = item.Path;
                    if (name == entry.Name && Locations.Same(path, entry.Location))
                    {
                        item.InvokeVerb();
                        return true;
                    }
                }
                finally
                {
                    Release(itemObject);
                }
            }

            throw new IOException("无法打开此电脑中的项目：" + entry.Name);
        }
        finally
        {
            Release(itemsObject);
            Release(folderObject);
            Release(shellObject);
        }
    });

    internal static Task<string?> DisplayName(string location) => Run<string?>(() =>
    {
        object? shellObject = null;
        object? folderObject = null;
        object? self = null;
        try
        {
            dynamic shell = shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic folder = folderObject = shell.NameSpace(location);
            if (folderObject == null)
            {
                return null;
            }

            dynamic item = self = folder.Self;
            return (string)item.Name;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Release(self);
            Release(folderObject);
            Release(shellObject);
        }
    });

    internal static Task Invoke(string location, string verb = "") => Run(() =>
    {
        object? shellObject = null;
        object? folderObject = null;
        object? itemObject = null;
        try
        {
            dynamic shell = shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            string? parent = Path.GetDirectoryName(location);
            if (parent == null)
            {
                throw new IOException("无法确定该项目的父位置，请通过原生菜单操作");
            }

            dynamic folder = folderObject = shell.NameSpace(parent);
            dynamic item = itemObject = folder.ParseName(Path.GetFileName(location));
            if (itemObject == null)
            {
                throw new IOException("该项目已不可用");
            }

            item.InvokeVerb(verb);
            return true;
        }
        finally
        {
            Release(itemObject);
            Release(folderObject);
            Release(shellObject);
        }
    });
    internal static void OpenFile(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    internal static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value))
        {
            Marshal.FinalReleaseComObject(value);
        }
    }
}
