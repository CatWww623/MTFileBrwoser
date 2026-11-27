using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace MTFileBrowser.App;

internal static class SharedDataAccess
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, uint disableCount, ref SidAndAttributes disabled, uint privileges, IntPtr deleted, uint restrictCount, ref SidAndAttributes restricted, out SafeAccessTokenHandle result);

    internal static T Run<T>(Func<T> operation)
    {
        using var current = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return operation();
        }
        // 在切换令牌前完成系统加密提供程序的首次加载，文件读写仍在受限上下文执行。
        _ = System.Security.Cryptography.SHA256.HashData(Stream.Null);
        IntPtr admins = CopySid(WellKnownSidType.BuiltinAdministratorsSid);
        IntPtr users = CopySid(WellKnownSidType.BuiltinUsersSid);
        try
        {
            var disabled = new SidAndAttributes { Sid = admins };
            var restricted = new SidAndAttributes { Sid = users };
            // 关闭管理权限，并要求写目标本身也允许普通用户写入。
            if (!CreateRestrictedToken(current.AccessToken, 0x01 | 0x08, 1, ref disabled, 0, IntPtr.Zero, 1, ref restricted, out var token))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            using (token)
            {
                return WindowsIdentity.RunImpersonated(token, operation);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(users);
            Marshal.FreeHGlobal(admins);
        }
    }

    private static IntPtr CopySid(WellKnownSidType type)
    {
        var sid = new SecurityIdentifier(type, null);
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        IntPtr result = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, result, bytes.Length);
        return result;
    }
}
