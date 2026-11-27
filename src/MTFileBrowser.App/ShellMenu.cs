using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Diagnostics;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal static class ShellMenu
{
    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName(IntPtr a, IntPtr b, [MarshalAs(UnmanagedType.LPWStr)] string c, IntPtr d, out IntPtr e, IntPtr f);
        void EnumObjects(IntPtr a, uint b, out IntPtr c);
        void BindToObject(IntPtr a, IntPtr b, ref Guid c, out IntPtr d);
        void BindToStorage(IntPtr a, IntPtr b, ref Guid c, out IntPtr d);
        void CompareIDs(IntPtr a, IntPtr b, IntPtr c);
        void CreateViewObject(IntPtr a, ref Guid b, out IntPtr c);
        void GetAttributesOf(uint a, IntPtr b, ref uint c);
        void GetUIObjectOf(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] pidls, ref Guid iid, IntPtr reserved, out IntPtr result);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(ref CommandInfo info);
        [PreserveSig]
        int GetCommandString(UIntPtr id, uint flags, IntPtr reserved, [Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, uint count);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(ref CommandInfo info);
        void GetCommandString(UIntPtr id, uint flags, IntPtr reserved, IntPtr name, uint count);
        [PreserveSig]
        int HandleMenuMsg(uint message, IntPtr wparam, IntPtr lparam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(ref CommandInfo info);
        void GetCommandString(UIntPtr id, uint flags, IntPtr reserved, IntPtr name, uint count);
        [PreserveSig]
        int HandleMenuMsg(uint message, IntPtr wparam, IntPtr lparam);
        [PreserveSig]
        int HandleMenuMsg2(uint message, IntPtr wparam, IntPtr lparam, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommandInfo
    {
        public uint Size;
        public uint Mask;
        public IntPtr Hwnd;
        public IntPtr Verb;
        public IntPtr Parameters;
        public IntPtr Directory;
        public int Show;
        public uint Hotkey;
        public IntPtr Icon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHBindToParent(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder folder, out IntPtr child);
    [DllImport("shell32.dll", EntryPoint = "ILClone")]
    private static extern IntPtr ILCloneFull(IntPtr pidl);
    [DllImport("shell32.dll")]
    private static extern bool ILRemoveLastID(IntPtr pidl);
    [DllImport("shell32.dll")]
    private static extern bool ILIsParent(IntPtr parent, IntPtr child, bool immediate);
    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SHObjectProperties(IntPtr owner, uint objectType, string path, string? page);
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateDataObject(IntPtr parent, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] children, IntPtr inner, ref Guid iid, out IntPtr result);
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHMultiFileProperties(IntPtr dataObject, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr reserved);
    [DllImport("user32.dll", EntryPoint = "TrackPopupMenuEx")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, ref PopupParameters parameters);

    [StructLayout(LayoutKind.Sequential)]
    private struct PopupParameters
    {
        public uint Size;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    internal readonly record struct Placement(Point Anchor, Rect Exclusion);
    internal readonly record struct Preparation(long Parse, long Bind, long Handler, long Items)
    {
        internal long Total => Parse + Bind + Handler + Items;
    }

    // 旧扩展调用可能仍在返回，给最新选区留一个位置，并限制后台线程数。
    private static readonly SemaphoreSlim preparationSlots = new(2, 2);
    private static IntPtr workerWindow;
    internal static IntPtr TrackingWindow => Interlocked.CompareExchange(ref workerWindow, IntPtr.Zero, IntPtr.Zero);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);

    internal static bool Dismiss(IntPtr handle) => handle != IntPtr.Zero && PostMessage(handle, 0x001f, IntPtr.Zero, IntPtr.Zero);

    internal static Task<bool> ShowAsync(IntPtr owner, string path, Placement placement, Func<bool> mayShow, Action<Preparation> report)
    {
        return ShowAsync(owner, [path], placement, mayShow, report);
    }

    internal static async Task<bool> ShowAsync(IntPtr owner, string[] paths, Placement placement, Func<bool> mayShow, Action<Preparation> report, string?[]? recycleIds = null, CancellationToken cancellation = default)
    {
        await preparationSlots.WaitAsync(cancellation).ConfigureAwait(false);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            Exception? failure = null;
            try
            {
                var parameters = new HwndSourceParameters("MTFileBrowser.NativeMenu") { WindowStyle = unchecked((int)0x80000000), ParentWindow = owner, Width = 1, Height = 1 };
                using var source = new HwndSource(parameters);
                ShowCore(source, owner, paths, false, placement, mayShow, report, true, recycleIds, cancellation: cancellation);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (failure != null)
            {
                completion.SetException(failure);
            }
            else
            {
                completion.SetResult(true);
            }
        }) { IsBackground = true, Name = "Windows 原生菜单" };
        try
        {
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            preparationSlots.Release();
        }
    }

    // 保留创建菜单的线程和消息循环，等待用户进入子菜单或关闭第一层。
    internal static bool WaitForRequest(Task<bool> request)
    {
        if (!request.IsCompleted)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            request.ConfigureAwait(false).GetAwaiter().OnCompleted(() => dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        return request.IsCompletedSuccessfully && request.Result;
    }

    internal static void Show(Window owner, string path, bool inspectionOnly = false, Placement? placement = null)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        ShowCore(HwndSource.FromHwnd(hwnd)!, hwnd, [path], inspectionOnly, placement, null, null, false);
    }

    internal static void ShowProperties(Window owner, FileEntry[] entries)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var paths = entries.Select(entry => entry.Location).ToArray();
        ShowCore(HwndSource.FromHwnd(hwnd)!, hwnd, paths, false, null, null, null, false, RecycleIds(entries), true);
    }

    internal static string?[]? RecycleIds(FileEntry[] entries) => entries.Any(entry => entry.RecycleIdentity != null) ? entries.Select(entry => entry.RecycleIdentity).ToArray() : null;

    private static void ShowFileProperties(IntPtr owner, string[] paths, IntPtr parent, IntPtr[] children)
    {
        if (paths.Length == 1)
        {
            const uint filePath = 2;
            if (!SHObjectProperties(owner, filePath, paths[0], null))
            {
                throw new InvalidOperationException("Windows 无法打开此项目的属性：" + paths[0]);
            }
            return;
        }

        var iid = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
        SHCreateDataObject(parent, (uint)children.Length, children, IntPtr.Zero, ref iid, out var selection);
        try
        {
            SHMultiFileProperties(selection, 0);
        }
        finally
        {
            Marshal.Release(selection);
        }
    }

    private static void ShowCore(HwndSource source, IntPtr commandOwner, string[] paths, bool inspectionOnly, Placement? placement, Func<bool>? mayShow, Action<Preparation>? report, bool background, string?[]? recycleIds = null, bool propertiesOnly = false, CancellationToken cancellation = default)
    {
        var pidls = new IntPtr[paths.Length];
        IntPtr parent = IntPtr.Zero;
        IntPtr menu = IntPtr.Zero;
        IShellFolder? folder = null;
        IContextMenu? context = null;
        try
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < paths.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (recycleIds?[i] is string identity)
                {
                    pidls[i] = RecycleItem.Allocate(identity);
                }
                else
                {
                    SHParseDisplayName(paths[i], IntPtr.Zero, out pidls[i], 0, out _);
                }
            }
            bool fileProperties = recycleIds == null && paths.All(Path.IsPathFullyQualified);
            long parsed = clock.ElapsedMilliseconds;
            var folderIid = typeof(IShellFolder).GUID;
            SHBindToParent(pidls[0], ref folderIid, out folder, out var child);
            var children = new IntPtr[paths.Length];
            children[0] = child;
            if (children.Length > 1)
            {
                parent = ILCloneFull(pidls[0]);
                if (parent == IntPtr.Zero)
                {
                    throw new OutOfMemoryException();
                }
                ILRemoveLastID(parent);
                for (int i = 1; i < children.Length; i++)
                {
                    if (!ILIsParent(parent, pidls[i], true))
                    {
                        throw new InvalidOperationException("请选择同一目录中的项目以打开原生菜单");
                    }
                    children[i] = ILFindLastID(pidls[i]);
                }
            }
            if (propertiesOnly && fileProperties)
            {
                ShowFileProperties(commandOwner, paths, parent, children);
                return;
            }
            long bound = clock.ElapsedMilliseconds;
            var menuIid = typeof(IContextMenu).GUID;
            var hwnd = source.Handle;
            folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref menuIid, IntPtr.Zero, out var raw);
            try
            {
                context = (IContextMenu)Marshal.GetObjectForIUnknown(raw);
            }
            finally
            {
                Marshal.Release(raw);
            }

            long handler = clock.ElapsedMilliseconds;
            cancellation.ThrowIfCancellationRequested();
            menu = CreatePopupMenu();
            Marshal.ThrowExceptionForHR(context.QueryContextMenu(menu, 0, 1, 0x7fff, 0));
            cancellation.ThrowIfCancellationRequested();
            report?.Invoke(new Preparation(parsed, bound - parsed, handler - bound, clock.ElapsedMilliseconds - handler));
            if (propertiesOnly)
            {
                IntPtr verb = Marshal.StringToCoTaskMemAnsi("properties");
                try
                {
                    var info = new CommandInfo { Size = (uint)Marshal.SizeOf<CommandInfo>(), Hwnd = commandOwner, Verb = verb, Show = 1 };
                    context.InvokeCommand(ref info);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(verb);
                }
                return;
            }
            if (inspectionOnly || mayShow?.Invoke() == false)
            {
                return;
            }

            Native.GetCursorPos(out var cursor);
            var menu2 = context as IContextMenu2;
            var menu3 = context as IContextMenu3;
            IntPtr Forward(IntPtr window, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
            {
                if (message is 0x117 or 0x2b or 0x2c or 0x120)
                {
                    if (menu3 != null && menu3.HandleMenuMsg2((uint)message, wparam, lparam, out var result) == 0)
                    {
                        handled = true;
                        return result;
                    }

                    if (menu2 != null && message != 0x120 && menu2.HandleMenuMsg((uint)message, wparam, lparam) == 0)
                    {
                        handled = true;
                    }
                }

                return IntPtr.Zero;
            }

            uint command;
            source?.AddHook(Forward);
            try
            {
                if (background)
                {
                    if (Interlocked.CompareExchange(ref workerWindow, hwnd, IntPtr.Zero) != IntPtr.Zero)
                    {
                        return;
                    }
                }
                using var dismiss = cancellation.Register(() => Dismiss(hwnd));
                cancellation.ThrowIfCancellationRequested();
                const uint returnCommand = 0x100;
                const uint rightButton = 0x2;
                if (placement is { } position)
                {
                    const uint horizontalPriority = 0x0;
                    var bounds = position.Exclusion;
                    var parameters = new PopupParameters { Size = (uint)Marshal.SizeOf<PopupParameters>(), Left = (int)Math.Floor(bounds.Left), Top = (int)Math.Floor(bounds.Top), Right = (int)Math.Ceiling(bounds.Right), Bottom = (int)Math.Ceiling(bounds.Bottom) };
                    command = TrackPopupMenuEx(menu, returnCommand | rightButton | horizontalPriority, (int)Math.Ceiling(position.Anchor.X), (int)Math.Floor(position.Anchor.Y), hwnd, ref parameters);
                }
                else
                {
                    command = TrackPopupMenuEx(menu, returnCommand | rightButton, cursor.X, cursor.Y, hwnd, IntPtr.Zero);
                }
            }
            finally
            {
                if (background)
                {
                    Interlocked.CompareExchange(ref workerWindow, IntPtr.Zero, hwnd);
                }
                source?.RemoveHook(Forward);
            }

            if (command != 0 && !cancellation.IsCancellationRequested)
            {
                const uint unicodeVerb = 4;
                var verb = new System.Text.StringBuilder(256);
                if (fileProperties && context.GetCommandString(command - 1, unicodeVerb, IntPtr.Zero, verb, (uint)verb.Capacity) == 0 && string.Equals(verb.ToString(), "properties", StringComparison.OrdinalIgnoreCase))
                {
                    // 属性页可能在调用返回后继续使用消息循环，交给主窗口所在线程创建。
                    var windowSource = HwndSource.FromHwnd(commandOwner) ?? throw new InvalidOperationException("属性窗口的所有者已关闭");
                    windowSource.Dispatcher.Invoke(() => ShowFileProperties(commandOwner, paths, parent, children));
                    return;
                }

                var info = new CommandInfo
                {
                    Size = (uint)Marshal.SizeOf<CommandInfo>(),
                    Hwnd = commandOwner,
                    Verb = (IntPtr)(command - 1),
                    Show = 1
                };
                context.InvokeCommand(ref info);
            }
        }
        finally
        {
            if (menu != IntPtr.Zero)
            {
                DestroyMenu(menu);
            }

            if (context != null)
            {
                Marshal.FinalReleaseComObject(context);
            }

            if (folder != null)
            {
                Marshal.FinalReleaseComObject(folder);
            }

            Marshal.FreeCoTaskMem(parent);
            foreach (var pidl in pidls)
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }
    }
}
