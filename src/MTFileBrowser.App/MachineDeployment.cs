using Microsoft.Win32;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace MTFileBrowser.App;

internal static class MachineDeployment
{
    internal static bool Same(string? a, string? b) => a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    private static string Self => Environment.ProcessPath!;
    private static bool DataReady => Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + MachineRegistration.Metadata, "DataReady", 0), 1);

    internal static Process Start(string exe, bool elevated, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = elevated };
        if (elevated)
        {
            info.Verb = "runas";
        }
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return Process.Start(info) ?? throw new IOException("未能启动 " + exe);
    }

    internal static int? Handle(string[] args)
    {
        string? mode = args.FirstOrDefault();
        try
        {
            switch (mode)
            {
                case "--machine-enable-helper" when args.Length == 3 && Guid.TryParseExact(args[1], "N", out _):
                    using (var ready = EventWaitHandle.OpenExisting("Local\\MTFileBrowser.Ready." + args[1]))
                    using (var cancelled = EventWaitHandle.OpenExisting("Local\\MTFileBrowser.Cancel." + args[1]))
                    using (var complete = EventWaitHandle.OpenExisting("Local\\MTFileBrowser.Copied." + args[1]))
                    {
                        Prepare();
                        ready.Set();
                        int result = WaitHandle.WaitAny([complete, cancelled], TimeSpan.FromMinutes(15));
                        if (result == 1)
                        {
                            return 1;
                        }
                        if (result != 0)
                        {
                            throw new IOException("等待共享数据迁移完成超时，系统入口尚未切换");
                        }
                        using var meta = Registry.LocalMachine.CreateSubKey(MachineRegistration.Metadata);
                        MachineRegistration.Apply(true, new SecurityIdentifier(args[2]).Value);
                        meta.SetValue("DataReady", 1);
                    }
                    return 0;
                case "--machine-restore":
                    MachineRegistration.Apply(false);
                    return 0;
                case "--machine-coordinate" when args.Length == 4:
                    Coordinate(int.Parse(args[1]), args[2], args[3] == "1");
                    return 0;
            }
            if (!args.Contains("--profile") && MachineRegistration.Origin is { } origin && Same(origin, Self) && DataReady && !Same(Self, MachineRegistration.Exe))
            {
                Start(MachineRegistration.Exe, false, args).Dispose();
                return 0;
            }
            return null;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.GetBaseException().Message, "全机接管操作未完成", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static void Coordinate(int ownerId, string source, bool restoreLegacy)
    {
        try
        {
            try
            {
                using var owner = Process.GetProcessById(ownerId);
                if (!owner.WaitForExit(30000))
                {
                    throw new IOException("原程序仍在保存配置");
                }
            }
            catch (ArgumentException)
            {
                // 主进程已经退出。
            }
            string nonce = Guid.NewGuid().ToString("N");
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\MTFileBrowser.Ready." + nonce);
            using var cancelled = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\MTFileBrowser.Cancel." + nonce);
            using var copied = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\MTFileBrowser.Copied." + nonce);
            using var helper = Start(DataReady ? MachineRegistration.Exe : Self, true, "--machine-enable-helper", nonce, WindowsIdentity.GetCurrent().User!.Value);
            long deadline = Environment.TickCount64 + 90000;
            while (!ready.WaitOne(100))
            {
                if (helper.HasExited || Environment.TickCount64 > deadline)
                {
                    throw new IOException("未完成全机程序目录准备");
                }
            }
            if (!DataReady && !Same(source, MachineRegistration.Data))
            {
                try
                {
                    SharedDataAccess.Run(() =>
                    {
                        CopyData(source, MachineRegistration.Data);
                        return true;
                    });
                }
                catch
                {
                    cancelled.Set();
                    throw;
                }
            }
            copied.Set();
            helper.WaitForExit();
            if (helper.ExitCode != 0 || !MachineRegistration.Enabled)
            {
                throw new IOException("机器级关联未通过校验");
            }
            Start(MachineRegistration.Exe, false).Dispose();
        }
        catch (Exception ex)
        {
            new SettingsStore(source).Log(ex, "迁移全机共享数据");
            if (!MachineRegistration.Enabled)
            {
                Start(Self, false, "--profile", source, restoreLegacy ? "--recover-legacy-takeover" : "--open-settings").Dispose();
            }
            throw;
        }
    }

    private static void CopyData(string from, string to)
    {
        var files = new List<(string Path, string Relative)>();
        void Scan(string folder)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = File.GetAttributes(path);
                string relative = Path.GetRelativePath(from, path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException("数据包含重解析点，需核对迁移位置：" + path);
                }
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    GuardDirectory(Path.Combine(to, relative));
                    Scan(path);
                }
                else
                {
                    files.Add((path, relative));
                }
            }
        }
        Scan(from);
        foreach (var (path, relative) in files)
        {
            string target = Path.Combine(to, relative);
            if (File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("共享数据目标为链接：" + target);
            }
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string stage = target + "." + Guid.NewGuid().ToString("N") + ".new";
            using (var output = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }
            input.Position = 0;
            using (var verify = File.OpenRead(stage))
            {
                if (!SHA256.HashData(input).SequenceEqual(SHA256.HashData(verify)))
                {
                    throw new IOException("迁移校验失败：" + relative);
                }
            }
            File.Move(stage, target, true);
        }
    }

    private static void GuardDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("全机程序目录存在链接：" + path);
        }
    }

    private static void Prepare()
    {
        GuardDirectory(MachineRegistration.Home);
        using var meta = Registry.LocalMachine.CreateSubKey(MachineRegistration.Metadata);
        string origin = meta.GetValue("Portable") as string ?? Self;
        if (!Same(Self, MachineRegistration.Exe) && !Same(origin, Self))
        {
            throw new IOException("全机程序已绑定另一个便携位置：" + origin);
        }
        if (!DataReady && !Same(Self, MachineRegistration.Exe))
        {
            InstallBinary(Self);
        }
        GuardDirectory(MachineRegistration.Data);
        var data = new DirectoryInfo(MachineRegistration.Data);
        var security = data.GetAccessControl();
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute | FileSystemRights.Write, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
        data.SetAccessControl(security);
        meta.SetValue("Portable", origin);
    }

    private static bool Matching(string source, string target)
    {
        if (!File.Exists(target))
        {
            return false;
        }
        using var first = File.OpenRead(source);
        using var second = File.OpenRead(target);
        return first.Length == second.Length && SHA256.HashData(first).SequenceEqual(SHA256.HashData(second));
    }

    private static void InstallBinary(string source)
    {
        string target = MachineRegistration.Exe;
        if (Matching(source, target))
        {
            return;
        }
        string stage = Path.Combine(MachineRegistration.Home, Guid.NewGuid().ToString("N") + ".new");
        File.Copy(source, stage);
        if (!Matching(source, stage))
        {
            throw new IOException("新程序复制后校验失败");
        }
        if (File.Exists(target))
        {
            File.Replace(stage, target, target + ".previous");
        }
        else
        {
            File.Move(stage, target);
        }
        if (!Matching(source, target))
        {
            throw new IOException("全机程序版本校验失败");
        }
    }
}
