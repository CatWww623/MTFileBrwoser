using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace MTFileBrowser.App;

internal static class NativeExplorer
{
    private const string WindowProperty = "MTFileBrowser.NativeExplorerWindow";
    private const string BootstrapPrefix = "mtf-native-explorer-";
    private const uint BrowseInThisWindow = 1;
    private const uint UseClassKey = 0x3, UseIdList = 0x4, WaitForExecute = 0x100, NoErrorDialog = 0x400;
    private const string WindowsFolderDelegate = "{11dbb47c-a525-400b-9e80-a54615a090c0}";
    private static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly string BootstrapEvent = @"Local\MTFileBrowser.NativeExplorer." + WindowsIdentity.GetCurrent().User!.Value;
    private static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetProp(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        internal int Size;
        internal uint Mask;
        internal IntPtr Window;
        internal string Verb, File;
        internal IntPtr Parameters, Directory;
        internal int Show;
        internal IntPtr Instance, IdList, ClassName, ClassKey;
        internal uint HotKey;
        internal IntPtr Icon, Process;
    }

    internal static bool IsOwnedWindow(IntPtr window) => GetProp(window, WindowProperty) != IntPtr.Zero;

    internal static bool IsBootstrapLocation(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return name.StartsWith(BootstrapPrefix, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name.AsSpan(BootstrapPrefix.Length), "N", out _)
            && string.Equals(Path.GetDirectoryName(path.TrimEnd('\\', '/')), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool BootstrapPending
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(BootstrapEvent, out var pending))
            {
                return false;
            }
            pending.Dispose();
            return true;
        }
    }

    internal static void Browse(string target)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(target, IntPtr.Zero, out var pidl, 0, out _));
        try
        {
            // Shell requests can arrive in different MTF processes. Select or open the shared window once at a time.
            using var navigation = new Mutex(false, BootstrapEvent + ".Navigation");
            try
            {
                if (!navigation.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    throw new IOException("资源管理器仍在处理上一次原生导航，请稍后重试。");
                }
            }
            catch (AbandonedMutexException) { }
            try
            {
                bool controlPanel = ShellRouting.IsControlPanel(target);
                if (!TryNavigate(null, target, pidl, activateOnly: controlPanel)
                    && !(controlPanel && TryOpenWithWindowsFolderVerb(target, pidl)))
                {
                    OpenWindow(target, pidl);
                }
            }
            finally
            {
                navigation.ReleaseMutex();
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static bool TryOpenWithWindowsFolderVerb(string target, IntPtr pidl)
    {
        // Pick the native Folder handler for this call, without rewriting the interactive Folder verbs.
        string path = @"Software\MTFileBrowser\NativeOpen." + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            using (var temporary = Registry.CurrentUser.CreateSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
            {
                created = true;
                using var command = temporary.CreateSubKey(@"shell\open\command", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
                command.SetValue("DelegateExecute", WindowsFolderDelegate);
            }
            using var key = Registry.CurrentUser.OpenSubKey(path);
            if (key == null) return false;
            var info = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(), Mask = UseClassKey | UseIdList | WaitForExecute | NoErrorDialog,
                Verb = "open", File = target, IdList = pidl, ClassKey = key.Handle.DangerousGetHandle(), Show = 1
            };
            return ShellExecuteEx(ref info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            if (created)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }
    }

    private static void OpenWindow(string target, IntPtr pidl)
    {
        string folder = Path.Combine(Path.GetTempPath(), BootstrapPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // BrowseObject's new-window mode can invoke the intercepted Folder verb.
            using var pending = new EventWaitHandle(false, EventResetMode.ManualReset, BootstrapEvent);
            using var launcher = Process.Start(new ProcessStartInfo(Explorer) { Arguments = $"/separate,\"{folder}\"", UseShellExecute = false });
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(7))
            {
                if (TryNavigate(folder, target, pidl))
                {
                    return;
                }
                Thread.Sleep(75);
            }
            throw new IOException("Windows 没有打开用于导航的资源管理器窗口。");
        }
        finally
        {
            try { Directory.Delete(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool TryNavigate(string? folder, string target, IntPtr pidl, bool activateOnly = false)
    {
        object? shell = null;
        object? windows = null;
        try
        {
            dynamic application = shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
            dynamic list = windows = application.Windows();
            int count = list.Count;
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                object? document = null;
                object? current = null;
                object? self = null;
                IntPtr pointer = IntPtr.Zero;
                bool matched = false;
                try
                {
                    dynamic window = item = list.Item(i);
                    if (item == null || !string.Equals((string)window.FullName, Explorer, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var hwnd = new IntPtr(Convert.ToInt64(window.HWND));
                    if (folder == null && !activateOnly && !IsOwnedWindow(hwnd))
                    {
                        continue;
                    }
                    string? path = null;
                    if (folder != null || activateOnly || !(bool)window.Busy)
                    {
                        dynamic view = document = window.Document;
                        dynamic currentFolder = current = view.Folder;
                        dynamic currentItem = self = currentFolder.Self;
                        path = currentItem.Path;
                        if (folder == null ? !ShellRouting.UseNative(path, folderView: true) && !IsBootstrapLocation(path)
                            : !string.Equals(path, folder, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    if (folder == null && path != null && string.Equals(ShellRouting.NativeTarget(path), target, StringComparison.OrdinalIgnoreCase))
                    {
                        Activate(hwnd);
                        return true;
                    }
                    if (activateOnly) continue;

                    matched = true;
                    var service = TopLevelBrowser;
                    var iid = typeof(IShellSelectionBrowser).GUID;
                    Marshal.ThrowExceptionForHR(((IShellSelectionProvider)item).QueryService(ref service, ref iid, out pointer));
                    if (!SetProp(hwnd, WindowProperty, new IntPtr(1)))
                    {
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    }
                    var browser = (IShellSelectionBrowser)Marshal.GetTypedObjectForIUnknown(pointer, typeof(IShellSelectionBrowser));
                    try { Marshal.ThrowExceptionForHR(browser.BrowseObject(pidl, BrowseInThisWindow)); }
                    finally { Release(browser); }
                    Activate(hwnd);
                    return true;
                }
                catch (Exception ex) when (!matched && ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    // ShellWindows can contain windows that are still starting or closing.
                }
                finally
                {
                    if (pointer != IntPtr.Zero) Marshal.Release(pointer);
                    Release(self);
                    Release(current);
                    Release(document);
                    Release(item);
                }
            }
            return false;
        }
        finally
        {
            Release(windows);
            Release(shell);
        }
    }

    private static void Activate(IntPtr window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        Native.SetForegroundWindow(window);
    }

    private static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}
