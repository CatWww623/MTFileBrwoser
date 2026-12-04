using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MTFileBrowser.App;

internal static class TransferWindows
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, uint inputSize, byte[] output, uint size, out uint bytes, IntPtr overlapped);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileId identity, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileBasic information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileSizeEx(SafeFileHandle handle, out long length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, System.Text.StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref uint flags, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] data, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref FileBasic data, uint size);

    private delegate uint CopyProgress(long size, long copied, long streamSize, long streamCopied, uint stream, uint reason, IntPtr source, IntPtr target, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CopyFileEx(string source, string target, CopyProgress progress, IntPtr data, IntPtr cancel, uint flags);

    internal sealed class CopyCancellation : IDisposable
    {
        internal readonly IntPtr Address = Marshal.AllocHGlobal(sizeof(int));
        private readonly CancellationTokenRegistration registration;

        internal CopyCancellation(CancellationToken token)
        {
            try
            {
                Marshal.WriteInt32(Address, 0);
                registration = token.Register(static address => Marshal.WriteInt32((IntPtr)address!, 1), Address);
            }
            catch
            {
                Marshal.FreeHGlobal(Address);
                throw;
            }
        }

        public void Dispose()
        {
            registration.Dispose();
            Marshal.FreeHGlobal(Address);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        internal long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        internal string Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string path, int level, out StreamData data, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextStreamW(IntPtr search, out StreamData data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr search);

    internal static bool HasDirectoryStreams(string path)
    {
        var search = FindFirstStreamW(Extended(path), 0, out var data, 0);
        if (search == new IntPtr(-1))
        {
            return Marshal.GetLastWin32Error() != 38;
        }

        try
        {
            do
            {
                if (data.Name != "::$DATA")
                {
                    return true;
                }
            }
            while (FindNextStreamW(search, out data));

            return Marshal.GetLastWin32Error() != 38;
        }
        finally
        {
            FindClose(search);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        internal ulong Volume, Low, High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasic
    {
        internal long Creation, Access, Write, Change;
        internal uint Attributes;
    }

    internal readonly record struct Stamp(ulong Volume, ulong Low, ulong High, long Written, long Changed, long Length, FileAttributes Attributes)
    {
        internal bool SameItem(Stamp other) => Volume == other.Volume && Low == other.Low && High == other.High;
    }

    internal readonly record struct CpuSample(long Idle, long Total);
    internal readonly record struct DiskSample(long Idle, long Time)
    {
        internal double BusySince(DiskSample previous) =>
            Time > previous.Time ? Math.Clamp(1d - (double)(Idle - previous.Idle) / (Time - previous.Time), 0, 1) : 0;
    }

    internal static CpuSample Cpu() => GetSystemTimes(out long idle, out long kernel, out long user) ? new(idle, kernel + user) : default;

    internal static int? PhysicalDisk(string root)
    {
        using var volume = CreateFile(@"\\.\" + root.TrimEnd('\\'), 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var buffer = new byte[32];
        if (!volume.IsInvalid && DeviceIoControl(volume, 0x560000, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint bytes, IntPtr.Zero)
            && bytes >= 32 && BitConverter.ToInt32(buffer, 0) == 1)
        {
            return BitConverter.ToInt32(buffer, 8);
        }

        return null;
    }

    internal static SafeFileHandle OpenDisk(int number) =>
        CreateFile(@"\\.\PhysicalDrive" + number, 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);

    internal static DiskSample Disk(SafeFileHandle handle)
    {
        var buffer = new byte[88];
        return !handle.IsInvalid && DeviceIoControl(handle, 0x70020, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint bytes, IntPtr.Zero) && bytes >= 64
            ? new(BitConverter.ToInt64(buffer, 32), BitConverter.ToInt64(buffer, 56))
            : default;
    }

    internal static SafeFileHandle OpenItem(string path, bool delete = false, bool hold = false, bool holdDirectory = false)
    {
        var handle = CreateFile(Extended(path), delete ? 0x80010080u : hold ? 0x80000080u : 0x80u,
            hold ? 1u : holdDirectory ? 3u : delete ? 5u : 7u, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (!handle.IsInvalid)
        {
            return handle;
        }

        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw Error(error, path);
    }

    internal static Stamp ReadStamp(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandleEx(handle, 18, out FileId id, 24)
            || !GetFileInformationByHandleEx(handle, 0, out FileBasic basic, 40))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }

        long length = 0;
        if ((basic.Attributes & (uint)FileAttributes.Directory) == 0 && !GetFileSizeEx(handle, out length))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }

        return new(id.Volume, id.Low, id.High, basic.Write, basic.Change, length, (FileAttributes)basic.Attributes);
    }

    internal static Stamp ReadStamp(string path)
    {
        using var handle = OpenItem(path);
        return ReadStamp(handle, path);
    }

    internal static bool SourceUnchanged(SafeFileHandle handle, Stamp expected, string path)
    {
        if (!GetFileInformationByHandleEx(handle, 0, out FileBasic basic, 40) || !GetFileSizeEx(handle, out long length))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
        // The held handle already identifies the same file and volume.
        return basic.Write == expected.Written && basic.Change == expected.Changed
            && (FileAttributes)basic.Attributes == expected.Attributes && length == expected.Length;
    }

    internal static bool IsAtPath(SafeFileHandle handle, string path)
    {
        string expected = Extended(path);
        var resolved = new System.Text.StringBuilder(expected.Length + 1);
        uint length = GetFinalPathNameByHandle(handle, resolved, (uint)resolved.Capacity, 0);
        return length == expected.Length && string.Equals(resolved.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static Stamp ReadRenamedStamp(SafeFileHandle handle, Stamp original, string path)
    {
        if (!GetFileInformationByHandleEx(handle, 0, out FileBasic basic, 40))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
        return original with { Written = basic.Write, Changed = basic.Change, Attributes = (FileAttributes)basic.Attributes };
    }

    internal static Stamp SetFolderProperties(string path, DateTime created, DateTime written, FileAttributes attributes, bool readStamp)
    {
        using var handle = CreateFile(Extended(path), 0x180, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        var metadata = new FileBasic
        {
            Creation = created.ToFileTimeUtc(), Write = written.ToFileTimeUtc(), Attributes = (uint)attributes
        };
        if (handle.IsInvalid || !SetFileInformationByHandle(handle, 0, ref metadata, 40))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
        return readStamp ? ReadStamp(handle, path) : default;
    }

    internal static void Copy(string source, string target, CancellationToken token, IntPtr cancel, Action<long> progress)
    {
        if (!CopyFileEx(Extended(source), Extended(target), (_, bytes, _, _, _, _, _, _, _) =>
        {
            progress(bytes);
            return token.IsCancellationRequested ? 1u : 0u;
        }, IntPtr.Zero, cancel, 1))
        {
            int error = Marshal.GetLastWin32Error();
            token.ThrowIfCancellationRequested();
            throw Error(error, source);
        }
    }

    internal static void Delete(SafeFileHandle handle, string path)
    {
        uint flags = 1;
        if (!SetFileInformationByHandle(handle, 4, ref flags, 1))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
    }

    internal static void Rename(SafeFileHandle handle, string path)
    {
        byte[] name = System.Text.Encoding.Unicode.GetBytes(Extended(path) + '\0');
        int lengthOffset = 2 * IntPtr.Size;
        byte[] data = new byte[lengthOffset + sizeof(int) + name.Length];
        BitConverter.TryWriteBytes(data.AsSpan(lengthOffset), name.Length - sizeof(char));
        name.CopyTo(data, lengthOffset + sizeof(int));
        if (!SetFileInformationByHandle(handle, 3, data, (uint)data.Length))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
    }

    internal static void CreateStage(string path)
    {
        if (!CreateDirectory(Extended(path), IntPtr.Zero))
        {
            throw Error(Marshal.GetLastWin32Error(), path);
        }
    }

    private static string Extended(string path) => @"\\?\" + path;

    private static IOException Error(int error, string path) => new(new Win32Exception(error).Message + " 路 " + path, new Win32Exception(error));
}
