using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Threading;

namespace MTFileBrowser.App;

// The original pipe keeps its elevation check. This endpoint accepts only a local directory or file to locate.
internal static class LocationHandoff
{
    private const int MaximumBytes = 32768;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal IntPtr Descriptor;
        internal int InheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, IntPtr size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint instances, uint outSize, uint inSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    internal static bool Forward(string name, string? target, string[] args, SecurityIdentifier user, int session)
    {
        if (target == null || !IsLocalPath(target) || !HasOnlyLocationArguments(args, target))
        {
            return false;
        }

        var bytes = Utf8.GetBytes(target);
        if (bytes.Length > MaximumBytes) return false;

        using var identity = WindowsIdentity.GetCurrent();
        var securityLevel = IsAdministrator(identity) ? TokenImpersonationLevel.Identification : TokenImpersonationLevel.Impersonation;
        const PipeAccessRights rights = PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes
            | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize;
        using var pipe = new NamedPipeClientStream(".", name, rights, PipeOptions.Asynchronous, securityLevel, HandleInheritability.None);
        pipe.Connect(1500);
        // Check the endpoint before sending the path. A higher-privilege client only grants identification.
        if (!user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))
            || !GetNamedPipeServerSessionId(pipe.SafePipeHandle, out uint serverSession) || serverSession != session)
        {
            return false;
        }

        if (Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint receiver)) Native.AllowSetForegroundWindow(receiver);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, bytes.Length);
        bytes.CopyTo(frame.AsSpan(4));
        pipe.WriteAsync(frame, timeout.Token).AsTask().GetAwaiter().GetResult();
        var acknowledgement = new byte[1];
        pipe.ReadExactlyAsync(acknowledgement, timeout.Token).AsTask().GetAwaiter().GetResult();
        return acknowledgement[0] == 1;
    }

    internal static async Task Listen(string name, SecurityIdentifier user, int session, BrowserApplication app)
    {
        while (!app.Lifetime.IsCancellationRequested)
        {
            try
            {
                using var pipe = CreateListener(name, user);
                while (!app.Lifetime.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(app.Lifetime.Token);
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(4));
                        var request = await ReadRequest(pipe, user, session, timeout.Token);
                        bool accepted = false;
                        if (request is { } location)
                        {
                            accepted = await app.Dispatcher.InvokeAsync(() => app.HandleLocationHandoff(location.Directory, location.File), DispatcherPriority.Normal, timeout.Token).Task.Unwrap();
                        }

                        var reply = new byte[] { accepted ? (byte)1 : (byte)0 };
                        await pipe.WriteAsync(reply, timeout.Token);
                        // Disconnect would discard an unread reply. The client closes after reading it.
                        await pipe.ReadExactlyAsync(reply, timeout.Token);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or Win32Exception)
                    {
                        // A disconnected or malformed client must not stop the listener.
                    }
                    finally
                    {
                        pipe.Disconnect();
                    }
                }
            }
            catch (OperationCanceledException) when (app.Lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                app.Store.Log(ex, "监听跨权限定位请求");
                try { await Task.Delay(TimeSpan.FromSeconds(3), app.Lifetime.Token); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private static NamedPipeServerStream CreateListener(string name, SecurityIdentifier user)
    {
        // Give this one endpoint a medium integrity label. The DACL omits the right to create another pipe instance.
        string sddl = $"O:{user}D:P(A;;0x0012019B;;;{user})S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            const uint duplex = 3, overlapped = 0x40000000, firstInstance = 0x00080000, rejectRemoteClients = 8;
            var handle = CreateNamedPipe(@"\\.\pipe\" + name, duplex | overlapped | firstInstance, rejectRemoteClients, 1, 4096, 4096, 0, ref security);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            try { return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    private static async Task<(string Directory, string? File)?> ReadRequest(NamedPipeServerStream pipe, SecurityIdentifier user, int session, CancellationToken token)
    {
        if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint clientSession) || clientSession != session) return null;
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MaximumBytes) return null;

        var payload = new byte[size];
        await pipe.ReadExactlyAsync(payload, token);
        string path = Utf8.GetString(payload);
        if (!IsLocalPath(path)) return null;

        using var server = WindowsIdentity.GetCurrent();
        bool serverIsAdministrator = IsAdministrator(server);
        (string Directory, string? File)? result = null;
        bool authorized = false;
        bool validateWithServerToken = false;
        pipe.RunAsClient(() =>
        {
            using var caller = WindowsIdentity.GetCurrent(true);
            if (caller?.User?.Equals(user) != true) return;
            authorized = true;
            // An ordinary server never uses an elevated caller's token to access a path.
            validateWithServerToken = !serverIsAdministrator || IsAdministrator(caller);
            if (!validateWithServerToken && caller.ImpersonationLevel == TokenImpersonationLevel.Impersonation)
            {
                result = Resolve(path);
            }
        });
        return authorized && validateWithServerToken ? Resolve(path) : result;
    }

    private static bool IsAdministrator(WindowsIdentity identity) =>
        new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

    private static bool IsLocalPath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'
        && path.AsSpan(2).IndexOfAny(':', '\0') < 0 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0
        && !path.Contains('*') && !path.Contains('?') && !path.Contains('"');

    private static (string Directory, string? File)? Resolve(string path)
    {
        path = Path.GetFullPath(path);
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return null;
        if (CanAccess(path, directory: true)) return (path, null);
        string? parent = Path.GetDirectoryName(path);
        return parent != null && CanAccess(parent, directory: true) && CanAccess(path, directory: false) ? (parent, path) : null;
    }

    private static bool CanAccess(string path, bool directory)
    {
        const uint readAttributes = 0x80, listDirectory = 1, backupSemantics = 0x02000000;
        if ((File.GetAttributes(path) & FileAttributes.Directory) != (directory ? FileAttributes.Directory : 0)) return false;
        using var file = CreateFile(path, readAttributes | (directory ? listDirectory : 0), 7, IntPtr.Zero, 3, backupSemantics, IntPtr.Zero);
        if (file.IsInvalid) return false;
        var name = new StringBuilder(MaximumBytes);
        uint length = GetFinalPathNameByHandle(file, name, (uint)name.Capacity, 0);
        return length > 4 && length < name.Capacity && name.ToString().StartsWith(@"\\?\", StringComparison.Ordinal)
            && Locations.Same(path, name.ToString()[4..]);
    }

    private static bool HasOnlyLocationArguments(string[] args, string target)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--open" or "--profile")
            {
                if (++i == args.Length) return false;
                continue;
            }
            if (arg != target && arg is not ("--shell-open" or "--verb=open" or "--verb=explore" or "--verb=opennewtab" or "--verb=opennewwindow" or "--verb=opennewprocess"))
            {
                return false;
            }
        }
        return true;
    }
}
