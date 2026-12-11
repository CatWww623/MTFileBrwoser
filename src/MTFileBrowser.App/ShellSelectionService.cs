using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;

// Windows 目录窗口登记及文件选择协议；不创建或嵌入原生资源管理器窗口。
internal sealed class ShellSelectionService : IDisposable
{
    private readonly BrowserApplication app;
    private readonly Dictionary<BrowserTab, ShellSelectionBridge> views = [];
    private readonly DispatcherTimer desktopWatch;
    private IShellWindowsRegistration? windows;
    private uint desktopProcess;
    private long retryAt;
    private int retryDelay;
    private bool updating;
    internal static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    internal ShellSelectionService(BrowserApplication app)
    {
        this.app = app;
        desktopWatch = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        desktopWatch.Tick += (_, _) => CheckDesktop();
        desktopWatch.Start();
    }

    private static uint DesktopProcess()
    {
        var shell = GetShellWindow();
        return shell != IntPtr.Zero && GetWindowThreadProcessId(shell, out uint process) != 0 ? process : 0;
    }

    internal void CheckDesktop()
    {
        if (!app.Settings.TakeoverEnabled || app.Stopping) return;
        if (DesktopProcess() != desktopProcess || retryAt != 0 && Environment.TickCount64 >= retryAt)
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, Update);
        }
    }

    internal void Update()
    {
        if (updating)
        {
            return;
        }

        updating = true;
        try
        {
            if (!app.Settings.TakeoverEnabled || app.Stopping)
            {
                ClearRegistration(revoke: desktopProcess == DesktopProcess());
                retryAt = 0;
                return;
            }

            uint currentDesktop = DesktopProcess();
            if (currentDesktop != desktopProcess)
            {
                if (desktopProcess != 0)
                {
                    ClearRegistration(revoke: false);
                    app.LogHandoff([$"{DateTimeOffset.Now:O} 桌面 Explorer 已更换：{desktopProcess} → {currentDesktop}"]);
                }
                desktopProcess = currentDesktop;
                retryAt = 0;
                retryDelay = 0;
            }

            if (desktopProcess == 0 || retryAt != 0 && Environment.TickCount64 < retryAt) return;

            var wanted = app.Browsers.SelectMany(owner => owner.AllTabs.Where(tab => tab.List.ItemsSource != null && !tab.IsSearch && !Locations.IsZip(tab.Location)).Select(tab => (Owner: owner, Tab: tab))).ToArray();
            foreach (var entry in views.ToArray())
            {
                if (!wanted.Any(value => value.Tab == entry.Key && value.Owner == entry.Value.Owner && Locations.Same(value.Tab.Location, entry.Value.Location)))
                {
                    entry.Value.Dispose();
                    views.Remove(entry.Key);
                }
            }

            foreach (var pair in wanted)
            {
                if (!views.ContainsKey(pair.Tab))
                {
                    windows ??= (IShellWindowsRegistration)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
                    try
                    {
                        var bridge = new ShellSelectionBridge(app, pair.Owner, pair.Tab, windows);
                        views.Add(pair.Tab, bridge);
                    }
                    catch (Exception ex) when (!ConnectionLost(ex))
                    {
                        app.Store.Log(ex, "登记目录视图 " + pair.Tab.Location);
                    }
                }
            }

            if (retryAt != 0)
            {
                app.LogHandoff([$"{DateTimeOffset.Now:O} Explorer 连接已恢复，已登记 {views.Count} 个标签"]);
                retryAt = 0;
            }
            retryDelay = 0;
        }
        catch (Exception ex)
        {
            app.Store.Log(ex, "登记系统文件定位视图");
            app.LogHandoff([$"{DateTimeOffset.Now:O} 主流程视图登记失败：{ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"]);
            if (ConnectionLost(ex) || windows == null)
            {
                ClearRegistration(revoke: false);
                retryDelay = retryDelay == 0 ? 1000 : Math.Min(10000, retryDelay * 2);
                retryAt = Environment.TickCount64 + retryDelay;
            }
        }
        finally
        {
            updating = false;
        }
    }

    internal static bool ConnectionLost(Exception ex) => ex.HResult is unchecked((int)0x800706BA) or unchecked((int)0x800706BE)
        or unchecked((int)0x800706BF) or unchecked((int)0x80010108) or unchecked((int)0x800401FD);

    public void Dispose()
    {
        desktopWatch.Stop();
        ClearRegistration(revoke: desktopProcess == DesktopProcess());
    }

    private void ClearRegistration(bool revoke)
    {
        foreach (var bridge in views.Values)
        {
            bridge.Dispose(revoke);
        }

        views.Clear();
        if (windows != null)
        {
            Marshal.ReleaseComObject(windows);
            windows = null;
        }
    }
}

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindowsRegistration
{
    int Count { get; }
    [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
    [return: MarshalAs(UnmanagedType.IUnknown)] object NewEnum();
    void Register([MarshalAs(UnmanagedType.IDispatch)] object view, int hwnd, int kind, out int cookie);
    void RegisterPending(int thread, [In, MarshalAs(UnmanagedType.Struct)] ref object location, [In, MarshalAs(UnmanagedType.Struct)] ref object root, int kind, out int cookie);
    void Revoke(int cookie);
}

[ComVisible(true), Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellSelectionProvider
{
    [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr result);
}

[ComVisible(true), Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellSelectionBrowser
{
    [PreserveSig] int GetWindow(out IntPtr hwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    [PreserveSig] int InsertMenusSB(IntPtr menu, IntPtr widths);
    [PreserveSig] int SetMenuSB(IntPtr menu, IntPtr oleMenu, IntPtr active);
    [PreserveSig] int RemoveMenusSB(IntPtr menu);
    [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool enable);
    [PreserveSig] int TranslateAcceleratorSB(IntPtr message, ushort id);
    [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
    [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
    [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
    [PreserveSig] int SendControlMsg(uint id, uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);
    [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellSelectionView view);
    [PreserveSig] int OnViewWindowActive([MarshalAs(UnmanagedType.Interface)] IShellSelectionView view);
    [PreserveSig] int SetToolbarItems(IntPtr buttons, uint count, uint flags);
}

[ComVisible(true), Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellSelectionView
{
    [PreserveSig] int GetWindow(out IntPtr hwnd);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    [PreserveSig] int TranslateAccelerator(IntPtr message);
    [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool enable);
    [PreserveSig] int UIActivate(uint state);
    [PreserveSig] int Refresh();
    [PreserveSig] int CreateViewWindow(IntPtr previous, IntPtr settings, IntPtr browser, IntPtr bounds, out IntPtr hwnd);
    [PreserveSig] int DestroyViewWindow();
    [PreserveSig] int GetCurrentInfo(IntPtr settings);
    [PreserveSig] int AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr data);
    [PreserveSig] int SaveViewState();
    [PreserveSig] int SelectItem(IntPtr pidl, uint flags);
    [PreserveSig] int GetItemObject(uint item, ref Guid iid, out IntPtr result);
}

// IWebBrowserApp 的系统虚表顺序包含继承自 IWebBrowser 的成员。
[ComVisible(true), Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellBrowserApplication
{
    [PreserveSig] int GetTypeInfoCount(out uint count);
    [PreserveSig] int GetTypeInfo(uint index, uint locale, out IntPtr info);
    [PreserveSig] int GetIDsOfNames(ref Guid reserved, IntPtr names, uint count, uint locale, IntPtr ids);
    [PreserveSig] int Invoke(int id, ref Guid reserved, uint locale, ushort flags, IntPtr parameters, IntPtr result, IntPtr exception, IntPtr argumentError);
    [PreserveSig] int GoBack();
    [PreserveSig] int GoForward();
    [PreserveSig] int GoHome();
    [PreserveSig] int GoSearch();
    [PreserveSig] int Navigate([MarshalAs(UnmanagedType.BStr)] string url, ref object flags, ref object frame, ref object post, ref object headers);
    [PreserveSig] int Refresh();
    [PreserveSig] int Refresh2(ref object level);
    [PreserveSig] int Stop();
    [PreserveSig] int GetApplication([MarshalAs(UnmanagedType.IDispatch)] out object application);
    [PreserveSig] int GetParent([MarshalAs(UnmanagedType.IDispatch)] out object parent);
    [PreserveSig] int GetContainer([MarshalAs(UnmanagedType.IDispatch)] out object container);
    [PreserveSig] int GetDocument([MarshalAs(UnmanagedType.IDispatch)] out object? document);
    [PreserveSig] int GetTopLevelContainer([MarshalAs(UnmanagedType.VariantBool)] out bool top);
    [PreserveSig] int GetBrowserType([MarshalAs(UnmanagedType.BStr)] out string type);
    [PreserveSig] int GetLeft(out int value);
    [PreserveSig] int PutLeft(int value);
    [PreserveSig] int GetTop(out int value);
    [PreserveSig] int PutTop(int value);
    [PreserveSig] int GetWidth(out int value);
    [PreserveSig] int PutWidth(int value);
    [PreserveSig] int GetHeight(out int value);
    [PreserveSig] int PutHeight(int value);
    [PreserveSig] int GetLocationName([MarshalAs(UnmanagedType.BStr)] out string name);
    [PreserveSig] int GetLocationURL([MarshalAs(UnmanagedType.BStr)] out string url);
    [PreserveSig] int GetBusy([MarshalAs(UnmanagedType.VariantBool)] out bool busy);
    [PreserveSig] int Quit();
    [PreserveSig] int ClientToWindow(ref int width, ref int height);
    [PreserveSig] int PutProperty([MarshalAs(UnmanagedType.BStr)] string name, object value);
    [PreserveSig] int GetProperty([MarshalAs(UnmanagedType.BStr)] string name, out object? value);
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string name);
    [PreserveSig] int GetHWND(out IntPtr hwnd);
    [PreserveSig] int GetFullName([MarshalAs(UnmanagedType.BStr)] out string name);
    [PreserveSig] int GetPath([MarshalAs(UnmanagedType.BStr)] out string path);
    [PreserveSig] int GetVisible([MarshalAs(UnmanagedType.VariantBool)] out bool visible);
    [PreserveSig] int PutVisible([MarshalAs(UnmanagedType.VariantBool)] bool visible);
    [PreserveSig] int GetStatusBar([MarshalAs(UnmanagedType.VariantBool)] out bool visible);
    [PreserveSig] int PutStatusBar([MarshalAs(UnmanagedType.VariantBool)] bool visible);
    [PreserveSig] int GetStatusText([MarshalAs(UnmanagedType.BStr)] out string text);
    [PreserveSig] int PutStatusText([MarshalAs(UnmanagedType.BStr)] string text);
    [PreserveSig] int GetToolBar(out int toolbar);
    [PreserveSig] int PutToolBar(int toolbar);
    [PreserveSig] int GetMenuBar([MarshalAs(UnmanagedType.VariantBool)] out bool visible);
    [PreserveSig] int PutMenuBar([MarshalAs(UnmanagedType.VariantBool)] bool visible);
    [PreserveSig] int GetFullScreen([MarshalAs(UnmanagedType.VariantBool)] out bool full);
    [PreserveSig] int PutFullScreen([MarshalAs(UnmanagedType.VariantBool)] bool full);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ShellSelectionBridge : IShellBrowserApplication, IShellSelectionProvider, IShellSelectionBrowser, IShellSelectionView, ICustomQueryInterface, IDisposable
{
    private const int NotImplemented = unchecked((int)0x80004001);
    private const int NoInterface = unchecked((int)0x80004002);
    private readonly BrowserApplication app;
    private readonly BrowserTab tab;
    private readonly IShellWindowsRegistration windows;
    private readonly HwndSource handle;
    private readonly IntPtr ownerHandle;
    private readonly IntPtr viewHandle;
    private IntPtr folderId;
    private int cookie;
    private bool registered;
    private volatile bool disposed;
    internal MainWindow Owner { get; }
    internal string Location { get; }
    public string LocationURL => Location;
    public long HWND => viewHandle.ToInt64();
    internal ShellSelectionBridge(BrowserApplication app, MainWindow owner, BrowserTab tab, IShellWindowsRegistration windows)
    {
        this.app = app;
        this.tab = tab;
        this.windows = windows;
        Owner = owner;
        ownerHandle = new WindowInteropHelper(owner).Handle;
        Location = tab.Location;
        Marshal.ThrowExceptionForHR(SHParseDisplayName(Location, IntPtr.Zero, out folderId, 0, out _));
        // 目录单独登记为无尺寸的工具窗口，Windows 激活已有目录时才能区分同一主窗口的不同标签。
        handle = new HwndSource(new HwndSourceParameters("MTFileBrowser.DirectoryView") { ParentWindow = ownerHandle, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80, Width = 0, Height = 0 });
        viewHandle = handle.Handle;
        handle.AddHook(ViewMessage);
        try
        {
            // 同一线程内成对登记，每个标签有自己的窗口句柄和注销凭据。
            object location = Location;
            object root = null!;
            windows.RegisterPending(unchecked((int)GetCurrentThreadId()), ref location, ref root, 1, out cookie);
            registered = true;
            windows.Register(this, unchecked((int)handle.Handle.ToInt64()), 1, out int completedCookie);
            if (cookie != completedCookie)
            {
                windows.Revoke(completedCookie);
                throw new IOException("系统目录视图登记凭据不匹配");
            }

            Log($"视图登记完成，凭据={cookie}，标签={tab.Id}");
        }
        catch (Exception ex)
        {
            Dispose(revoke: !ShellSelectionService.ConnectionLost(ex));
            throw;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    private IntPtr ViewMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmActivate = 0x0006;
        if (message == wmActivate && (wParam.ToInt64() & 0xffff) != 0 && !disposed && !app.Dispatcher.HasShutdownStarted)
        {
            IntPtr source = Native.GetForegroundWindow();
            // 等系统完成当前窗口激活，再把焦点交回标签所属的主窗口。
            app.Dispatcher.BeginInvoke(() =>
            {
                if (disposed)
                {
                    return;
                }
                if (Valid)
                {
                    Owner.ActivateShellTab(tab);
                    BrowserApplication.PresentBrowser(Owner, mayActivate: current => current == source || current == viewHandle || current == ownerHandle, focusTarget: tab);
                    Log($"系统激活已有目录，标签={tab.Id}，当前标签={Owner.Current?.Id}");
                }
                ShowWindow(viewHandle, 0);
            });
        }
        return IntPtr.Zero;
    }

    private void Log(string message) => app.LogHandoff([$"{DateTimeOffset.Now:O} 主流程 {message}，目录={JsonSerializer.Serialize(Location)}，目标=0x{ownerHandle.ToInt64():X}"]);
    private bool Valid => !disposed && !app.Dispatcher.HasShutdownStarted && app.Dispatcher.Invoke(() => !app.Stopping && app.Settings.TakeoverEnabled && app.Browsers.Contains(Owner) && Owner.AllTabs.Contains(tab) && Locations.Same(Location, tab.Location) && !tab.IsSearch);
    CustomQueryInterfaceResult ICustomQueryInterface.GetInterface(ref Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (iid == new Guid("00020400-0000-0000-C000-000000000046"))
        {
            result = Marshal.GetComInterfaceForObject(this, typeof(IShellBrowserApplication), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }

        return CustomQueryInterfaceResult.NotHandled;
    }

    public int QueryService(ref Guid service, ref Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (iid != typeof(IShellSelectionBrowser).GUID && iid != typeof(IShellSelectionView).GUID)
        {
            return NoInterface;
        }

        IntPtr unknown = Marshal.GetIUnknownForObject(this);
        try
        {
            return Marshal.QueryInterface(unknown, in iid, out result);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public int QueryActiveShellView(out IShellSelectionView view)
    {
        view = this;
        return Valid ? 0 : unchecked((int)0x80004004);
    }

    public int SelectItem(IntPtr pidl, uint flags)
    {
        try
        {
            if (app.Dispatcher.HasShutdownStarted)
            {
                return unchecked((int)0x80004004);
            }

            if (!app.Dispatcher.CheckAccess())
            {
                return app.Dispatcher.Invoke(() => SelectItem(pidl, flags));
            }

            if (!Valid)
            {
                return unchecked((int)0x80004004);
            }

            string? path = null;
            FileEntry? entry = null;
            if (pidl != IntPtr.Zero)
            {
                IntPtr absolute = ILCombine(folderId, pidl);
                if (absolute == IntPtr.Zero)
                {
                    return unchecked((int)0x8007000E);
                }

                try
                {
                    Marshal.ThrowExceptionForHR(SHGetNameFromIDList(absolute, 0x80028000, out IntPtr text));
                    try
                    {
                        path = Marshal.PtrToStringUni(text);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(text);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(absolute);
                }

                entry = tab.Entries.FirstOrDefault(value => path != null && Locations.Same(value.Location, path));
                if (entry == null)
                {
                    Log($"选中请求失败，目标尚未列出，文件={JsonSerializer.Serialize(path)}，标志=0x{flags:X}");
                    return unchecked((int)0x80070002);
                }
            }

            Owner.PrepareShellSelection(tab);
            if ((flags & 4) != 0)
            {
                tab.List.UnselectAll();
            }

            if (entry != null)
            {
                if ((flags & 1) != 0)
                {
                    if (!tab.List.SelectedItems.Contains(entry))
                    {
                        tab.List.SelectedItems.Add(entry);
                    }
                }
                else
                {
                    tab.List.SelectedItems.Remove(entry);
                }

                if ((flags & (8 | 16)) != 0)
                {
                    tab.List.ScrollIntoView(entry);
                }
            }

            BrowserApplication.PresentBrowser(Owner, focusTarget: tab);
            Log($"已应答选中请求，文件={JsonSerializer.Serialize(path)}，标志=0x{flags:X}，实际选中={JsonSerializer.Serialize(tab.List.SelectedItems.Cast<FileEntry>().Select(value => value.Location))}");
            return 0;
        }
        catch (Exception ex)
        {
            app.Store.Log(ex, "接收系统文件选中请求");
            Log($"选中请求异常：0x{ex.HResult:X8} {ex.Message}");
            return ex.HResult;
        }
    }

    public int GetWindow(out IntPtr hwnd)
    {
        hwnd = ownerHandle;
        return 0;
    }

    public int UIActivate(uint state)
    {
        if (!app.Dispatcher.CheckAccess())
        {
            return app.Dispatcher.HasShutdownStarted ? unchecked((int)0x80004004) : app.Dispatcher.Invoke(() => UIActivate(state));
        }

        if (Valid && state != 0)
        {
            Log($"系统视图激活请求，状态={state}，激活前目录={Owner.CurrentLocation}");
            Owner.ActivateShellTab(tab);
            BrowserApplication.PresentBrowser(Owner, focusTarget: tab);
        }

        return 0;
    }

    public int ContextSensitiveHelp(bool enter) => NotImplemented;
    public int InsertMenusSB(IntPtr menu, IntPtr widths) => NotImplemented;
    public int SetMenuSB(IntPtr menu, IntPtr oleMenu, IntPtr active) => NotImplemented;
    public int RemoveMenusSB(IntPtr menu) => NotImplemented;
    public int SetStatusTextSB(string text) => 0;
    public int EnableModelessSB(bool enable) => 0;
    public int TranslateAcceleratorSB(IntPtr message, ushort id) => 1;
    public int BrowseObject(IntPtr pidl, uint flags) => NotImplemented;
    public int GetViewStateStream(uint mode, out IntPtr stream)
    {
        stream = IntPtr.Zero;
        return NotImplemented;
    }

    public int GetControlWindow(uint id, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        return NotImplemented;
    }

    public int SendControlMsg(uint id, uint message, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        return NotImplemented;
    }

    public int OnViewWindowActive(IShellSelectionView view) => 0;
    public int SetToolbarItems(IntPtr buttons, uint count, uint flags) => NotImplemented;
    public int TranslateAccelerator(IntPtr message) => 1;
    public int EnableModeless(bool enable) => 0;
    public int Refresh() => NotImplemented;
    public int CreateViewWindow(IntPtr previous, IntPtr settings, IntPtr browser, IntPtr bounds, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        return NotImplemented;
    }

    public int DestroyViewWindow() => NotImplemented;
    public int GetCurrentInfo(IntPtr settings) => NotImplemented;
    public int AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr data) => NotImplemented;
    public int SaveViewState() => 0;
    public int GetItemObject(uint item, ref Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        return NoInterface;
    }

    public int GetTypeInfoCount(out uint count)
    {
        count = 1;
        return 0;
    }

    public int GetTypeInfo(uint index, uint locale, out IntPtr info)
    {
        info = IntPtr.Zero;
        if (index != 0)
        {
            return unchecked((int)0x8002000B);
        }

        Guid library = new("EAB22AC0-30C1-11CF-A7EB-0000C05BAE0B");
        int result = LoadRegTypeLib(in library, 1, 1, 0, out var types);
        if (result < 0)
        {
            return result;
        }

        try
        {
            Guid browser = typeof(IShellBrowserApplication).GUID;
            types.GetTypeInfoOfGuid(ref browser, out var type);
            try
            {
                info = Marshal.GetComInterfaceForObject(type, typeof(System.Runtime.InteropServices.ComTypes.ITypeInfo));
                return 0;
            }
            finally
            {
                Marshal.ReleaseComObject(type);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(types);
        }
    }

    public int GetIDsOfNames(ref Guid reserved, IntPtr names, uint count, uint locale, IntPtr ids)
    {
        int status = GetTypeInfo(0, locale, out var info);
        if (status < 0)
        {
            return status;
        }

        try
        {
            return DispGetIDsOfNames(info, names, count, ids);
        }
        finally
        {
            Marshal.Release(info);
        }
    }

    public int Invoke(int id, ref Guid reserved, uint locale, ushort flags, IntPtr parameters, IntPtr result, IntPtr exception, IntPtr argumentError)
    {
        int status = GetTypeInfo(0, locale, out var info);
        if (status < 0)
        {
            return status;
        }

        IntPtr browser = Marshal.GetComInterfaceForObject(this, typeof(IShellBrowserApplication), CustomQueryInterfaceMode.Ignore);
        try
        {
            return DispInvoke(browser, info, id, flags, parameters, result, exception, argumentError);
        }
        finally
        {
            Marshal.Release(browser);
            Marshal.Release(info);
        }
    }

    [DllImport("oleaut32.dll")] private static extern int LoadRegTypeLib(in Guid library, ushort major, ushort minor, uint locale, out System.Runtime.InteropServices.ComTypes.ITypeLib types);
    [DllImport("oleaut32.dll")] private static extern int DispGetIDsOfNames(IntPtr info, IntPtr names, uint count, IntPtr ids);
    [DllImport("oleaut32.dll")] private static extern int DispInvoke(IntPtr instance, IntPtr info, int id, ushort flags, IntPtr parameters, IntPtr result, IntPtr exception, IntPtr argumentError);

    public int GoBack() => NotImplemented;
    public int GoForward() => NotImplemented;
    public int GoHome() => NotImplemented;
    public int GoSearch() => NotImplemented;
    public int Navigate(string url, ref object flags, ref object frame, ref object post, ref object headers) => NotImplemented;
    public int Refresh2(ref object level) => NotImplemented;
    public int Stop() => NotImplemented;
    public int GetApplication(out object application)
    {
        application = this;
        return 0;
    }

    public int GetParent(out object parent) => GetApplication(out parent);
    public int GetContainer(out object container) => GetApplication(out container);
    public int GetDocument(out object? document)
    {
        document = this;
        return 0;
    }

    public int GetTopLevelContainer(out bool top)
    {
        top = true;
        return 0;
    }

    public int GetBrowserType(out string type)
    {
        type = "MTFileBrowser";
        return 0;
    }

    public int GetLeft(out int value)
    {
        value = app.Dispatcher.Invoke(() => (int)Owner.Left);
        return 0;
    }

    public int PutLeft(int value) => NotImplemented;
    public int GetTop(out int value)
    {
        value = app.Dispatcher.Invoke(() => (int)Owner.Top);
        return 0;
    }

    public int PutTop(int value) => NotImplemented;
    public int GetWidth(out int value)
    {
        value = app.Dispatcher.Invoke(() => (int)Owner.ActualWidth);
        return 0;
    }

    public int PutWidth(int value) => NotImplemented;
    public int GetHeight(out int value)
    {
        value = app.Dispatcher.Invoke(() => (int)Owner.ActualHeight);
        return 0;
    }

    public int PutHeight(int value) => NotImplemented;
    public int GetLocationName(out string name)
    {
        name = Location;
        return 0;
    }

    public int GetLocationURL(out string url)
    {
        url = Locations.IsShell(Location) ? Location : new Uri(Location).AbsoluteUri;
        return 0;
    }

    public int GetBusy(out bool busy)
    {
        busy = false;
        return 0;
    }

    public int Quit() => NotImplemented;
    public int ClientToWindow(ref int width, ref int height) => NotImplemented;
    public int PutProperty(string name, object value) => NotImplemented;
    public int GetProperty(string name, out object? value)
    {
        value = null;
        return NotImplemented;
    }

    public int GetName(out string name) => GetBrowserType(out name);
    public int GetHWND(out IntPtr hwnd)
    {
        hwnd = viewHandle;
        return 0;
    }
    public int GetFullName(out string name)
    {
        name = Environment.ProcessPath!;
        return 0;
    }

    public int GetPath(out string path)
    {
        path = AppContext.BaseDirectory;
        return 0;
    }

    public int GetVisible(out bool visible)
    {
        visible = app.Dispatcher.Invoke(() => Owner.IsVisible);
        return 0;
    }

    public int PutVisible(bool visible)
    {
        if (!app.Dispatcher.CheckAccess())
        {
            return app.Dispatcher.HasShutdownStarted ? unchecked((int)0x80004004) : app.Dispatcher.Invoke(() => PutVisible(visible));
        }

        if (visible && Valid)
        {
            BrowserApplication.PresentBrowser(Owner);
        }

        return 0;
    }

    public int GetStatusBar(out bool visible)
    {
        visible = false;
        return 0;
    }

    public int PutStatusBar(bool visible) => NotImplemented;
    public int GetStatusText(out string text)
    {
        text = "";
        return 0;
    }

    public int PutStatusText(string text) => NotImplemented;
    public int GetToolBar(out int toolbar)
    {
        toolbar = 0;
        return 0;
    }

    public int PutToolBar(int toolbar) => NotImplemented;
    public int GetMenuBar(out bool visible) => GetStatusBar(out visible);
    public int PutMenuBar(bool visible) => NotImplemented;
    public int GetFullScreen(out bool full) => GetStatusBar(out full);
    public int PutFullScreen(bool full) => NotImplemented;

    public void Dispose() => Dispose(revoke: true);

    internal void Dispose(bool revoke)
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (registered && revoke)
        {
            try
            {
                windows.Revoke(cookie);
            }
            catch (Exception ex)
            {
                app.Store.Log(ex, "注销系统目录视图");
            }
        }

        handle.Dispose();
        Marshal.FreeCoTaskMem(folderId);
        folderId = IntPtr.Zero;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint attributes, out uint actual);
    [DllImport("shell32.dll")] private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint kind, out IntPtr name);
}
