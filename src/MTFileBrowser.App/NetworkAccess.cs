using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MTFileBrowser.App;
internal static class NetworkAccess
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetworkResource
    {
        public uint Scope;
        public uint Type;
        public uint DisplayType;
        public uint Usage;
        public string? Local;
        public string Remote;
        public string? Comment;
        public string? Provider;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo
    {
        public string Name;
        public uint Type;
        public string? Remark;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection3(IntPtr owner, ref NetworkResource resource, string? password, string? user, uint flags);
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, int level, out IntPtr buffer, int preferredLength, out int entries, out int total, ref int resume);
    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
    internal static List<FileEntry> ReadServer(string location, CancellationToken token)
    {
        string server = "\\\\" + Locations.NetworkParts(location)[0];
        var result = new List<FileEntry>();
        int resume = 0;
        int status;
        do
        {
            token.ThrowIfCancellationRequested();
            status = NetShareEnum(server, 1, out var buffer, -1, out int count, out _, ref resume);
            try
            {
                if (status != 0 && status != 234)
                {
                    throw new Win32Exception(status);
                }

                int size = Marshal.SizeOf<ShareInfo>();
                for (int index = 0; index < count; index++)
                {
                    var share = Marshal.PtrToStructure<ShareInfo>(IntPtr.Add(buffer, index * size));
                    if ((share.Type & 0xffff) == 0 && !share.Name.EndsWith('$'))
                    {
                        result.Add(new FileEntry(share.Name, server + "\\" + share.Name, true, Kind: "网络共享"));
                    }
                }
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    NetApiBufferFree(buffer);
                }
            }
        }
        while (status == 234);
        return result.OrderBy(entry => entry.Name).ToList();
    }

    internal static bool NeedsAuthentication(Exception error)
    {
        int code = error is Win32Exception native ? native.NativeErrorCode : error.HResult & 0xffff;
        return code is 5 or 65 or 86 or 1244 or 1272 or 1326 or 1327 or 1328 or 1329 or 1330 or 1331 or 1385 or 1907;
    }

    internal static async Task<T> Read<T>(string location, IntPtr owner, CancellationToken token, Func<Task<T>> read, Func<string, Task<int>>? authenticate = null)
    {
        try
        {
            return await read();
        }
        catch (Exception error)when (Locations.IsNetwork(location) && !Locations.IsLinuxShare(location) && NeedsAuthentication(error) && owner != IntPtr.Zero)
        {
            token.ThrowIfCancellationRequested();
            string resource = Locations.NetworkResource(location);
            int status = authenticate != null ? await authenticate(resource) : await ShellAccess.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var target = new NetworkResource
                {
                    Type = 1,
                    Remote = resource
                };
                // 由系统对话框处理凭据，不读取或存储用户密码，也不映射盘符。
                return WNetAddConnection3(owner, ref target, null, null, 0x8 | 0x10);
            });
            if (status == 1223)
            {
                throw new OperationCanceledException("已取消网络登录");
            }

            if (status != 0)
            {
                throw new Win32Exception(status, "网络认证未完成：" + new Win32Exception(status).Message);
            }

            token.ThrowIfCancellationRequested();
            return await read();
        }
    }
}
