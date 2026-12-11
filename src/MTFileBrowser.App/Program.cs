using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal enum ForegroundRetryOutcome
{
    Activated,
    Interrupted,
    TimedOut
}

internal sealed record ForegroundAttempt(IntPtr Target, IntPtr Before, IntPtr After, bool? ActivateResult, bool? NativeResult, TimeSpan Duration);

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (MachineDeployment.Handle(args) is int handled)
        {
            return handled;
        }
        string root = Path.Combine(AppContext.BaseDirectory, "data");
        int profile = Array.IndexOf(args, "--profile");
        if (profile >= 0 && profile + 1 < args.Length)
        {
            root = Path.GetFullPath(args[profile + 1]);
        }

        if (args.Length > 1 && args[0] is "--index-volume" or "--index-volumes")
        {
            int parentArgument = Array.IndexOf(args, "--watch-parent");
            int parentId = parentArgument >= 0 && parentArgument + 1 < args.Length && int.TryParse(args[parentArgument + 1], out int parsed) ? parsed : 0;
            int requestArgument = Array.IndexOf(args, "--index-request");
            string request = requestArgument >= 0 && requestArgument + 1 < args.Length ? args[requestArgument + 1] : "";
            if (args[0] == "--index-volume")
            {
                return RunIndexer(args[1], root, parentId, request);
            }

            var volumes = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var results = Task.WhenAll(volumes.Select(volume => Task.Run(() => RunIndexer(volume, root, parentId, request)))).GetAwaiter().GetResult();
            return results.FirstOrDefault(code => code != 0);
        }

        string? target = RequestLocation(args);
        if (args.Contains("--shell-open") && target != null && ShellRouting.UseNative(target))
        {
            try
            {
                ShellRouting.OpenNative(target);
                return 0;
            }
            catch (Exception ex)
            {
                new SettingsStore(root).Log(ex, "交给 Windows 打开 " + target);
                return 2;
            }
        }

        try
        {
            Directory.CreateDirectory(root);
            using var probe = File.Open(Path.Combine(root, ".write-check"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        }
        catch (UnauthorizedAccessException) when (MachineDeployment.Same(root, MachineRegistration.Data))
        {
            MessageBox.Show("当前账户无法写入全机共享数据目录：" + root, "无法打开共享配置");
            return 1;
        }
        catch (UnauthorizedAccessException)
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MTFileBrowser");
        }

        var store = new SettingsStore(root, MachineDeployment.Same(root, MachineRegistration.Data));
        using var account = WindowsIdentity.GetCurrent();
        var user = account.User!;
        int session = Process.GetCurrentProcess().SessionId;
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant() + user.Value + ":" + session)))[..24];
        string pipeName = "MTFileBrowser-" + identity;
        string locationPipe = pipeName + ".locate";
        using var mutex = new Mutex(true, "Local\\" + pipeName, out bool first);
        if (!first)
        {
            bool connected = false;
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                pipe.Connect(4000);
                connected = true;
                if (Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint receiver))
                {
                    Native.AllowSetForegroundWindow(receiver);
                }

                using var writer = new StreamWriter(pipe);
                writer.WriteLine(JsonSerializer.Serialize(args));
                return 0;
            }
            catch (UnauthorizedAccessException ex) when (!connected)
            {
                try
                {
                    if (LocationHandoff.Forward(locationPipe, target, args, user, session)) return 0;
                }
                catch (Exception handoffError)
                {
                    store.Log(handoffError, "转交跨权限定位请求");
                    return 2;
                }

                store.Log(ex, "跨权限定位请求未接收");
                return 2;
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(root, "errors.log"), ex + Environment.NewLine);
                return 2;
            }
        }

        if (target != null && ShellRouting.IsNativeNetworkLocation(target) && !args.Contains("--smoke-test"))
        {
            try
            {
                ShellRouting.OpenNative(target);
                return 0;
            }
            catch (Exception ex)
            {
                store.Log(ex, "以 Windows 资源管理器打开网络位置 " + target);
                return 2;
            }
        }

        var app = new BrowserApplication(store, args);
        app.DispatcherUnhandledException += (_, e) =>
        {
            File.AppendAllText(Path.Combine(root, "errors.log"), DateTime.Now + " " + e.Exception + Environment.NewLine);
            MessageBox.Show(e.Exception.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        };
        _ = Task.Run(async () =>
        {
            while (!app.Stopping)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(app.Lifetime.Token);
                    using var reader = new StreamReader(pipe);
                    string? line = await reader.ReadLineAsync(app.Lifetime.Token);
                    if (line is { Length: < 65536 })
                    {
                        var request = JsonSerializer.Deserialize<string[]>(line) ?? [];
                        await app.Dispatcher.InvokeAsync(() => app.HandleRequest(request));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    File.AppendAllText(Path.Combine(root, "errors.log"), ex + Environment.NewLine);
                }
            }
        });
        _ = Task.Run(() => LocationHandoff.Listen(locationPipe, user, session, app));
        return app.Run();
    }

    internal static string? RequestLocation(string[] args)
    {
        int open = Array.IndexOf(args, "--open");
        if (open >= 0 && open + 1 < args.Length)
        {
            string location = args[open + 1];
            // Shell 的带引号目录参数若以反斜杠结尾，命令行拆分后最后一个字符会变成引号。
            return args.Contains("--shell-open") && location.EndsWith('"') ? location[..^1] + "\\" : location;
        }
        return args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) && (ShellRouting.IsNativeNetworkLocation(args[0]) || Locations.IsShell(args[0]) || args[0].StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || Directory.Exists(args[0]) || File.Exists(args[0])) ? args[0] : null;
    }

    private static int RunIndexer(string volume, string root, int parentId, string request)
    {
        if (volume.Length < 2 || !char.IsAsciiLetter(volume[0]) || volume[1] != ':')
        {
            return 2;
        }

        if (MachineDeployment.Same(Environment.ProcessPath, MachineRegistration.Exe))
        {
            if (!MachineDeployment.Same(root, MachineRegistration.Data))
            {
                return 2;
            }
            Microsoft.Win32.SafeHandles.SafeFileHandle? disk = null;
            try
            {
                disk = NtfsIndex.OpenVolume(volume);
                using var sharedParent = parentId == 0 ? null : Process.GetProcessById(parentId);
                if (sharedParent != null)
                {
                    _ = sharedParent.SafeHandle;
                }
                return SharedDataAccess.Run(() => RunIndexer(volume, root, parentId, request, disk, sharedParent));
            }
            catch (Exception ex)
            {
                return SharedDataAccess.Run(() =>
                {
                    new SettingsStore(root).Log(ex, volume + " 共享索引");
                    return 2;
                });
            }
            finally
            {
                disk?.Dispose();
            }
        }
        return RunIndexer(volume, root, parentId, request, null);
    }

    private static int RunIndexer(string volume, string root, int parentId, string request, Microsoft.Win32.SafeHandles.SafeFileHandle? disk, Process? sharedParent = null)
    {
        string name = char.ToUpperInvariant(volume[0]).ToString();
        string report = Path.Combine(root, "index-" + name + ".status");
        string stage = "初始化索引存储";
        SettingsStore? store = null;
        bool Report(string text)
        {
            try
            {
                File.WriteAllText(report, $"{text}\n{parentId}|{Environment.ProcessId}|{request}", new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
            {
                store?.Log(ex, $"{volume} 写入索引状态");
                return false;
            }
        }

        using var stopping = new CancellationTokenSource();
        try
        {
            string profileKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..24];
            bool exclusive = true;
            using var indexMutex = disk != null ? null : new Mutex(true, "Local\\MTFileBrowser.Index." + name + "." + profileKey, out exclusive);
            if (!exclusive)
            {
                return 3;
            }

            Directory.CreateDirectory(Path.Combine(root, "indexes"));
            using var sharedVolumeLease = MachineDeployment.Same(root, MachineRegistration.Data) ? new FileStream(Path.Combine(root, "indexes", name + ".writer"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
            store = new SettingsStore(root);
            string indexFolder = Path.Combine(store.Root, "indexes");
            Directory.CreateDirectory(indexFolder);
            string profilePath = Locations.Normalize(store.Root);
            string profilePrefix = Path.EndsInDirectorySeparator(profilePath) ? profilePath : profilePath + Path.DirectorySeparatorChar;
            var index = new SearchIndex();
            stage = "连接主程序";
            using var localParent = sharedParent != null || parentId == 0 ? null : Process.GetProcessById(parentId);
            var parent = sharedParent ?? localParent;
            if (parent != null)
            {
                parent.Exited += (_, _) =>
                {
                    try
                    {
                        stopping.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // 进程退出通知可能与辅助进程收尾同时发生。
                    }
                };
                parent.EnableRaisingEvents = true;
            }

            Report($"正在读取 {volume} 磁盘索引…");
            long lastProgress = 0;
            void Progress(string message)
            {
                long now = Environment.TickCount64;
                if (now - lastProgress >= 1000)
                {
                    lastProgress = now;
                    Report(message);
                }
            }

            List<IndexedName>? previous = null;
            do
            {
                stage = "读取磁盘或更新日志";
                string statePath = Path.Combine(indexFolder, name + ".mft");
                var entries = disk == null ? NtfsIndex.Build(volume, statePath, Progress, stopping.Token, value => stage = value) : NtfsIndex.Build(volume, statePath, Progress, stopping.Token, value => stage = value, disk);
                if (!ReferenceEquals(entries, previous))
                {
                    stage = "生成搜索快照";
                    Report($"正在生成 {volume} 搜索快照（{entries.Count:N0} 项）…");
                    // NtfsIndex builds absolute paths from volume records. The profile path is normalized once above.
                    index.Replace(volume, entries.Where(entry =>
                        !entry.Path.Equals(profilePath, StringComparison.OrdinalIgnoreCase)
                        && !entry.Path.StartsWith(profilePrefix, StringComparison.OrdinalIgnoreCase)));
                    stage = "写入索引快照";
                    Report($"正在保存 {volume} 搜索快照（{index.Count:N0} 项）…");
                    index.SaveSource(volume, Path.Combine(indexFolder, name + ".mtidx"));
                    Report($"完成：{index.Count:N0} 项，{DateTime.Now:yyyy-MM-dd HH:mm:ss}" + (parent != null ? " · 增量监视运行中" : ""));
                    previous = entries;
                }

                if (parent == null || parent.WaitForExit(5000))
                {
                    break;
                }
            }
            while (!parent.HasExited);
            return 0;
        }
        catch (IOException ex) when (disk != null && store == null && (ex.HResult & 0xffff) is 32 or 33)
        {
            return 3;
        }
        catch (OperationCanceledException)when (stopping.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            store?.Log(ex, $"{volume} {stage}");
            string code = ex is System.ComponentModel.Win32Exception error ? $"（系统错误 {error.NativeErrorCode}）" : "";
            return Report($"失败：{volume} {stage}{code}。{ex.Message}。可以改用“添加文件夹索引”。") ? 1 : 4;
        }
    }
}

internal sealed class BrowserApplication : Application
{
    internal readonly SettingsStore Store;
    internal readonly AppSettings Settings;
    internal readonly SearchIndex Index = new();
    internal readonly List<MainWindow> Browsers = [];
    internal readonly Dictionary<string, HashSet<string>> PendingTransferSelections = new(StringComparer.OrdinalIgnoreCase);
    private MainWindow? lastActiveBrowser;
    private TakeoverService? takeover;
    private ShellSelectionService? shellSelection;
    internal readonly CancellationTokenSource Lifetime = new();
    internal bool Stopping;
    private readonly string[] arguments;
    private System.Windows.Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private FileSystemWatcher? indexWatcher;
    private readonly DispatcherTimer indexReload = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private bool restoringTabs = true;
    private bool loadingIndexes;
    private bool reloadRequested;
    private readonly Dictionary<string, string> volumeWorkers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Size, DateTime Updated)> loadedSnapshots = new(StringComparer.OrdinalIgnoreCase);
    internal string IndexLoadMessage { get; private set; } = "";
    internal string VolumeWorkerMessage { get; private set; } = "";
    internal BrowserApplication(SettingsStore store, string[] args)
    {
        Store = store;
        arguments = args;
        try
        {
            Settings = store.Load();
        }
        catch (Exception ex)
        {
            File.Copy(store.FilePath, store.FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
            Settings = new AppSettings();
            MessageBox.Show("配置无法读取，已保留原文件副本：" + ex.Message, "配置恢复");
        }

        if (MachineDeployment.Same(store.Root, MachineRegistration.Data))
        {
            Settings.TakeoverEnabled = MachineRegistration.Enabled;
            Settings.TakeoverRegistrationVersion = Settings.TakeoverEnabled ? 2 : 0;
        }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Appearance.Install(this, Settings.Theme, Settings.CustomColor);
        if (Settings.Favorites.Count == 0 && !File.Exists(Store.FilePath))
        {
            foreach (var pair in new[]
            {
                ("桌面", Environment.SpecialFolder.DesktopDirectory),
                ("文档", Environment.SpecialFolder.MyDocuments),
                ("图片", Environment.SpecialFolder.MyPictures)
            }

            )
            {
                Settings.Favorites.Add(new Favorite { Name = pair.Item1, Location = Environment.GetFolderPath(pair.Item2), Group = "常用" });
            }

            Settings.Favorites.Add(new Favorite { Name = "下载", Location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Group = "常用" });
        }

        trayIcon = Branding.CreateTrayIcon();
        tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = trayIcon,
            Text = "MTFileBrowser · 多标签文件管理",
            Visible = true
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示文件管理器", null, (_, _) => Dispatcher.Invoke(() => HandleRequest([])));
        menu.Items.Add("全盘搜索", null, (_, _) => Dispatcher.Invoke(() =>
        {
            HandleRequest([]);
            Browsers[0].FocusGlobalSearch();
        }));
        menu.Items.Add("退出程序", null, (_, _) => Dispatcher.Invoke(Quit));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => HandleRequest([]));
        var window = NewWindow();
        if (Settings.RestoreSession && Settings.Tabs.Count > 0)
        {
            foreach (var tab in Settings.Tabs.Where(tab => !ShellRouting.IsNativeNetworkLocation(tab.Location)))
            {
                window.OpenLocation(tab.Location, tab.Pinned, newTab: true, quiet: true, tabId: tab.Id);
            }

            window.ActivateLocation(Settings.ActiveLocation);
        }

        restoringTabs = false;
        HandleRequest(arguments);
        if (!arguments.Contains("--smoke-test"))
        {
            try
            {
                if (arguments.Contains("--recover-legacy-takeover") && !Settings.TakeoverEnabled)
                {
                    TakeoverService.Enable(this);
                }
                else if (!MachineDeployment.Same(Store.Root, MachineRegistration.Data))
                {
                    TakeoverService.UpgradeRegistration(this);
                }
            }
            catch (Exception ex)
            {
                Store.Log(ex, "升级目录接管入口");
                LogHandoff([$"{DateTimeOffset.Now:O} 主流程升级失败：{ex.Message}"]);
                window.SetStatus("接管入口升级未完成，请在设置中恢复系统默认后重新启用：" + ex.Message);
            }

            takeover = new TakeoverService(this);
            shellSelection = new ShellSelectionService(this);
            shellSelection.Update();
        }
        FileSystemEventHandler reload = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            indexReload.Stop();
            indexReload.Start();
        });
        try
        {
            string indexFolder = Path.Combine(Store.Root, "indexes");
            Directory.CreateDirectory(indexFolder);
            indexWatcher = new FileSystemWatcher(indexFolder, "*.mtidx");
            indexWatcher.Created += reload;
            indexWatcher.Changed += reload;
            indexWatcher.Renamed += (sender, args) => reload(sender, args);
            indexWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
        {
            Store.Log(ex, "监视索引目录");
        }

        _ = RestoreVolumeIndexes();
        indexReload.Tick += async (_, _) =>
        {
            indexReload.Stop();
            await LoadIndexes();
        };
        if (arguments.Contains("--smoke-test"))
        {
            _ = SmokeTest.Run(this, window);
        }
    }

    internal MainWindow NewWindow()
    {
        var window = new MainWindow(this);
        Browsers.Add(window);
        window.Activated += (_, _) => lastActiveBrowser = window;
        MainWindow ??= window;
        window.Show();
        return window;
    }

    internal void HandleRequest(string[] args)
    {
        string? location = Program.RequestLocation(args);
        if (location != null && ShellRouting.UseNative(location))
        {
            _ = OpenNativeLocation(location, PreferredBrowser());
            return;
        }

        var window = PreferredBrowser();
        if (location != null)
        {
            if (ShellRouting.IsExplorerHome(location))
            {
                location = Locations.Computer;
            }

            window = window.OpenLocation(location, presentExisting: false, quiet: true);
            LogHandoff([$"{DateTimeOffset.Now:O} 直接打开请求：进程={Environment.ProcessId}，目录={JsonSerializer.Serialize(location)}，系统关联标记={args.Contains("--shell-open")}，入口={args.FirstOrDefault(a => a.StartsWith("--verb=", StringComparison.Ordinal))?[7..] ?? "默认"}，目标窗口=0x{new System.Windows.Interop.WindowInteropHelper(window).Handle.ToInt64():X}"]);
        }
        else if (window.TabCount == 0)
        {
            window.OpenLocation(Locations.Computer);
        }

        PresentBrowser(window, focusTarget: location != null ? window.Current : null);
    }

    internal async Task<bool> HandleLocationHandoff(string directory, string? file)
    {
        if (Stopping || !await PreferredBrowser().ReceiveExternal(directory, file == null ? [] : [file])) return false;

        LogHandoff([$"{DateTimeOffset.Now:O} 跨权限定位成功，进程={Environment.ProcessId}，目录={JsonSerializer.Serialize(directory)}，文件={JsonSerializer.Serialize(file)}"]);
        return true;
    }

    internal Func<string, Task> NativeNetworkOpener { get; set; } = DispatchNativeLocation;

    private static Task DispatchNativeLocation(string target) => ShellAccess.Run(() =>
    {
        ShellRouting.OpenNative(target);
        return true;
    });

    internal async Task OpenNativeLocation(string target, MainWindow owner)
    {
        try
        {
            await (ShellRouting.IsNativeNetworkLocation(target) ? NativeNetworkOpener(target) : DispatchNativeLocation(target));
        }
        catch (Exception ex)
        {
            Store.Log(ex, "交给 Windows 打开 " + target);
            owner.SetStatus("无法交给 Windows 打开：" + target + " · " + ex.Message);
        }
    }

    internal MainWindow PreferredBrowser() => Browsers.FirstOrDefault(window => window.IsActive) ?? (lastActiveBrowser != null && Browsers.Contains(lastActiveBrowser) ? lastActiveBrowser : Browsers.FirstOrDefault()) ?? NewWindow();

    internal void UpdateTakeoverMonitor()
    {
        takeover?.UpdateMode();
        shellSelection?.Update();
    }

    internal void UpdateShellWindows() => shellSelection?.Update();
    internal void ShellTaskbarCreated() => shellSelection?.CheckDesktop();

    internal static bool PresentBrowser(MainWindow window, Action<ForegroundAttempt>? report = null, Func<IntPtr, bool>? mayActivate = null, BrowserTab? focusTarget = null)
    {
        long started = Stopwatch.GetTimestamp();
        var before = Native.GetForegroundWindow();
        if (mayActivate != null && !mayActivate(before))
        {
            var blockedTarget = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            report?.Invoke(new ForegroundAttempt(blockedTarget, before, Native.GetForegroundWindow(), null, null, Stopwatch.GetElapsedTime(started)));
            return false;
        }

        bool showingMaximized = !window.IsVisible && window.WindowState == WindowState.Maximized;
        if (showingMaximized && focusTarget != null && !window.PrepareExternalFocus(focusTarget))
        {
            return false;
        }

        if (!window.RestoreBrowserVisibility("外部请求恢复"))
        {
            return false;
        }

        // 最大化显示本身会同步激活窗口，框架可能在 Show 返回前恢复旧标签的键盘焦点。
        if (showingMaximized && focusTarget != null && window.Current != focusTarget && window.AllTabs.Contains(focusTarget) && (mayActivate == null || mayActivate(Native.GetForegroundWindow())))
        {
            window.ActivateShellTab(focusTarget);
        }

        if (focusTarget != null && !window.PrepareExternalFocus(focusTarget))
        {
            return false;
        }

        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        bool? activateResult = null;
        bool? nativeResult = null;
        var foreground = Native.GetForegroundWindow();
        if (handle != IntPtr.Zero && foreground != handle && (mayActivate == null || mayActivate(foreground)))
        {
            window.TraceTabEvent("请求激活前", $"前台=0x{foreground.ToInt64():X}，键盘焦点={window.DescribeFocus(Keyboard.FocusedElement)}");
            activateResult = window.Activate();
            window.TraceTabEvent("请求激活后", $"返回={activateResult}，前台=0x{Native.GetForegroundWindow().ToInt64():X}，键盘焦点={window.DescribeFocus(Keyboard.FocusedElement)}");
            foreground = Native.GetForegroundWindow();
            if (foreground != handle && (mayActivate == null || mayActivate(foreground)))
            {
                nativeResult = Native.SetForegroundWindow(handle);
            }
        }

        var after = Native.GetForegroundWindow();
        report?.Invoke(new ForegroundAttempt(handle, before, after, activateResult, nativeResult, Stopwatch.GetElapsedTime(started)));
        return handle != IntPtr.Zero && after == handle;
    }

    internal const int ForegroundAttempts = 6;

    internal static async Task<ForegroundRetryOutcome> RetryForeground(Func<bool> mayAttempt, Func<int, bool> attempt)
    {
        for (int round = 1; round <= ForegroundAttempts; round++)
        {
            if (!mayAttempt())
            {
                return ForegroundRetryOutcome.Interrupted;
            }

            if (attempt(round))
            {
                return ForegroundRetryOutcome.Activated;
            }

            if (round < ForegroundAttempts)
            {
                await Task.Delay(100);
            }
        }

        return mayAttempt() ? ForegroundRetryOutcome.TimedOut : ForegroundRetryOutcome.Interrupted;
    }

    internal void LogHandoff(IEnumerable<string> lines)
    {
        try
        {
            File.AppendAllLines(Path.Combine(Store.Root, "handoff.log"), lines, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Store.Log(ex, "保存前台交接记录");
        }
    }

    internal void Save()
    {
        if (restoringTabs || Stopping)
        {
            return;
        }
        Settings.Tabs = Browsers.SelectMany(x => x.Session()).ToList();
        Settings.ActiveLocation = (Browsers.FirstOrDefault(x => x.IsActive) ?? Browsers.FirstOrDefault())?.CurrentLocation ?? Locations.Computer;
        UpdateShellWindows();
        Store.Save(Settings);
    }

    private bool reportedExternalSettingsChange;

    internal void SaveSession()
    {
        try
        {
            Save();
        }
        catch (SettingsFileChangedException ex)
        {
            if (!reportedExternalSettingsChange)
            {
                reportedExternalSettingsChange = true;
                Store.Log(ex, "保留磁盘上新复制或修改的配置");
            }

            (Browsers.FirstOrDefault(window => window.IsActive) ?? Browsers.FirstOrDefault())?.SetStatus(ex.Message);
        }
    }

    internal void RefreshFavorites()
    {
        Settings.NormalizeFavoriteGroupOrder();
        foreach (var window in Browsers)
        {
            window.BuildFavorites();
        }

        Save();
    }

    internal async Task LoadIndexes(bool force = false)
    {
        if (loadingIndexes)
        {
            reloadRequested = true;
            return;
        }

        loadingIndexes = true;
        string folder = Path.Combine(Store.Root, "indexes");
        bool changed = false;
        try
        {
            string? failure = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                string? message = null;
                foreach (var file in Directory.EnumerateFiles(folder, "*.mtidx"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        var stamp = (info.Length, info.LastWriteTimeUtc);
                        if (!force && loadedSnapshots.TryGetValue(file, out var loaded) && loaded == stamp)
                        {
                            continue;
                        }

                        Index.LoadSource(file);
                        loadedSnapshots[file] = stamp;
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        Store.Log(ex, "载入索引 " + file);
                        message = "部分索引无法载入：" + Path.GetFileName(file) + "。可重新建立该索引。";
                    }
                }

                return message;
            });
            IndexLoadMessage = failure ?? $"已载入 {Index.Count:N0} 条搜索索引";
        }
        catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
        {
            Store.Log(ex, "载入索引目录 " + folder);
            IndexLoadMessage = "无法载入索引目录：" + folder + "。请检查该目录的访问权限。";
        }
        finally
        {
            loadingIndexes = false;
            if (reloadRequested)
            {
                reloadRequested = false;
                indexReload.Start();
            }
        }

        if (changed)
        {
            foreach (var window in Browsers)
            {
                window.OnIndexesLoaded();
            }
        }
    }

    private async Task RestoreVolumeIndexes()
    {
        await LoadIndexes();
        if (Stopping || arguments.Contains("--smoke-test"))
        {
            return;
        }

        var sources = Index.Sources.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indexed = VolumeIndexStatus.AvailableVolumes().Where(volume => sources.Contains(volume) && HasDiskSnapshot(volume)).ToArray();
        if (Settings.AutoIndexVolumes == null)
        {
            Settings.AutoIndexVolumes = indexed.ToList();
            if (indexed.Length > 0)
            {
                Save();
            }
        }

        await StartVolumeIndexes(indexed.Where(volume => IsVolumeAutoEnabled(volume)));
    }

    private bool HasDiskSnapshot(string volume) => File.Exists(Path.Combine(Store.Root, "indexes", volume[0] + ".mtidx"));

    internal bool IsVolumeAutoEnabled(string volume) => Settings.AutoIndexVolumes?.Contains(volume, StringComparer.OrdinalIgnoreCase) ?? HasDiskSnapshot(volume);

    internal void SetVolumeAutoEnabled(string volume, bool enabled)
    {
        Settings.AutoIndexVolumes ??= VolumeIndexStatus.AvailableVolumes().Where(HasDiskSnapshot).ToList();
        if (enabled == IsVolumeAutoEnabled(volume))
        {
            return;
        }

        if (enabled)
        {
            Settings.AutoIndexVolumes.Add(volume);
        }
        else
        {
            Settings.AutoIndexVolumes.RemoveAll(value => string.Equals(value, volume, StringComparison.OrdinalIgnoreCase));
        }

        Save();
    }

    internal bool IsVolumeIndexRunning(string volume)
    {
        var status = VolumeIndexStatus.Read(Store.Root, volume);
        return IsVolumeIndexRunning(volume, status);
    }

    internal bool IsVolumeIndexRunning(string volume, VolumeIndexStatus? status)
    {
        if (volumeWorkers.TryGetValue(volume, out var request))
        {
            return status?.Request != request || !status.Failed;
        }

        return status?.IsLive() == true;
    }

    internal async Task StartVolumeIndex(string volume)
    {
        if (!Index.Sources.Contains(volume, StringComparer.OrdinalIgnoreCase))
        {
            SetVolumeAutoEnabled(volume, true);
        }

        await StartVolumeIndexes([volume]);
    }

    private async Task StartVolumeIndexes(IEnumerable<string> volumes)
    {
        string[] selected = volumes.Where(volume => !IsVolumeIndexRunning(volume)).ToArray();
        if (selected.Length == 0)
        {
            return;
        }

        string request = Guid.NewGuid().ToString("N");
        foreach (string volume in selected)
        {
            volumeWorkers[volume] = request;
        }

        string label = string.Join("、", selected);
        try
        {
            VolumeWorkerMessage = $"正在请求 {label} 的管理员索引权限…";
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add(selected.Length == 1 ? "--index-volume" : "--index-volumes");
            start.ArgumentList.Add(string.Join(',', selected));
            start.ArgumentList.Add("--profile");
            start.ArgumentList.Add(Store.Root);
            start.ArgumentList.Add("--watch-parent");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            start.ArgumentList.Add("--index-request");
            start.ArgumentList.Add(request);
            using var process = await Task.Run(() => Process.Start(start)) ?? throw new IOException("索引辅助进程未启动");
            VolumeWorkerMessage = $"{label} 辅助进程已启动，写入快照后将自动载入。";
            await process.WaitForExitAsync(Lifetime.Token);
            VolumeWorkerMessage = process.ExitCode switch
            {
                0 => $"{label} 磁盘索引辅助进程已结束。",
                3 => $"{label} 已有索引辅助进程正在运行。",
                4 => $"{label} 无法写入索引状态，请检查便携版数据目录的写入权限。",
                _ => $"{label} 索引辅助进程失败，请查看下面的磁盘状态，或使用“添加文件夹索引”。"
            };
        }
        catch (System.ComponentModel.Win32Exception ex)when (ex.NativeErrorCode == 1223)
        {
            VolumeWorkerMessage = $"已取消 {label} 的管理员授权，已有索引仍可搜索。";
        }
        catch (OperationCanceledException)when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Store.Log(ex, $"启动或监视 {label} 索引辅助进程");
            VolumeWorkerMessage = $"{label} 无法启动或监视管理员索引辅助进程：{ex.Message}。已有索引仍可搜索。";
        }
        finally
        {
            foreach (string volume in selected)
            {
                if (volumeWorkers.GetValueOrDefault(volume) == request)
                {
                    volumeWorkers.Remove(volume);
                }
            }
        }
    }

    internal void Quit()
    {
        if (Browsers.Count > 0)
        {
            PreferredBrowser().CaptureWindowSize();
        }

        SaveSession();
        Stopping = true;
        takeover?.Dispose();
        shellSelection?.Dispose();
        indexWatcher?.Dispose();
        indexReload.Stop();
        Lifetime.Cancel();
        foreach (var window in Browsers.ToArray())
        {
            window.Close();
        }

        tray?.Dispose();
        trayIcon?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        SaveSession();
        base.OnSessionEnding(e);
    }
}
