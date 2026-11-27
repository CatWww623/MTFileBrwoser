using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MTFileBrowser.Core;
[SupportedOSPlatform("windows")]
public static class NtfsIndex
{
    private sealed record Node(ulong Id, ulong Parent, string Name, bool Folder);
    private sealed record Session(ulong Journal, long Position, Dictionary<ulong, Node> Nodes, List<IndexedName> Results);
    private static readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.OrdinalIgnoreCase);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength, byte[] output, int outputLength, out int returned, IntPtr overlapped);
    public static List<IndexedName> Build(string volume, string stateFile, Action<string>? progress, CancellationToken token, Action<string>? stage = null)
    {
        stage?.Invoke("打开磁盘设备");
        using var handle = OpenVolume(volume);
        return Build(volume, stateFile, progress, token, stage, handle);
    }

    public static SafeFileHandle OpenVolume(string volume)
    {
        volume = Path.GetPathRoot(Path.GetFullPath(volume)) ?? throw new ArgumentException("无效磁盘");
        if (volume.Length != 3 || volume[1] != ':')
        {
            throw new ArgumentException("仅支持本地磁盘");
        }

        var handle = CreateFile("\\\\.\\" + volume[..2], 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "读取磁盘索引需要管理员权限");
        }

        return handle;
    }

    public static List<IndexedName> Build(string volume, string stateFile, Action<string>? progress, CancellationToken token, Action<string>? stage, SafeFileHandle handle)
    {
        stage?.Invoke("查询磁盘更新日志");
        var journal = new byte[80];
        if (!DeviceIoControl(handle, 0x000900f4, [], 0, journal, journal.Length, out int journalBytes, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "磁盘更新日志不可用；请使用文件夹扫描索引");
        }

        if (journalBytes < 32)
        {
            throw new InvalidDataException("磁盘日志信息不完整");
        }

        var journalId = BitConverter.ToUInt64(journal, 0);
        var firstUsn = BitConverter.ToInt64(journal, 8);
        var nextUsn = BitConverter.ToInt64(journal, 16);
        var nodes = new Dictionary<ulong, Node>();
        long resume = 0;
        bool incremental = false;
        Session? session = sessions.GetValueOrDefault(stateFile);
        if (session != null && session.Journal == journalId && session.Position >= firstUsn && session.Position <= nextUsn)
        {
            nodes = session.Nodes;
            resume = session.Position;
            incremental = true;
        }
        else
        {
            session = null;
        }

        if (!incremental && File.Exists(stateFile))
        {
            stage?.Invoke("读取索引状态文件");
            try
            {
                using var reader = new BinaryReader(File.OpenRead(stateFile), Encoding.UTF8);
                if (reader.ReadString() == "MTMFT1" && reader.ReadUInt64() == journalId)
                {
                    resume = reader.ReadInt64();
                    int count = reader.ReadInt32();
                    if (resume >= firstUsn && resume <= nextUsn && count is >= 0 and <= 30_000_000)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var n = new Node(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadString(), reader.ReadBoolean());
                            nodes[n.Id] = n;
                        }

                        incremental = true;
                    }
                }
            }
            catch (Exception ex)when (ex is IOException or ArgumentException)
            {
                nodes.Clear();
            }
        }

        var buffer = new byte[1024 * 1024];
        if (!incremental)
        {
            stage?.Invoke("枚举磁盘主文件表");
            nodes.Clear();
            var input = new byte[24];
            BitConverter.GetBytes(long.MaxValue).CopyTo(input, 16);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!DeviceIoControl(handle, 0x000900b3, input, input.Length, buffer, buffer.Length, out int returned, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 38)
                    {
                        break;
                    }

                    throw new Win32Exception(error, "枚举主文件表失败");
                }

                if (returned <= 8)
                {
                    break;
                }

                Parse(buffer, returned, nodes, false);
                Buffer.BlockCopy(buffer, 0, input, 0, 8);
                progress?.Invoke($"读取主文件表：{nodes.Count:N0} 项");
            }

            // 建表前记录日志位置，再重放其后的变更，避免建表期间的变更丢失。
            resume = nextUsn;
        }

        stage?.Invoke("读取增量更新日志");
        var read = new byte[40];
        bool namesChanged = session == null;
        BitConverter.GetBytes(0xffffffffu).CopyTo(read, 8);
        BitConverter.GetBytes(journalId).CopyTo(read, 32);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            BitConverter.GetBytes(resume).CopyTo(read, 0);
            if (!DeviceIoControl(handle, 0x000900bb, read, read.Length, buffer, buffer.Length, out int returned, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "读取增量日志失败，请重新建立索引");
            }

            if (returned < 8)
            {
                break;
            }

            long next = BitConverter.ToInt64(buffer, 0);
            namesChanged |= Parse(buffer, returned, nodes, true);
            if (next <= resume)
            {
                break;
            }

            resume = next;
            if (returned == 8)
            {
                break;
            }
        }

        if (!namesChanged && session != null)
        {
            sessions[stateFile] = session with
            {
                Position = resume
            };
            return session.Results;
        }

        var resolved = new Dictionary<ulong, string>();
        string? Resolve(ulong id, HashSet<ulong> visiting)
        {
            if (resolved.TryGetValue(id, out var cached))
            {
                return cached;
            }

            // 枚举结果不一定包含根目录自身；主文件表第 5 号记录固定代表卷根。
            if (IsVolumeRoot(id))
            {
                return resolved[id] = volume;
            }

            if (!nodes.TryGetValue(id, out var n) || !visiting.Add(id))
            {
                return null;
            }

            if (n.Parent == n.Id || n.Name == ".")
            {
                return resolved[id] = volume;
            }

            if (visiting.Count > 256)
            {
                return null;
            }

            var parent = Resolve(n.Parent, visiting);
            visiting.Remove(id);
            return parent == null ? null : resolved[id] = Path.Combine(parent, n.Name);
        }

        var result = new List<IndexedName>(nodes.Count);
        foreach (var n in nodes.Values)
        {
            token.ThrowIfCancellationRequested();
            var path = Resolve(n.Id, []);
            if (path != null && path != volume && !n.Name.StartsWith('$'))
            {
                result.Add(new IndexedName(path, n.Folder));
            }
        }

        stage?.Invoke("写入索引状态文件");
        using (var writer = new BinaryWriter(File.Create(stateFile + ".tmp"), new UTF8Encoding(false)))
        {
            writer.Write("MTMFT1");
            writer.Write(journalId);
            writer.Write(resume);
            writer.Write(nodes.Count);
            foreach (var n in nodes.Values)
            {
                writer.Write(n.Id);
                writer.Write(n.Parent);
                writer.Write(n.Name);
                writer.Write(n.Folder);
            }
        }

        SearchIndex.PublishSnapshot(stateFile + ".tmp", stateFile);
        sessions[stateFile] = new Session(journalId, resume, nodes, result);
        return result;
    }

    internal static bool IsVolumeRoot(ulong reference) => (reference & 0x0000ffffffffffffUL) == 5;

    private static bool Parse(byte[] bytes, int length, Dictionary<ulong, Node> nodes, bool changes)
    {
        bool changed = false;
        foreach (var item in UsnRecords.Read(bytes, length))
        {
            if (changes && (item.Reason & 0x200) != 0)
            {
                changed |= nodes.Remove(item.FileId);
            }
            else if (!changes || (item.Reason & 0x1000) == 0 || (item.Reason & 0x2000) != 0)
            {
                var node = new Node(item.FileId, item.ParentId, item.Name, item.Folder);
                changed |= !nodes.TryGetValue(item.FileId, out var previous) || node != previous;
                nodes[item.FileId] = node;
            }
        }

        return changed;
    }
}
