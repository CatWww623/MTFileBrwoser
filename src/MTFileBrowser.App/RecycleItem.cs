using System.Runtime.InteropServices;

namespace MTFileBrowser.App;
internal static class RecycleItem
{
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr pidl);
    [DllImport("shell32.dll")]
    private static extern uint ILGetSize(IntPtr pidl);

    // 快照来自回收站枚举的 Shell 对象，可以跨线程重建，不持有枚举线程的 COM 对象。
    internal static string Capture(object item)
    {
        SHGetIDListFromObject(item, out var pidl);
        try
        {
            var bytes = new byte[checked((int)ILGetSize(pidl))];
            Marshal.Copy(pidl, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    internal static DateTime? ReadDeletedAtUtc(dynamic item)
    {
        try
        {
            // Shell 自动化返回的删除日期是 UTC，但 DateTime 未标记时区。
            object? value = item.ExtendedProperty("System.Recycle.DateDeleted");
            return value is DateTime date && date != DateTime.FromOADate(0) ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    internal static IntPtr Allocate(string identity)
    {
        var bytes = Convert.FromBase64String(identity);
        var pidl = Marshal.AllocCoTaskMem(bytes.Length);
        Marshal.Copy(bytes, 0, pidl, bytes.Length);
        return pidl;
    }
}
