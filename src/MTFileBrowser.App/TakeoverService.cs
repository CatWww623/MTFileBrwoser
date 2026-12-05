using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed record RegistryTextValue(bool Exists, string? Value, RegistryValueKind Kind);
internal sealed record RegistryCommandBackup(bool KeyExisted, RegistryTextValue Default, RegistryTextValue Delegate);
internal sealed record RegistryBackup(string ClassName, bool HadDefault, string? Previous, string Command, RegistryCommandBackup? NewWindow = null);
internal sealed record ExplorerHandoffReceipt(MainWindow Target, ForegroundRetryOutcome Foreground, Func<bool> StillReady);
internal sealed class TakeoverService : IDisposable
{
    internal const string DefaultRegistryBase = "Software\\Classes";
    private const string Verb = "MTFileBrowser.Open";
    private const uint ForegroundEvent = 3;
    private const uint WindowCreatedEvent = 0x8000;
    private const uint WindowDestroyedEvent = 0x8001;
    private const uint WindowShownEvent = 0x8002;
    private const uint PositionWithoutActivation = 0x0001 | 0x0004 | 0x0010 | 0x0200;
    private const uint MoveWithoutActivation = PositionWithoutActivation | 0x4000;
    private const uint NoMove = 0x0002;
    private const uint ShowWindowFlag = 0x0040;
    private const uint HideWindowFlag = 0x0080;
    private const int ShowWithoutActivation = 4;
    private static readonly string[] FolderClasses = ["Directory", "Folder", "Drive"];
    private readonly BrowserApplication app;
    private readonly string? verificationLocation;
    private readonly Action<string>? verificationTrace;
    private readonly bool verificationWaitForVisible;
    private readonly WinEventCallback foregroundCallback;
    private IntPtr foregroundHook;
    private IntPtr windowShownHook;
    private readonly DispatcherTimer timer = new()
    {
        Interval = TimeSpan.FromMilliseconds(900)
    };
    private IntPtr observedForeground;
    private readonly HashSet<IntPtr> knownExplorerWindows = [];
    private readonly Dictionary<IntPtr, ExplorerCandidate> newExplorerWindows = [];
    private uint desktopExplorerProcess;
    private (IntPtr Window, ExplorerSelection Selection)? lastAttempted;
    private bool busy;
    private bool disposed;

    private sealed record ExplorerSelection(string Path, string[] Items, bool NativeOnly = false);
    private sealed record ExplorerCandidate(IntPtr Window, IntPtr Foreground, uint ProcessId, uint ThreadId, WindowBounds? OriginalBounds, long OpenedAt)
    {
        internal volatile bool Ended;
        internal bool WasForeground;
        internal bool Parking;
        internal Task ParkTask = Task.CompletedTask;
        internal bool HideRequested;
        internal IntPtr? ForegroundAfterHide;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowBounds
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }
    private delegate bool WindowCallback(IntPtr window, IntPtr state);
    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint eventTime);

    internal TakeoverService(BrowserApplication app, string? verificationLocation = null, Action<string>? verificationTrace = null, bool verificationWaitForVisible = false)
    {
        this.app = app;
        this.verificationLocation = verificationLocation;
        this.verificationTrace = verificationTrace;
        this.verificationWaitForVisible = verificationWaitForVisible;
        foregroundCallback = OnForegroundChanged;
        timer.Tick += async (_, _) => await PollExplorer();
        UpdateMode();
    }

    internal void UpdateMode()
    {
        bool enabled = !disposed && app.Settings.TakeoverEnabled;
        if (enabled)
        {
            if (foregroundHook == IntPtr.Zero)
            {
                foregroundHook = SetWinEventHook(ForegroundEvent, ForegroundEvent, IntPtr.Zero, foregroundCallback, 0, 0, 0);
            }

            timer.Start();
        }
        else
        {
            timer.Stop();
            RemoveHook(ref foregroundHook);
            observedForeground = IntPtr.Zero;
            lastAttempted = null;
        }

        if (enabled)
        {
            if (windowShownHook == IntPtr.Zero)
            {
                GetWindowThreadProcessId(GetShellWindow(), out desktopExplorerProcess);
                EnumWindows((window, _) =>
                {
                    if (IsExplorerWindow(window))
                    {
                        knownExplorerWindows.Add(window);
                    }

                    return true;
                }, IntPtr.Zero);
                windowShownHook = SetWinEventHook(WindowCreatedEvent, WindowShownEvent, IntPtr.Zero, foregroundCallback, 0, 0, 0);
            }
        }
        else
        {
            RemoveHook(ref windowShownHook);
            foreach (var candidate in newExplorerWindows.Values.ToArray())
            {
                FinishExplorerCandidate(candidate);
            }

            knownExplorerWindows.Clear();
            desktopExplorerProcess = 0;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventCallback callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WindowBounds bounds);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int show);
    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    internal static string BackupPath(SettingsStore store) => Path.Combine(store.Root, "takeover-backup.json");
    internal static string Command(string executable, string profile, string? verb = null) => $"\"{executable}\" --profile \"{profile}\" --shell-open{(verb == null ? "" : " --verb=" + verb)} --open \"%1\"";
    internal static void Enable(BrowserApplication app, string registryBase = DefaultRegistryBase)
    {
        string backup = BackupPath(app.Store);
        if (File.Exists(backup))
        {
            throw new IOException("已有接管备份，请先恢复系统默认再启用，避免覆盖原始设置");
        }

        if (HasOwnedAssociations(app, registryBase))
        {
            throw new IOException("仍有本程序的系统打开入口，请先恢复系统默认，避免把残留入口保存为原始设置");
        }

        string command = Command(Environment.ProcessPath!, app.Store.Root);
        var snapshots = new List<RegistryBackup>();
        foreach (string name in FolderClasses)
        {
            using var key = Registry.CurrentUser.OpenSubKey(registryBase + "\\" + name + "\\shell");
            using var existing = key?.OpenSubKey(Verb);
            if (existing != null)
            {
                throw new IOException("接管菜单已存在，请先恢复或处理原有配置");
            }

            snapshots.Add(new RegistryBackup(name, key?.GetValueNames().Contains("") == true, key?.GetValue("") as string, command, name == "Folder" ? CaptureNewWindow(registryBase) : null));
        }

        File.WriteAllText(backup, JsonSerializer.Serialize(snapshots, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        try
        {
            foreach (var entry in snapshots)
            {
                using var shell = Registry.CurrentUser.CreateSubKey(registryBase + "\\" + entry.ClassName + "\\shell");
                using var verb = shell.CreateSubKey(Verb);
                verb.SetValue("", "在 MTFileBrowser 中打开");
                using var key = verb.CreateSubKey("command");
                key.SetValue("", command);
                shell.SetValue("", Verb);
            }

            InstallNewWindow(registryBase, command);
            app.Settings.TakeoverRegistrationVersion = 1;
            app.Settings.TakeoverEnabled = true;
            app.Save();
            app.UpdateTakeoverMonitor();
            NotifyAssociations();
            app.LogHandoff([$"{DateTimeOffset.Now:O} 主流程注册完成，程序={Environment.ProcessPath}，配置={app.Store.Root}，原生窗口移开仅作兜底"]);
        }
        catch
        {
            Restore(app, registryBase);
            throw;
        }
    }

    internal static void Restore(BrowserApplication app, string registryBase = DefaultRegistryBase)
    {
        string backup = BackupPath(app.Store);
        bool activeBackup = File.Exists(backup);
        if (!activeBackup)
        {
            if (!HasOwnedAssociations(app, registryBase))
            {
                SetCompatibilityEnabled(app, false);
                app.Settings.TakeoverRegistrationVersion = 0;
                app.Save();
                return;
            }

            backup = Directory.EnumerateFiles(app.Store.Root, "takeover-backup.json.restored-*").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).FirstOrDefault(path => MatchesOwnedBackup(path, registryBase)) ?? throw new IOException("系统中仍有本程序的打开入口，但缺少匹配的原始备份，未擅自改写其他关联");
        }

        var snapshots = ReadRegistryBackup(backup);
        app.LogHandoff([$"{DateTimeOffset.Now:O} 开始恢复关联：注册表={registryBase}，备份={backup}，归档重试={!activeBackup}，用户={Environment.UserName}，64位进程={Environment.Is64BitProcess}"]);
        try
        {
            foreach (var entry in snapshots)
            {
                if (entry.NewWindow != null)
                {
                    RestoreNewWindow(app, registryBase, entry);
                }

                string path = registryBase + "\\" + entry.ClassName + "\\shell";
                using var shell = Registry.CurrentUser.OpenSubKey(path, true);
                app.LogHandoff([$"{DateTimeOffset.Now:O} 恢复关联逐项：位置={path}，存在={shell != null}，当前默认={JsonSerializer.Serialize(shell?.GetValue("") as string)}，恢复默认={JsonSerializer.Serialize(entry.Previous)}，原有默认值={entry.HadDefault}"]);
                if (shell == null)
                {
                    continue;
                }

                if (shell.GetValue("") as string == Verb)
                {
                    if (entry.HadDefault)
                    {
                        shell.SetValue("", entry.Previous ?? "");
                    }
                    else
                    {
                        shell.DeleteValue("", false);
                    }
                }

                using var ownedCommand = shell.OpenSubKey(Verb + "\\command");
                bool owns = ownedCommand?.GetValue("") as string == entry.Command;
                ownedCommand?.Dispose();
                if (owns)
                {
                    shell.DeleteSubKeyTree(Verb, false);
                }
            }

            NotifyAssociations();
            if (HasOwnedAssociations(app, registryBase))
            {
                throw new IOException("恢复校验未通过：系统中仍有 MTFileBrowser 打开入口，已保留恢复备份，请再次恢复或查看 handoff.log");
            }

            bool previousEnabled = app.Settings.TakeoverEnabled;
            int previousVersion = app.Settings.TakeoverRegistrationVersion;
            app.Settings.TakeoverEnabled = false;
            app.Settings.TakeoverRegistrationVersion = 0;
            try
            {
                app.Save();
            }
            catch
            {
                app.Settings.TakeoverEnabled = previousEnabled;
                app.Settings.TakeoverRegistrationVersion = previousVersion;
                throw;
            }

            app.UpdateTakeoverMonitor();
            if (activeBackup)
            {
                // 校验及配置保存完成之后，才归档原始恢复凭据。
                File.Move(backup, backup + ".restored-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            }

            app.LogHandoff([$"{DateTimeOffset.Now:O} 恢复关联完成：实际打开入口回读校验通过，接管已关闭"]);
        }
        catch (Exception ex)
        {
            app.LogHandoff([$"{DateTimeOffset.Now:O} 恢复关联未完成：0x{ex.HResult:X8} {JsonSerializer.Serialize(ex.Message)}，保留备份={backup}"]);
            throw;
        }
    }

    private static List<RegistryBackup> ReadRegistryBackup(string path)
    {
        var entries = JsonSerializer.Deserialize<List<RegistryBackup>>(File.ReadAllText(path)) ?? throw new IOException("接管备份无效");
        if (entries.Count != FolderClasses.Length || entries.Select(entry => entry.ClassName).Distinct().Count() != FolderClasses.Length || entries.Any(entry => !FolderClasses.Contains(entry.ClassName) || entry.NewWindow != null && entry.ClassName != "Folder"))
        {
            throw new IOException("接管备份类别不完整或无效");
        }

        return entries;
    }

    private static bool MatchesOwnedBackup(string path, string registryBase)
    {
        try
        {
            foreach (var entry in ReadRegistryBackup(path))
            {
                using var command = Registry.CurrentUser.OpenSubKey(registryBase + "\\" + entry.ClassName + "\\shell\\" + Verb + "\\command");
                if (command?.GetValue("") as string == entry.Command)
                {
                    return true;
                }

                if (entry.NewWindow != null)
                {
                    using var newWindow = Registry.CurrentUser.OpenSubKey(NewWindowPath(registryBase));
                    if (newWindow?.GetValue("") as string == entry.Command)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 只使用完整且与当前残留命令吻合的历史备份。
        }

        return false;
    }

    internal static bool HasOwnedAssociations(BrowserApplication app, string registryBase = DefaultRegistryBase)
    {
        bool TargetsApp(object? value) => value is string command && command.TrimStart().StartsWith("\"" + Environment.ProcessPath + "\"", StringComparison.OrdinalIgnoreCase);
        bool Check(RegistryKey root, string prefix)
        {
            foreach (string name in FolderClasses)
            {
                using var shell = root.OpenSubKey(prefix + name + "\\shell");
                using var command = shell?.OpenSubKey(Verb + "\\command");
                if (shell?.GetValue("") as string == Verb || TargetsApp(command?.GetValue("")))
                {
                    return true;
                }
            }

            using var newWindow = root.OpenSubKey(prefix + "Folder\\shell\\opennewwindow\\command");
            return TargetsApp(newWindow?.GetValue(""));
        }

        // 同时核对用户层及 Windows 实际合并后的打开入口。
        return Check(Registry.CurrentUser, registryBase + "\\") || registryBase == DefaultRegistryBase && Check(Registry.ClassesRoot, "");
    }

    private static void SetCompatibilityEnabled(BrowserApplication app, bool enabled)
    {
        bool previous = app.Settings.TakeoverEnabled;
        app.Settings.TakeoverEnabled = enabled;
        try
        {
            app.Save();
        }
        catch
        {
            app.Settings.TakeoverEnabled = previous;
            throw;
        }

        app.UpdateTakeoverMonitor();
    }

    private void Trace(string message)
    {
        verificationTrace?.Invoke(message);
        app.LogHandoff([$"{DateTimeOffset.Now:O} 兜底 {message}"]);
    }

    private static string NewWindowPath(string registryBase) => registryBase + "\\Folder\\shell\\opennewwindow\\command";

    private static RegistryTextValue ReadTextValue(RegistryKey? key, string name)
    {
        bool exists = key?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) == true;
        if (!exists)
        {
            return new RegistryTextValue(false, null, RegistryValueKind.String);
        }

        var kind = key!.GetValueKind(name);
        if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
        {
            throw new IOException("目录打开入口包含非文本设置，未修改关联");
        }

        return new RegistryTextValue(true, (string?)key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), kind);
    }

    private static RegistryCommandBackup CaptureNewWindow(string registryBase)
    {
        using var key = Registry.CurrentUser.OpenSubKey(NewWindowPath(registryBase));
        return new RegistryCommandBackup(key != null, ReadTextValue(key, ""), ReadTextValue(key, "DelegateExecute"));
    }

    private static void InstallNewWindow(string registryBase, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(NewWindowPath(registryBase));
        key.SetValue("", command, RegistryValueKind.String);
        // 空值遮蔽机器级系统委托，避免 Windows 再转回原生目录入口。
        key.SetValue("DelegateExecute", "", RegistryValueKind.String);
    }

    private static void RestoreTextValue(RegistryKey key, string name, RegistryTextValue saved)
    {
        if (saved.Exists)
        {
            key.SetValue(name, saved.Value ?? "", saved.Kind);
        }
        else
        {
            key.DeleteValue(name, false);
        }
    }

    private static void RestoreNewWindow(BrowserApplication app, string registryBase, RegistryBackup entry)
    {
        string path = NewWindowPath(registryBase);
        var saved = entry.NewWindow!;
        app.LogHandoff([$"{DateTimeOffset.Now:O} 恢复新窗口入口：位置={path}，原有命令键={saved.KeyExisted}"]);
        bool removeEmpty = false;
        using (var key = Registry.CurrentUser.OpenSubKey(path, true))
        {
            if (key == null)
            {
                return;
            }

            // 后来有其他软件改变命令或委托时，保留其完整入口。
            if (key.GetValue("") as string != entry.Command || key.GetValue("DelegateExecute") is string current && current.Length > 0)
            {
                app.LogHandoff([$"{DateTimeOffset.Now:O} 恢复关联：新窗口入口已被其他配置修改，保留现状"]);
                return;
            }

            RestoreTextValue(key, "", saved.Default);
            RestoreTextValue(key, "DelegateExecute", saved.Delegate);
            removeEmpty = !saved.KeyExisted && key.ValueCount == 0 && key.SubKeyCount == 0;
        }

        if (removeEmpty)
        {
            Registry.CurrentUser.DeleteSubKey(path, false);
        }
    }

    internal static void UpgradeRegistration(BrowserApplication app, string registryBase = DefaultRegistryBase)
    {
        if (!app.Settings.TakeoverEnabled || app.Settings.TakeoverRegistrationVersion >= 1)
        {
            return;
        }

        string backup = BackupPath(app.Store);
        if (!File.Exists(backup))
        {
            if (!app.Settings.TakeoverKeepExplorerEntry)
            {
                throw new IOException("旧接管备份缺失，未修改原关联，请先检查数据目录");
            }

            Enable(app, registryBase);
            return;
        }

        var snapshots = JsonSerializer.Deserialize<List<RegistryBackup>>(File.ReadAllText(backup)) ?? throw new IOException("接管备份无效");
        if (snapshots.Count != FolderClasses.Length || snapshots.Select(entry => entry.ClassName).Distinct().Count() != FolderClasses.Length || snapshots.Any(entry => !FolderClasses.Contains(entry.ClassName)))
        {
            throw new IOException("旧接管备份类别不完整，未修改关联");
        }

        foreach (var entry in snapshots)
        {
            using var shell = Registry.CurrentUser.OpenSubKey(registryBase + "\\" + entry.ClassName + "\\shell");
            using var command = shell?.OpenSubKey(Verb + "\\command");
            if (shell?.GetValue("") as string != Verb || command?.GetValue("") as string != entry.Command)
            {
                throw new IOException("旧接管入口已被其他配置修改，未自动覆盖，请先恢复系统默认");
            }
        }

        int folder = snapshots.FindIndex(entry => entry.ClassName == "Folder");
        if (snapshots[folder].NewWindow == null)
        {
            snapshots[folder] = snapshots[folder] with { NewWindow = CaptureNewWindow(registryBase) };
            string pending = backup + ".upgrade-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(pending, JsonSerializer.Serialize(snapshots, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Replace(pending, backup, backup + ".before-upgrade-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
        }

        InstallNewWindow(registryBase, snapshots[folder].Command);
        app.Settings.TakeoverRegistrationVersion = 1;
        app.Save();
        NotifyAssociations();
        app.LogHandoff([$"{DateTimeOffset.Now:O} 主流程升级完成，保留旧关联恢复备份"]);
    }

    private static void NotifyAssociations() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr first, IntPtr second);

    private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint threadId, uint eventTime)
    {
        if (disposed || !app.Settings.TakeoverEnabled)
        {
            return;
        }

        {
            if (objectId != 0 || childId != 0 || window == IntPtr.Zero)
            {
                return;
            }

            if (eventType == WindowDestroyedEvent)
            {
                knownExplorerWindows.Remove(window);
                if (newExplorerWindows.TryGetValue(window, out var destroyed))
                {
                    FinishExplorerCandidate(destroyed);
                }

                return;
            }

            long callbackStart = Stopwatch.GetTimestamp();
            ExplorerCandidate? candidateToPark = null;
            string? capturedTrace = null;
            string? shownTrace = null;
            bool reappeared = false;
            if ((!verificationWaitForVisible || eventType == WindowShownEvent) && !knownExplorerWindows.Contains(window) && IsExplorerWindow(window) && GetAncestor(window, 2) == window)
            {
                knownExplorerWindows.Add(window);
                var candidate = CaptureExplorerWindow(window, eventType, eventTime);
                if (candidate != null)
                {
                    newExplorerWindows.Add(window, candidate);
                    capturedTrace = $"触发兜底：发现新建的原生目录窗口，事件=0x{eventType:X}，来源=0x{window.ToInt64():X}，进程={candidate.ProcessId}，前台=0x{candidate.Foreground.ToInt64():X}，可见={IsWindowVisible(window)}；该窗口未由直接入口完成接收，具体调用来源尚未确定";
                    if (candidate.Parking)
                    {
                        candidateToPark = candidate;
                    }
                }
            }

            if (newExplorerWindows.TryGetValue(window, out var observed))
            {
                if (eventType == ForegroundEvent)
                {
                    observed.WasForeground = true;
                }

                if (eventType == WindowShownEvent)
                {
                    bool onScreen = MonitorFromWindow(window, 0) != IntPtr.Zero;
                    shownTrace = onScreen ? "新原生窗口在屏幕内显示" : "新原生窗口在屏幕外显示";
                    if (onScreen && observed.OriginalBounds.HasValue && !observed.Parking && IsWindowVisible(window) && !IsIconic(window) && !NativeExplorer.BootstrapPending && CanContinue(observed))
                    {
                        observed.Parking = true;
                        candidateToPark = observed;
                        reappeared = true;
                    }
                }
            }
            else if (eventType != ForegroundEvent)
            {
                return;
            }

            if (candidateToPark != null)
            {
                candidateToPark.ParkTask = ParkVisibleExplorer(candidateToPark, callbackStart);
            }
            if (capturedTrace != null)
            {
                Trace(capturedTrace);
            }
            if (shownTrace != null)
            {
                Trace(shownTrace);
            }
            if (reappeared)
            {
                Trace($"已请求移出的原生窗口在屏幕内重显，补做隐藏和移动：来源=0x{window.ToInt64():X}");
            }
        }

        _ = app.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _ = PollExplorer()));
    }

    private async Task PollExplorer()
    {
        if (disposed || !app.Settings.TakeoverEnabled || app.Stopping)
        {
            observedForeground = IntPtr.Zero;
            lastAttempted = null;
            return;
        }

        await PollCompatibleExplorer();
    }

    private bool CanReadSource(IntPtr source) => !disposed && !app.Stopping && app.Settings.TakeoverEnabled && Native.GetForegroundWindow() == source;

    private ExplorerCandidate? CaptureExplorerWindow(IntPtr window, uint eventType, uint eventTime)
    {
        uint thread = GetWindowThreadProcessId(window, out uint processId);
        if (thread == 0 || newExplorerWindows.Count >= 8 || NativeExplorer.IsOwnedWindow(window))
        {
            return null;
        }

        if (processId != desktopExplorerProcess || GetWindowThreadProcessId(GetShellWindow(), out uint shellOwner) == 0 || shellOwner != processId)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                if (!process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        var foreground = Native.GetForegroundWindow();
        WindowBounds? original = null;
        bool needsHide = false;
        if (!NativeExplorer.BootstrapPending && !IsZoomed(window) && !IsIconic(window) && GetWindowRect(window, out var bounds) && MonitorFromWindow(window, 0) != IntPtr.Zero)
        {
            needsHide = IsWindowVisible(window);
            if (needsHide)
            {
                original = bounds;
            }
            else if (MoveOffscreenWhileHidden(window))
            {
                original = bounds;
                Trace("原生窗口显示前请求移出屏幕");
                Trace($"原生通知到请求移动：{unchecked((uint)Environment.TickCount - eventTime)} 毫秒，事件 0x{eventType:X}");
            }
            else if (IsWindowVisible(window))
            {
                needsHide = true;
                original = bounds;
            }
        }

        return new ExplorerCandidate(window, foreground, processId, thread, original, Environment.TickCount64) { WasForeground = eventType == ForegroundEvent || foreground == window, Parking = needsHide };
    }

    private static bool MoveOffscreenWhileHidden(IntPtr window) => !IsWindowVisible(window) && MoveOffscreen(window);

    private static bool MoveOffscreen(IntPtr window)
    {
        int x = GetSystemMetrics(76) + GetSystemMetrics(78) + 2048;
        int y = GetSystemMetrics(77) + GetSystemMetrics(79) + 2048;
        return Native.SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, MoveWithoutActivation);
    }

    private static (bool Hidden, bool Moved) RequestHideAndMove(IntPtr window)
    {
        bool hidden = Native.SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, MoveWithoutActivation | NoMove | HideWindowFlag);
        bool moved = MoveOffscreen(window);
        return (hidden, moved);
    }

    private async Task ParkVisibleExplorer(ExplorerCandidate candidate, long callbackStart)
    {
        var window = candidate.Window;
        bool ready = false;
        uint? inputTime = ReadLastInputTime();
        bool sourceWasForeground = Native.GetForegroundWindow() == window;
        bool keepHidden = IsZoomed(window);
        long deadline = Environment.TickCount64 + 1100;
        candidate.HideRequested = true;
        try
        {
            // 首次请求在窗口事件回调内直接投递。后台线程只核验结果，并在必要时重试。
            var first = RequestHideAndMove(window);
            var postedAfter = Stopwatch.GetElapsedTime(callbackStart);
            var (parked, foreground, traces) = await Task.Run(() => Park(first, postedAfter)).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
            foreach (string trace in traces)
            {
                Trace(trace);
            }

            candidate.ForegroundAfterHide = foreground;
            ready = parked && CanContinue(candidate);
        }
        catch (Exception ex)
        {
            app.Store.Log(ex, "移开已显示的原生窗口");
        }
        finally
        {
            candidate.Parking = false;
            if (!ready)
            {
                FinishExplorerCandidate(candidate);
            }

            _ = PollExplorer();
        }

        (bool Ready, IntPtr? Foreground, List<string> Traces) Park((bool Hidden, bool Moved) first, TimeSpan postedAfter)
        {
            var traces = new List<string> { $"事件回调至首次隐藏和移动请求返回：{postedAfter.TotalMilliseconds:F3} 毫秒，来源=0x{window.ToInt64():X}，隐藏请求={first.Hidden}，移动请求={first.Moved}" };
            bool positionChanged = first.Hidden || first.Moved;
            try
            {
                if (candidate.OriginalBounds is { } bounds)
                {
                    traces.Add($"隐藏前原生窗口位置：{bounds.Left},{bounds.Top}");
                }

                for (int attempt = 0; attempt < 3 && CanPark(); attempt++)
                {
                    var (hidden, moved) = attempt == 0 ? first : RequestHideAndMove(window);
                    positionChanged |= hidden || moved;
                    traces.Add($"已连续请求隐藏和移动：来源=0x{window.ToInt64():X}，隐藏请求={hidden}，移动请求={moved}");
                    if (!hidden || !moved)
                    {
                        continue;
                    }
                    long checkUntil = Math.Min(deadline, Environment.TickCount64 + 300);
                    while (CanPark() && Environment.TickCount64 < checkUntil && (IsWindowVisible(window) || MonitorFromWindow(window, 0) != IntPtr.Zero))
                    {
                        Thread.Sleep(10);
                    }
                    if (!CanPark() || IsWindowVisible(window) || MonitorFromWindow(window, 0) != IntPtr.Zero)
                    {
                        continue;
                    }

                    if (!IsWindowVisible(window))
                    {
                        traces.Add("原生窗口保持隐藏并已移出屏幕");
                        if (!keepHidden)
                        {
                            ShowWindow(window, ShowWithoutActivation);
                        }
                    }

                    if (IsWindowVisible(window) != keepHidden && MonitorFromWindow(window, 0) == IntPtr.Zero)
                    {
                        traces.Add(keepHidden ? "已确认最大化原生窗口在屏幕外保持隐藏" : "已确认原生窗口在屏幕外显示");
                        // 隐藏前台窗口可能让 Windows 自动把焦点交回原应用。
                        IntPtr? foreground = sourceWasForeground && inputTime.HasValue && ReadLastInputTime() == inputTime ? Native.GetForegroundWindow() : null;
                        return (true, foreground, traces);
                    }
                }

                traces.Add("未能完成先隐藏再移动，保留原窗口");
                return (false, null, traces);
            }
            finally
            {
                // 停止接管可能发生在系统调用进行中。补发恢复，确保它排在该次调用之后。
                if (positionChanged && candidate.Ended)
                {
                    RestoreExplorerPosition(candidate);
                }
            }

            bool CanPark() => !candidate.Ended && Environment.TickCount64 < deadline && OwnsWindow(candidate);
        }
    }

    private static uint? ReadLastInputTime()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }

    private async Task PollCompatibleExplorer()
    {
        var foreground = Native.GetForegroundWindow();
        foreach (var candidate in newExplorerWindows.Values.ToArray())
        {
            if (!CanContinue(candidate) || !busy && !candidate.Parking && !MayPresent(candidate, foreground))
            {
                Trace("窗口失效、超时或前台已切换，结束本次交接");
                FinishExplorerCandidate(candidate);
            }
        }

        if (busy || newExplorerWindows.Count == 0)
        {
            return;
        }

        var source = newExplorerWindows.GetValueOrDefault(foreground);
        if (source == null || source.Parking)
        {
            source = newExplorerWindows.Values.FirstOrDefault(candidate => !candidate.Parking);
        }

        if (source == null)
        {
            return;
        }

        busy = true;
        try
        {
            ExplorerSelection? request = null;
            long folderReadyAt = 0;
            string? readyPath = null;
            while (CanContinue(source))
            {
                await source.ParkTask;
                if (!CanContinue(source) || !MayPresent(source, Native.GetForegroundWindow()))
                {
                    Trace("准备接收时前台已变化，保留原窗口");
                    return;
                }

                request = await ShellAccess.RunExplorer(() => ReadExplorer(source.Window));
                await source.ParkTask;
                if (request is { NativeOnly: true })
                {
                    Trace($"保留 Windows 原生位置：{JsonSerializer.Serialize(request.Path)}");
                    return;
                }

                if (request != null && (readyPath == null || !Locations.Same(request.Path, readyPath)))
                {
                    readyPath = request.Path;
                    folderReadyAt = Environment.TickCount64;
                }

                long now = Environment.TickCount64;
                if (request != null && (request.Items.Length > 0 || source.WasForeground && now - source.OpenedAt >= 1600 && now - folderReadyAt >= 450))
                {
                    break;
                }

                await Task.Delay(75);
            }

            foreground = Native.GetForegroundWindow();
            if (request == null || !CanContinue(source) || !MayPresent(source, foreground) || verificationLocation != null && !Locations.Same(request.Path, verificationLocation))
            {
                Trace("未确认可接收的目录及选中项，保留原窗口");
                return;
            }

            Trace($"兜底读取就绪：来源=0x{source.Window.ToInt64():X}，目录={JsonSerializer.Serialize(request.Path)}，选中项={JsonSerializer.Serialize(request.Items)}，耗时={Environment.TickCount64 - source.OpenedAt}毫秒");
            ExplorerHandoffReceipt? receipt = null;
            if (!await app.PreferredBrowser().ReceiveExternal(request.Path, request.Items, source.Window, foreground, () => CanContinue(source), value => receipt = value) || receipt == null)
            {
                LogOutcome($"接收未完成，来源有效={OwnsWindow(source)}，已结束={source.Ended}，已用时={Environment.TickCount64 - source.OpenedAt}毫秒，程序停止={app.Stopping}，接管启用={app.Settings.TakeoverEnabled}，注册版本={app.Settings.TakeoverRegistrationVersion}");
                return;
            }

            var target = new System.Windows.Interop.WindowInteropHelper(receipt.Target).Handle;
            if (target == IntPtr.Zero || target == source.Window)
            {
                return;
            }

            // 给调用方留出读取选中结果的时间，再核对窗口身份和选中项。
            await Task.Delay(220);
            bool closeRequested = false;
            await ShellAccess.RunExplorer(() => ReadExplorer(source.Window, current =>
            {
                if (!CanContinue(source) || current.NativeOnly || !SameSelection(request, current))
                {
                    return false;
                }

                closeRequested = app.Dispatcher.Invoke(() => CanContinue(source) && receipt.StillReady());
                return closeRequested;
            }));
            if (!closeRequested)
            {
                LogOutcome("交接状态发生变化，保留原窗口");
                return;
            }

            long closeDeadline = Environment.TickCount64 + 700;
            while (OwnsWindow(source) && Environment.TickCount64 < closeDeadline)
            {
                await Task.Delay(50);
            }

            if (OwnsWindow(source))
            {
                LogOutcome("未能确认原生窗口已关闭，保留原窗口");
                return;
            }

            Trace("交接成功后已关闭原生窗口");
            if (receipt.Foreground == ForegroundRetryOutcome.TimedOut && Native.GetForegroundWindow() != target && receipt.StillReady())
            {
                if (Native.TryRaiseWithoutActivation(target))
                {
                    receipt.Target.SetStatus("已定位到目标，点击窗口可切换键盘输入");
                    LogOutcome("未取得前台，已关闭原生窗口并提起目标窗口");
                }
                else
                {
                    receipt.Target.SetStatus("已定位到目标，请从任务栏切换到 MTFileBrowser");
                    Native.FlashTaskbar(target);
                    LogOutcome("未取得前台，已关闭原生窗口并请求任务栏闪烁");
                }

                return;
            }

            LogOutcome("交接成功后已关闭原生窗口");
        }
        catch (Exception ex)
        {
            Trace($"兜底异常：来源=0x{source.Window.ToInt64():X}，类型={ex.GetType().Name}，错误=0x{ex.HResult:X8}，详情={JsonSerializer.Serialize(ex.Message)}");
            app.Store.Log(ex, "资源管理器交接");
            app.Browsers.FirstOrDefault(window => window.IsActive)?.SetStatus("无法完成资源管理器交接，已保留原窗口");
        }
        finally
        {
            FinishExplorerCandidate(source);
            busy = false;
            if (newExplorerWindows.Count > 0)
            {
                _ = PollExplorer();
            }
        }

        void LogOutcome(string message) => app.LogHandoff([$"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} 来源=0x{source.Window.ToInt64():X} {message}"]);
    }

    private bool CanContinue(ExplorerCandidate candidate) => !candidate.Ended && !disposed && !app.Stopping && app.Settings.TakeoverEnabled && Environment.TickCount64 - candidate.OpenedAt < 4500 && OwnsWindow(candidate) && !NativeExplorer.IsOwnedWindow(candidate.Window);

    private static bool MayPresent(ExplorerCandidate candidate, IntPtr foreground) => foreground == candidate.Window || foreground == candidate.Foreground || foreground == candidate.ForegroundAfterHide || foreground == IntPtr.Zero && candidate.WasForeground;

    private static bool OwnsWindow(ExplorerCandidate candidate) => GetWindowThreadProcessId(candidate.Window, out uint pid) == candidate.ThreadId && pid == candidate.ProcessId && IsExplorerWindow(candidate.Window);

    private void FinishExplorerCandidate(ExplorerCandidate candidate)
    {
        if (candidate.Ended)
        {
            return;
        }

        Trace($"兜底结束：来源=0x{candidate.Window.ToInt64():X}，来源仍存在={OwnsWindow(candidate)}，耗时={Environment.TickCount64 - candidate.OpenedAt}毫秒，停止={app.Stopping || disposed}，超时={Environment.TickCount64 - candidate.OpenedAt >= 4500}，当前前台=0x{Native.GetForegroundWindow().ToInt64():X}");
        candidate.Ended = true;
        newExplorerWindows.Remove(candidate.Window);
        if (!RestoreExplorerPosition(candidate))
        {
            return;
        }

        Trace("已请求恢复原生窗口的位置");
        if (candidate.HideRequested)
        {
            Trace("已请求恢复原生窗口的显示状态");
        }
    }

    private bool RestoreExplorerPosition(ExplorerCandidate candidate)
    {
        if (candidate.OriginalBounds is { } bounds && OwnsWindow(candidate))
        {
            uint flags = MoveWithoutActivation | (candidate.HideRequested ? ShowWindowFlag : 0);
            if (Native.SetWindowPos(candidate.Window, IntPtr.Zero, bounds.Left, bounds.Top, 0, 0, flags))
            {
                return true;
            }

            app.Store.Log(new IOException("未能恢复原生窗口的位置"), "资源管理器交接");
        }

        return false;
    }

    private bool AlreadyAttempted(IntPtr source, ExplorerSelection? request) => lastAttempted is { } previous && previous.Window == source && SameSelection(previous.Selection, request);

    private static bool SameSelection(ExplorerSelection? a, ExplorerSelection? b) => a != null && b != null && Locations.Same(a.Path, b.Path) && a.Items.SequenceEqual(b.Items, StringComparer.OrdinalIgnoreCase);

    private static bool IsExplorerWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var className = new StringBuilder(32);
        return GetClassName(handle, className, className.Capacity) > 0 && className.ToString() is "CabinetWClass" or "ExploreWClass";
    }

    private static ExplorerSelection? ReadExplorer(IntPtr handle, Func<ExplorerSelection, bool>? shouldClose = null)
    {
        object? shellObject = null;
        object? windowsObject = null;
        object? match = null;
        try
        {
            dynamic shell = shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic windows = windowsObject = shell.Windows();
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                object? itemObject = null;
                try
                {
                    dynamic item = itemObject = windows.Item(i);
                    if (new IntPtr((long)item.HWND) != handle || !Path.GetFileName((string)item.FullName).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (match != null)
                    {
                        // 一个窗口对应多个原生标签时，不能把整个窗口误关闭。
                        if (ReferenceEquals(match, itemObject))
                        {
                            itemObject = null;
                        }

                        return null;
                    }

                    match = itemObject;
                    itemObject = null;
                }
                catch (Exception ex)when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                }
                finally
                {
                    ShellAccess.Release(itemObject);
                }
            }

            if (match == null || !IsExplorerWindow(handle))
            {
                return null;
            }

            dynamic browser = match;
            var selection = ReadSelection(match);
            if (selection != null && shouldClose?.Invoke(selection) == true)
            {
                browser.Quit();
            }

            return selection;
        }
        catch (Exception ex)when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            ShellAccess.Release(match);
            ShellAccess.Release(windowsObject);
            ShellAccess.Release(shellObject);
        }
    }

    private static ExplorerSelection? ReadSelection(object browser)
    {
        dynamic item = browser;
        if ((bool)item.Busy || (int)item.ReadyState != 4)
        {
            return null;
        }

        object? document = null;
        object? folder = null;
        object? self = null;
        object? selectedObjects = null;
        try
        {
            string url = item.LocationURL;
            string? path = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
            if (path != null && ShellRouting.IsNativeNetworkLocation(path))
            {
                return new ExplorerSelection(path, [], true);
            }

            dynamic doc = document = item.Document;
            if (path == null)
            {
                dynamic f = folder = doc.Folder;
                dynamic s = self = f.Self;
                path = s.Path;
            }

            if (string.IsNullOrWhiteSpace(path) || !Locations.IsShell(path) && !Path.IsPathFullyQualified(path))
            {
                return null;
            }

            if (NativeExplorer.IsBootstrapLocation(path) || ShellRouting.UseNative(path, folderView: true))
            {
                return new ExplorerSelection(path, [], true);
            }

            if (ShellRouting.IsExplorerHome(path))
            {
                return new ExplorerSelection(Locations.Computer, []);
            }

            var selection = new List<string>();
            dynamic selected = selectedObjects = doc.SelectedItems();
            int count = selected.Count;
            for (int i = 0; i < count; i++)
            {
                object? selectedItem = null;
                try
                {
                    dynamic entry = selectedItem = selected.Item(i);
                    string? selectedPath = entry.Path;
                    if (string.IsNullOrWhiteSpace(selectedPath))
                    {
                        return null;
                    }

                    selection.Add(Locations.Normalize(selectedPath));
                }
                finally
                {
                    ShellAccess.Release(selectedItem);
                }
            }

            return new ExplorerSelection(Locations.Normalize(path), selection.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
        }
        finally
        {
            ShellAccess.Release(selectedObjects);
            ShellAccess.Release(self);
            ShellAccess.Release(folder);
            ShellAccess.Release(document);
        }
    }

    public void Dispose()
    {
        disposed = true;
        UpdateMode();
    }

    private static void RemoveHook(ref IntPtr hook)
    {
        if (hook != IntPtr.Zero)
        {
            UnhookWinEvent(hook);
            hook = IntPtr.Zero;
        }
    }
}
