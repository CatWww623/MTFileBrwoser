using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace MTFileBrowser.App;

// 仅从现有图标后台线程调用，COM 对象也始终留在创建它的线程。
internal static class SvnOverlays
{
    [ComImport, Guid("0C6C4200-C589-11D0-999A-00C04FD655E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOverlay
    {
        [PreserveSig]
        int IsMemberOf([MarshalAs(UnmanagedType.LPWStr)] string path, uint attributes);
        [PreserveSig]
        int GetOverlayInfo([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int capacity, out int index, out uint flags);
        [PreserveSig]
        int GetPriority(out int priority);
    }

    private sealed record Provider(IOverlay Status, List<BitmapFrame> Frames);
    private static readonly Lazy<List<Provider>> providers = new(Load);
    private static string? lastDirectory;
    private static bool lastResult;
    private static long expires;

    internal static ImageSource? ForEntry(FileEntry entry, int pixels)
    {
        try
        {
            if (!Path.IsPathFullyQualified(entry.Location) || providers.Value.Count == 0 || !InWorkingCopy(entry))
            {
                return null;
            }
            foreach (var provider in providers.Value)
            {
                if (provider.Status.IsMemberOf(entry.Location, entry.IsFolder ? 0x10u : 0x80u) == 0)
                {
                    return provider.Frames.FirstOrDefault(frame => frame.PixelWidth >= pixels) ?? provider.Frames[^1];
                }
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 扩展或工作副本暂不可用时，仍然显示 Windows 提供的文件图标。
        }
        return null;
    }

    private static bool InWorkingCopy(FileEntry entry)
    {
        string? directory = Path.GetDirectoryName(entry.Location);
        if (!StringComparer.OrdinalIgnoreCase.Equals(lastDirectory, directory) || Environment.TickCount64 >= expires)
        {
            lastDirectory = directory;
            expires = Environment.TickCount64 + 3000;
            lastResult = false;
            if (directory != null && new DriveInfo(directory).DriveType == DriveType.Fixed)
            {
                for (var parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
                {
                    if (Directory.Exists(Path.Combine(parent.FullName, ".svn")))
                    {
                        lastResult = true;
                        break;
                    }
                }
            }
        }
        return lastResult || entry.IsFolder && directory != null && new DriveInfo(directory).DriveType == DriveType.Fixed && Directory.Exists(Path.Combine(entry.Location, ".svn"));
    }

    private static List<Provider> Load()
    {
        var result = new List<Provider>();
        using var shell = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers");
        using var tortoise = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\TortoiseOverlays");
        if (shell == null || tortoise == null)
        {
            return result;
        }

        foreach (string name in new[] { "Conflict", "Added", "Deleted", "Locked", "ReadOnly", "Modified", "Normal", "Ignored", "Unversioned" })
        {
            var registered = shell.GetSubKeyNames().FirstOrDefault(key => System.Text.RegularExpressions.Regex.IsMatch(key.Trim(), "^Tortoise[0-9]+" + name + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            if (registered == null)
            {
                continue;
            }
            using var art = shell.OpenSubKey(registered);
            using var state = tortoise.OpenSubKey(name);
            if (!Guid.TryParse(art?.GetValue("") as string, out var artId) || !Guid.TryParse(state?.GetValue("SVN") as string, out var stateId))
            {
                continue;
            }
            IOverlay? artwork = null;
            IOverlay? status = null;
            try
            {
                artwork = (IOverlay)Activator.CreateInstance(Type.GetTypeFromCLSID(artId, true)!)!;
                var path = new StringBuilder(1024);
                if (artwork.GetOverlayInfo(path, path.Capacity, out _, out _) != 0 || !File.Exists(path.ToString()))
                {
                    continue;
                }
                using var stream = File.OpenRead(path.ToString());
                var frames = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.OrderBy(frame => frame.PixelWidth).ToList();
                if (frames.Count == 0)
                {
                    continue;
                }
                frames.ForEach(frame => frame.Freeze());
                status = (IOverlay)Activator.CreateInstance(Type.GetTypeFromCLSID(stateId, true)!)!;
                status.GetOverlayInfo(path, path.Capacity, out _, out _);
                result.Add(new Provider(status, frames));
                status = null;
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException or InvalidCastException)
            {
                // 某个状态未安装时，其他已注册状态仍然可用。
            }
            finally
            {
                if (artwork != null)
                {
                    Marshal.ReleaseComObject(artwork);
                }
                if (status != null)
                {
                    Marshal.ReleaseComObject(status);
                }
            }
        }
        return result;
    }
}
