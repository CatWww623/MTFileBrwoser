using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MTFileBrowser.App;
internal sealed record UndoEntry(string Operation, string Source, string Destination, DateTime Time, Func<bool>? CanUndo = null);
internal static class FileOperations
{
    internal static readonly List<List<UndoEntry>> Undo = [];
    internal static bool UndoRunning;
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint name, out IntPtr result);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IProgressSink sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetProgressDialog([MarshalAs(UnmanagedType.IUnknown)] object dialog);
        void SetProperties([MarshalAs(UnmanagedType.IUnknown)] object properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IProgressSink? sink);
        void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IProgressSink? sink);
        void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IProgressSink? sink);
        void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destination);
        void DeleteItem(IShellItem item, IProgressSink? sink);
        void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IProgressSink? sink);
        [PreserveSig]
        int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink
    {
        [PreserveSig]
        int StartOperations();
        [PreserveSig]
        int FinishOperations(int result);
        [PreserveSig]
        int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig]
        int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig]
        int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig]
        int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig]
        int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig]
        int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig]
        int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig]
        int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        [PreserveSig]
        int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig]
        int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);
        [PreserveSig]
        int UpdateProgress(uint total, uint done);
        [PreserveSig]
        int ResetTimer();
        [PreserveSig]
        int PauseTimer();
        [PreserveSig]
        int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Sink(HashSet<string>? completedPaths, DeleteBatch? deletion, bool allowDeleteUndo) : IProgressSink
    {
        internal readonly List<UndoEntry> Records = deletion?.Undo ?? [];
        private readonly HashSet<string> preexisting = new(StringComparer.OrdinalIgnoreCase);
        internal int DeleteError;
        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint f, IShellItem i, string n) => 0;
        private int ObserveDestination(IShellItem source, IShellItem destination, string name)
        {
            try
            {
                string path = Path.Combine(Name(destination), string.IsNullOrEmpty(name) ? Path.GetFileName(Name(source)) : name);
                if (File.Exists(path) || Directory.Exists(path))
                {
                    preexisting.Add(path);
                }
            }
            catch
            {
            }

            return 0;
        }

        public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) => ObserveDestination(i, d, n);
        public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) => ObserveDestination(i, d, n);
        public int PreDeleteItem(uint f, IShellItem i) => 0;
        public int PreNewItem(uint f, IShellItem d, string n) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
        private int Record(string op, IShellItem source, IShellItem? destination, int result)
        {
            if (result >= 0 && result != 0x00270005 && destination != null)
            {
                try
                {
                    string created = Name(destination);
                    if (op is "copy" or "move")
                    {
                        completedPaths?.Add(created);
                    }
                    // 覆盖或合并已有目标时，不能把删除新目标当成恢复旧内容。
                    if (!preexisting.Contains(created))
                    {
                        Records.Add(new UndoEntry(op, Name(source), created, DateTime.Now));
                    }
                }
                catch
                {
                }
            }

            return 0;
        }

        public int PostRenameItem(uint f, IShellItem i, string n, int r, IShellItem? c) => Record("move", i, c, r);
        internal bool TransferIncomplete { get; private set; }

        private int RecordTransfer(string operation, IShellItem source, IShellItem? created, int result)
        {
            TransferIncomplete |= result < 0 || result == 0x00270005 || created == null;
            return Record(operation, source, created, result);
        }

        public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => RecordTransfer("move", i, c, r);
        public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => RecordTransfer("copy", i, c, r);
        public int PostDeleteItem(uint f, IShellItem i, int r, IShellItem? c)
        {
            if (r < 0)
            {
                DeleteError = r;
            }
            if (deletion != null)
            {
                try
                {
                    // 回收成功时，系统可返回“不再处理子项”并同时给出回收站目标。
                    deletion.Record(Name(i), r == 0x00270008 && c != null ? 0 : r);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
                {
                    // 未收到可识别的回调时保留“未确认”，不推断成功。
                }
            }
            return allowDeleteUndo ? Record("delete", i, c, r) : 0;
        }
        internal int? NewItemResult { get; private set; }

        public int PostNewItem(uint f, IShellItem d, string n, string? t, uint a, int r, IShellItem? c)
        {
            NewItemResult = r;
            return Record("copy", d, c, r);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateItemFromIDList(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    private static IShellItem RecycledItem(string identity)
    {
        var pidl = RecycleItem.Allocate(identity);
        try
        {
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromIDList(pidl, ref iid, out var item);
            return item;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static IShellItem Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
        return item;
    }

    private static string Name(IShellItem item)
    {
        item.GetDisplayName(0x80028000, out var ptr);
        try
        {
            return Marshal.PtrToStringUni(ptr) ?? "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    internal static Task<List<UndoEntry>> Execute(IntPtr hwnd, string operation, string[] paths, string? destination = null, string? newName = null, HashSet<string>? completedPaths = null, DeleteBatch? deletion = null, Action<bool>? report = null, Action<bool>? transferIncomplete = null, FastTransferProgress? fast = null, Func<bool>? canStart = null)
    {
        if (operation == "move" && destination != null && newName == null)
        {
            paths = MoveSources(paths, destination);
        }

        if (paths.Length == 0 && operation is "move" or "copy" or "delete" or "delete-permanent" or "purge" or "rename")
        {
            return Task.FromResult<List<UndoEntry>>([]);
        }

        var queue = operation switch
        {
            "delete" or "delete-permanent" or "purge" => ShellQueue.Delete,
            "move" or "copy" => ShellQueue.Transfer,
            _ => ShellQueue.Change
        };
        var claims = Claims(operation, paths, destination, newName);
        return ShellAccess.Queues.Submit(queue, () =>
        {
            if (canStart?.Invoke() == false)
            {
                throw new IOException("目标项目在复制后发生变化，已保留现有数据");
            }

            if (fast != null && destination != null && newName == null && operation is "copy" or "move"
                && FastTransfer.TryRun(operation, paths, destination, completedPaths, transferIncomplete, fast) is { } fastResult)
            {
                return fastResult;
            }

            fast?.Token.ThrowIfCancellationRequested();
            var objects = new List<object>();
            IFileOperation? op = null;
            var sink = new Sink(completedPaths, deletion, operation is not ("delete-permanent" or "purge"));
            try
            {
                op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
                op.SetOwnerWindow(hwnd);
                // 界面已确认彻底删除。跳过回收站、撤销和未选中的关联项目。
                uint flags = operation switch
                {
                    "delete-permanent" => 0x10u | 0x2000,
                    "purge" => 0x10u,
                    _ => 0x40 | 0x4000 | 0x20000000 | 0x80000
                };
                // 批量删除由 MTF 汇总逐项错误，保留系统的确认和取消。
                op.SetOperationFlags(deletion == null ? flags : flags | 0x400u);
                op.Advise(sink, out uint cookie);
                IShellItem? target = destination == null ? null : Item(destination);
                if (target != null)
                {
                    objects.Add(target);
                }

                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (destination != null && operation == "copy" && paths.Any(path => IsInDestination(path, destination)))
                {
                    reserved.UnionWith(Directory.EnumerateFileSystemEntries(destination).Select(Path.GetFileName)!);
                    reserved.UnionWith(paths.Select(path => Path.GetFileName(path.TrimEnd('\\', '/'))));
                }

                foreach (var path in paths)
                {
                    if (deletion != null)
                    {
                        try
                        {
                            var selected = Item(path);
                            objects.Add(selected);
                            op.DeleteItem(selected, null);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
                        {
                            deletion.Record(path, ex.HResult);
                        }
                        continue;
                    }
                    bool sameDirectory = destination != null && (operation is "copy" or "move") && IsInDestination(path, destination);
                    var source = operation == "purge" ? RecycledItem(path) : Item(path);
                    objects.Add(source);
                    switch (operation)
                    {
                        case "copy":
                            op.CopyItem(source, target!, sameDirectory ? CopyName(path, reserved) : null, null);
                            break;
                        case "move":
                            op.MoveItem(source, target!, newName, null);
                            break;
                        case "purge":
                        case "delete":
                        case "delete-permanent":
                            op.DeleteItem(source, null);
                            break;
                        case "rename":
                            op.RenameItem(source, newName!, null);
                            break;
                    }
                }

                if (operation == "folder" || operation == "file")
                {
                    op.NewItem(target!, operation == "folder" ? 0x10u : 0x80u, newName!, null, null);
                }

                int result = op.PerformOperations();
                op.GetAnyOperationsAborted(out bool aborted);
                op.Unadvise(cookie);
                if (deletion != null)
                {
                    deletion.Finish(result, aborted);
                    return sink.Records;
                }
                transferIncomplete?.Invoke(aborted || result < 0 || sink.TransferIncomplete);
                CheckResult(result, aborted, Math.Max(sink.Records.Count, completedPaths?.Count ?? 0));
                if (operation == "purge")
                {
                    Marshal.ThrowExceptionForHR(sink.DeleteError);
                }
                if (operation is "folder" or "file" && sink.Records.Count == 0)
                {
                    Marshal.ThrowExceptionForHR(sink.NewItemResult ?? 0);
                    if (sink.NewItemResult == 0x00270005)
                    {
                        throw new OperationCanceledException("已跳过新建");
                    }

                    throw new IOException("Windows 未确认创建 " + Path.Combine(destination!, newName!));
                }

                return sink.Records;
            }
            finally
            {
                foreach (var value in objects)
                {
                    ShellAccess.Release(value);
                }

                ShellAccess.Release(op);
            }
        }, claims, report);
    }

    internal static FileOperationPaths Claims(string operation, string[] paths, string? destination, string? name)
    {
        if (operation == "purge")
        {
            return new([], paths.Select(path => "回收站\\" + path));
        }

        static string Key(string path) => Locations.Normalize(path).TrimEnd('\\');
        string[] sources = paths.Select(Key).ToArray();
        if (operation is "copy" or "move")
        {
            // 同目录复制需要为自动编号保留目录；其它传输只占用实际写入的目标。
            string[] targets = operation == "copy" && paths.Any(path => IsInDestination(path, destination!))
                ? [Key(destination!)]
                : paths.Select(path => Key(Path.Combine(destination!, name ?? Path.GetFileName(path.TrimEnd('\\', '/'))))).ToArray();
            return operation == "copy" ? new(sources, targets) : new([], sources.Concat(targets));
        }

        if (operation is "file" or "folder")
        {
            return new([], [Key(Path.Combine(destination!, name!))]);
        }

        if (operation == "rename")
        {
            return new([], sources.Concat(paths.Select(path => Key(Path.Combine(Path.GetDirectoryName(path)!, name!)))));
        }

        return new([], sources);
    }

    private static bool IsInDestination(string source, string destination) => Path.GetDirectoryName(source.TrimEnd('\\', '/')) is { } parent && Locations.Same(parent, destination);
    internal static string[] MoveSources(string[] paths, string destination) => paths.Where(path => !IsInDestination(path, destination)).ToArray();

    private static string CopyName(string source, HashSet<string> occupied)
    {
        string name = Path.GetFileName(source.TrimEnd('\\', '/'));
        string extension = Directory.Exists(source) ? "" : Path.GetExtension(name);
        if (extension.Length == name.Length)
        {
            extension = "";
        }

        string stem = name[..(name.Length - extension.Length)];
        for (int i = 1; ; i++)
        {
            string candidate = stem + "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + extension;
            if (occupied.Add(candidate))
            {
                return candidate;
            }
        }
    }

    internal static void CheckResult(int result, bool aborted, int completed)
    {
        bool cancelled = unchecked((uint)result) is 0x80270000 or 0x80270001 or 0x800704c7;
        if (result < 0 && !cancelled)
        {
            Marshal.ThrowExceptionForHR(result);
        }

        if ((cancelled || aborted) && completed == 0)
        {
            throw new OperationCanceledException("操作已取消");
        }
    }
}
