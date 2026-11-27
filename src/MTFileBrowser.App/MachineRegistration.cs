using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MTFileBrowser.App;

internal static class MachineRegistration
{
    internal const string Metadata = @"SOFTWARE\MTFileBrowser\MachineRegistration";
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MTFileBrowser");
    internal static readonly string Exe = Path.Combine(Home, "MTFileBrowser.exe");
    internal static readonly string Data = Path.Combine(Home, "data");
    private const string Verb = "MTFileBrowser.Open";
    private const string Classes = @"SOFTWARE\Classes\";
    internal static string? Origin => Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + Metadata, "Portable", null) as string;
    internal static bool Enabled => Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + Metadata, "Enabled", 0), 1);
    internal static bool VerbsInstalled => Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + Metadata, "VerbRevision", 0), 1);
    internal static bool Pending => Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + Metadata, "Original", null) != null;

    private sealed record Value(string Path, string Name, string Target, bool HadKey, bool HadValue, string? Original, RegistryValueKind Kind);

    private static IEnumerable<(string Path, string Name, string Target)> Targets()
    {
        string command = TakeoverService.Command(Exe, Data);
        foreach (string name in new[] { "Directory", "Drive", "Folder" })
        {
            string shell = Classes + name + @"\shell";
            yield return (shell + @"\" + Verb, "", "在 MTFileBrowser 中打开");
            yield return (shell + @"\" + Verb + @"\command", "", command);
            yield return (shell, "", Verb);
        }
        foreach (string verb in new[] { "explore", "open", "opennewtab", "opennewwindow", "opennewprocess" })
        {
            string path = Classes + @"Folder\shell\" + verb + @"\command";
            yield return (path, "", TakeoverService.Command(Exe, Data, verb));
            yield return (path, "DelegateExecute", "");
        }
    }

    private static Value Read(RegistryKey machine, string path, string name, string target)
    {
        using var key = machine.OpenSubKey(path);
        bool exists = key != null && key.GetValueNames().Contains(name);
        var kind = exists ? key!.GetValueKind(name) : RegistryValueKind.String;
        if (exists && kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
        {
            throw new IOException("不支持的现有注册表值类型：" + path);
        }
        return new(path, name, target, key != null, exists, key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, kind);
    }

    private sealed record UserDefaults(string Sid, Value[] Values);

    private static void MigrateUserDefaults(RegistryKey meta, string sid)
    {
        using var user = Registry.Users.OpenSubKey(sid, true) ?? throw new IOException("当前用户的注册表尚未加载");
        string? journal = meta.GetValue("UserDefaults") as string;
        UserDefaults backup;
        if (journal != null)
        {
            backup = JsonSerializer.Deserialize<UserDefaults>(journal)!;
            if (sid != backup.Sid)
            {
                throw new IOException("先前用户的关联恢复记录尚在使用");
            }
        }
        else
        {
            var values = new List<Value>();
            foreach (string type in new[] { "Folder", "Directory", "Drive" })
            {
                var value = Read(user, Classes + type + @"\shell", "", Verb);
                if (value.HadValue && value.Original is "" or "none")
                {
                    values.Add(value);
                }
            }
            string path = Classes + @"Folder\shell\opennewwindow\command";
            var command = Read(user, path, "", TakeoverService.Command(Exe, Data));
            var handler = Read(user, path, "DelegateExecute", "");
            if (string.IsNullOrEmpty(command.Original) && (string.IsNullOrEmpty(handler.Original) || string.Equals(handler.Original, "{11dbb47c-a525-400b-9e80-a54615a090c0}", StringComparison.OrdinalIgnoreCase)))
            {
                values.AddRange(new[] { command, handler }.Where(v => v.HadValue));
            }
            backup = new UserDefaults(sid, values.ToArray());
            meta.SetValue("UserDefaults", JsonSerializer.Serialize(backup));
            meta.Flush();
        }
        foreach (var value in backup.Values)
        {
            using var key = user.OpenSubKey(value.Path, true);
            if (key?.GetValue(value.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string == value.Original)
            {
                key.DeleteValue(value.Name, false);
            }
        }
    }

    private static void RestoreUserDefaults(RegistryKey meta)
    {
        if (meta.GetValue("UserDefaults") is not string journal)
        {
            return;
        }
        var backup = JsonSerializer.Deserialize<UserDefaults>(journal)!;
        using var user = Registry.Users.OpenSubKey(backup.Sid, true) ?? throw new IOException("需要原用户登录一次才能恢复其原关联，已保留恢复记录");
        foreach (var value in backup.Values)
        {
            using var key = user.CreateSubKey(value.Path);
            if (!key.GetValueNames().Contains(value.Name))
            {
                key.SetValue(value.Name, value.Original!, value.Kind);
            }
        }
        meta.DeleteValue("UserDefaults", false);
    }

    internal static void Apply(bool install, string? userSid = null)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var meta = machine.CreateSubKey(Metadata);
        string? journal = meta.GetValue("Original") as string;
        if (journal == null && !install)
        {
            return;
        }
        var values = journal == null ? Targets().Select(t => Read(machine, t.Path, t.Name, t.Target)).ToArray() : JsonSerializer.Deserialize<Value[]>(journal)!;
        if (install && journal == null && values.Any(v => v.HadKey && v.Path.Contains(@"\" + Verb, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException("全机接管命令已存在且没有匹配的恢复记录");
        }
        bool upgrading = install && journal != null && Enabled;
        var previous = upgrading ? Targets().Select(t => Read(machine, t.Path, t.Name, t.Target)).ToArray() : [];
        if (install)
        {
            // 升级时保留首次接管前的原值，仅为新纳入的入口补采快照。
            values = Targets().Select(t => values.FirstOrDefault(v => v.Path == t.Path && v.Name == t.Name) is { } old ? old with { Target = t.Target } : Read(machine, t.Path, t.Name, t.Target)).ToArray();
            meta.SetValue("Original", JsonSerializer.Serialize(values));
            meta.Flush();
        }
        if (install)
        {
            try
            {
                foreach (var value in values)
                {
                    try
                    {
                        using var key = machine.CreateSubKey(value.Path);
                        key.SetValue(value.Name, value.Target, RegistryValueKind.String);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        throw new IOException($"系统拒绝写入 HKEY_LOCAL_MACHINE\\{value.Path}（{(value.Name.Length == 0 ? "默认值" : value.Name)}）：{ex.Message}");
                    }
                }
                MigrateUserDefaults(meta, userSid ?? throw new IOException("缺少启用用户的标识"));
                Verify(values, true);
                meta.SetValue("VerbRevision", 1);
                meta.SetValue("Enabled", 1);
            }
            catch
            {
                if (upgrading)
                {
                    RestoreValues(machine, previous);
                    Verify(previous, false);
                    meta.SetValue("Original", journal!);
                    meta.Flush();
                }
                else
                {
                    Apply(false);
                }
                throw;
            }
        }
        else
        {
            RestoreValues(machine, values);
            RestoreUserDefaults(meta);
            Verify(values, false);
            meta.DeleteValue("VerbRevision", false);
            meta.SetValue("Enabled", 0);
            meta.DeleteValue("Original", false);
        }
        Notify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void RestoreValues(RegistryKey machine, Value[] values)
    {
        foreach (var value in values.Reverse())
        {
            using var key = machine.OpenSubKey(value.Path, true);
            var current = key?.GetValue(value.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            bool previousCommand = value.Path == Classes + @"Folder\shell\opennewwindow\command" && value.Name == "" && current == TakeoverService.Command(Exe, Data);
            if (current == value.Original && value.HadValue == (current != null) && (!value.HadValue || key!.GetValueKind(value.Name) == value.Kind))
            {
                continue;
            }
            if (current != value.Target && !previousCommand)
            {
                continue;
            }
            if (value.HadValue)
            {
                key!.SetValue(value.Name, value.Original!, value.Kind);
            }
            else
            {
                key!.DeleteValue(value.Name, false);
            }
        }
        foreach (var value in values.Where(v => !v.HadKey).OrderByDescending(v => v.Path.Length))
        {
            using var key = machine.OpenSubKey(value.Path);
            if (key is { SubKeyCount: 0, ValueCount: 0 })
            {
                machine.DeleteSubKey(value.Path, false);
            }
        }
    }

    private static void Verify(Value[] values, bool install)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var merged = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            foreach (var value in values)
            {
                if (install && Read(merged, value.Path[Classes.Length..], value.Name, value.Target).Original != value.Target)
                {
                    throw new IOException($"当前用户实际生效的入口不一致：{view} {value.Path} ({value.Name})");
                }
                var actual = Read(machine, value.Path, value.Name, value.Target);
                if (install ? actual.Original != value.Target : actual.Original != value.Original || actual.HadValue != value.HadValue || actual.HadValue && actual.Kind != value.Kind)
                {
                    throw new IOException($"系统入口回读不一致：{view} {value.Path} ({value.Name})");
                }
            }
        }
    }

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void Notify(uint evt, uint flags, IntPtr first, IntPtr second);
}
