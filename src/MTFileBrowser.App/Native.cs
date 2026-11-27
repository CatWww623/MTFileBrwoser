using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace MTFileBrowser.App;
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]
    internal static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(IntPtr window);
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    internal static void FlashTaskbar(IntPtr window)
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 2, Count = 3 };
        FlashWindowEx(ref info);
    }
    [DllImport("user32.dll")]
    internal static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("user32.dll")]
    internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowExtendedStyle(IntPtr window, int index);

    internal static bool TryRaiseWithoutActivation(IntPtr window)
    {
        const int topmostStyle = 0x00000008;
        const int extendedStyleIndex = -20;
        const uint preserveGeometryAndFocus = 0x0001 | 0x0002 | 0x0010 | 0x0200;
        var topmost = new IntPtr(-1);
        var notTopmost = new IntPtr(-2);
        if ((GetWindowExtendedStyle(window, extendedStyleIndex) & topmostStyle) != 0)
        {
            return false;
        }

        if (!SetWindowPos(window, topmost, 0, 0, 0, 0, preserveGeometryAndFocus))
        {
            return false;
        }

        return SetWindowPos(window, notTopmost, 0, 0, 0, 0, preserveGeometryAndFocus) || SetWindowPos(window, notTopmost, 0, 0, 0, 0, preserveGeometryAndFocus);
    }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    internal static double MonitorScale(System.Windows.Forms.Screen screen)
    {
        var point = new Point
        {
            X = screen.Bounds.Left + screen.Bounds.Width / 2,
            Y = screen.Bounds.Top + screen.Bounds.Height / 2
        };
        return GetDpiForMonitor(MonitorFromPoint(point, 2), 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    internal static void ApplyWindowTheme(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var background = Application.Current.Resources["Bg"];
        var color = background is SolidColorBrush solid ? solid.Color : background is LinearGradientBrush gradient && gradient.GradientStops.Count > 0 ? gradient.GradientStops[0].Color : Colors.White;
        int dark = color.R * .299 + color.G * .587 + color.B * .114 < 100 ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        int corner = 2;
        DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr GetFileInfoFromId(IntPtr id, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr binding, out IntPtr id, uint requested, out uint attributes);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int size, in Guid iid, out IntPtr imageList);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool ImageList_GetIconSize(IntPtr imageList, out int width, out int height);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string Type;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public uint Size;
        public IntPtr Icon;
        public int SystemIndex;
        public int IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Path;
    }

    private static readonly Dictionary<string, ImageSource> icons = new(StringComparer.OrdinalIgnoreCase);
    private static ConcurrentDictionary<string, ImageSource> pathIcons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<BlockingCollection<Action>> iconQueue = new(CreateIconQueue);
    private static readonly Guid imageListInterface = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private static readonly int[] iconListSizes = [1, 0, 2]; // 小图标、大图标和超大图标，按实际像素大小选择。
    private const uint IconAndSystemIndex = 0x100 | 0x4000 | 0x1;
    private const uint IconWithOverlay = IconAndSystemIndex | 0x20 | 0x40;

    internal static ImageSource Icon(FileEntry entry, int pixels = 16)
    {
        uint? stock = entry.Location switch
        {
            Locations.Computer => 94,
            Locations.Network => 17,
            Locations.RecycleBin => 31,
            _ when entry.IsFolder && Locations.IsNetwork(entry.Location) => 51,
            _ when entry.IsFolder && entry.Location is { Length: 3 } path && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' => 8,
            _ => null
        };
        if (stock is uint id)
        {
            string stockKey = $"stock:{id}:{pixels}";
            if (icons.TryGetValue(stockKey, out var stockImage))
            {
                return stockImage;
            }

            var stockInfo = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
            if (SHGetStockIconInfo(id, IconAndSystemIndex, ref stockInfo) >= 0 && ReadSystemIcon(stockInfo.SystemIndex, stockInfo.Icon, pixels) is { } stockIcon)
            {
                icons[stockKey] = stockIcon;
                return stockIcon;
            }
        }

        string extension = entry.IsFolder ? "<folder>" : Path.GetExtension(entry.Name);
        string key = extension + "|" + pixels;
        if (icons.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var list = SHGetFileInfo(entry.IsFolder ? "folder" : "file" + extension, entry.IsFolder ? 0x10u : 0x80u, out var info, (uint)Marshal.SizeOf<ShellInfo>(), IconAndSystemIndex | 0x10);
        var image = ReadSystemIcon(list == IntPtr.Zero ? -1 : info.Index, info.Icon, pixels) ?? ReadDefaultIcon(entry.IsFolder);
        icons[key] = image;
        return image;
    }

    internal static void InvalidatePathIcons() => Interlocked.Exchange(ref pathIcons, new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase));

    internal static Task<ImageSource?> ResolveIcon(FileEntry entry, Func<bool> isCurrent, int pixels = 16)
    {
        if (Locations.IsZip(entry.Location) || Locations.IsNetwork(entry.Location))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        string key = entry.Location + "|" + entry.Modified.Ticks + "|" + entry.Size + "|" + pixels;
        var cache = Volatile.Read(ref pathIcons);
        if (cache.TryGetValue(key, out var cached))
        {
            return Task.FromResult<ImageSource?>(cached);
        }

        var completion = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!iconQueue.Value.TryAdd(() =>
        {
            if (!isCurrent())
            {
                completion.TrySetResult(null);
                return;
            }

            try
            {
                var image = ReadPathIcon(entry, pixels);
                if (image != null)
                {
                    if (cache.Count >= 2048)
                    {
                        cache.Clear();
                    }

                    cache[key] = image;
                }

                completion.TrySetResult(image);
            }
            catch (Exception)
            {
                completion.TrySetResult(null);
            }
        }))
        {
            completion.TrySetResult(null);
        }

        return completion.Task;
    }

    private static BlockingCollection<Action> CreateIconQueue()
    {
        var queue = new BlockingCollection<Action>(256);
        var thread = new Thread(() =>
        {
            foreach (var action in queue.GetConsumingEnumerable())
            {
                action();
            }
        }) { IsBackground = true, Name = "文件图标读取" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return queue;
    }

    private static ImageSource? ReadPathIcon(FileEntry entry, int pixels)
    {
        string location = entry.Location;
        uint size = (uint)Marshal.SizeOf<ShellInfo>();
        if (!Locations.IsShell(location))
        {
            var list = SHGetFileInfo(location, 0, out var info, size, IconWithOverlay);
            var icon = ReadSystemIcon(list == IntPtr.Zero ? -1 : info.Index, info.Icon, pixels);
            if (icon != null && (info.Index >> 24) == 0 && SvnOverlays.ForEntry(entry, pixels) is { } badge)
            {
                var rect = new Rect(0, 0, pixels, pixels);
                var drawing = new DrawingGroup();
                drawing.Children.Add(new ImageDrawing(icon, rect));
                drawing.Children.Add(new ImageDrawing(badge, rect));
                var composed = new DrawingImage(drawing);
                composed.Freeze();
                return composed;
            }
            return icon;
        }

        IntPtr id = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(location, IntPtr.Zero, out id, 0, out _) < 0 || id == IntPtr.Zero)
            {
                return null;
            }

            var list = GetFileInfoFromId(id, 0, out var info, size, IconWithOverlay | 0x8);
            return ReadSystemIcon(list == IntPtr.Zero ? -1 : info.Index, info.Icon, pixels);
        }
        finally
        {
            Marshal.FreeCoTaskMem(id);
        }
    }

    private static ImageSource? ReadSystemIcon(int packedIndex, IntPtr fallback, int pixels)
    {
        if (packedIndex < 0)
        {
            return ReadIcon(fallback);
        }

        IntPtr closest = IntPtr.Zero;
        try
        {
            int index = packedIndex & 0x00FFFFFF;
            uint overlay = ((uint)packedIndex >> 24) << 8;
            foreach (int size in iconListSizes)
            {
                if (SHGetImageList(size, in imageListInterface, out IntPtr list) < 0 || list == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    if (!ImageList_GetIconSize(list, out int width, out int height))
                    {
                        continue;
                    }

                    if (Math.Min(width, height) < pixels && size != iconListSizes[^1])
                    {
                        continue;
                    }

                    closest = ImageList_GetIcon(list, index, 1 | overlay);
                    if (closest != IntPtr.Zero)
                    {
                        break;
                    }
                }
                finally
                {
                    Marshal.Release(list);
                }
            }

            if (closest != IntPtr.Zero)
            {
                var selected = closest;
                closest = IntPtr.Zero;
                var source = ReadIcon(selected);
                if (source != null)
                {
                    return source;
                }
            }

            var legacy = fallback;
            fallback = IntPtr.Zero;
            return ReadIcon(legacy);
        }
        finally
        {
            if (closest != IntPtr.Zero)
            {
                DestroyIcon(closest);
            }

            if (fallback != IntPtr.Zero)
            {
                DestroyIcon(fallback);
            }
        }
    }

    private static ImageSource ReadDefaultIcon(bool folder)
    {
        var geometry = Geometry.Parse(folder ? "M1,5 L7,5 9,7 19,7 19,16 1,16 Z" : "M4,2 L12,2 16,6 16,18 4,18 Z");
        var image = new DrawingImage(new GeometryDrawing(folder ? Brushes.Goldenrod : Brushes.LightSlateGray, null, geometry));
        image.Freeze();
        return image;
    }

    private static ImageSource? ReadIcon(IntPtr icon)
    {
        if (icon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }
}
