using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal static class WindowRecoveryVerification
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    internal static async Task Run(BrowserApplication app, MainWindow window, string fixture, List<string> results)
    {
        void Check(bool condition, string name)
        {
            if (!condition)
            {
                throw new InvalidOperationException(name);
            }

            results.Add(name + "：通过");
        }

        bool closeToTray = app.Settings.CloseToTray;
        bool takeover = app.Settings.TakeoverEnabled;
        var source = new Window { Title = "外部打开验证来源", Width = 300, Height = 200, ShowActivated = false };
        try
        {
            app.Settings.CloseToTray = true;
            string original = Path.Combine(fixture, "原目录");
            string other = Path.Combine(fixture, "新目录");
            Directory.CreateDirectory(original);
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(original, "定位文件.txt"), "窗口恢复验证");
            window.OpenLocation(original);
            await window.Navigate(window.Current!, original);
            var handle = new WindowInteropHelper(window).Handle;

            window.Close();
            Check(!window.IsVisible && window.Visibility == Visibility.Hidden && !Native.IsWindowVisible(handle) && app.Browsers.Contains(window), "关闭最后窗口只隐藏到后台，主程序仍保留");
            await Task.Delay(220);
            Check(!Native.IsWindowVisible(handle), "正常关闭到后台不会自行弹回");

            ShowWindow(handle, 4);
            Check(Native.IsWindowVisible(handle) && window.Visibility == Visibility.Hidden, "原生显示确实重现外壳可见但内容隐藏的状态");
            await WaitFor(() => window.BrowserContentVisible);
            await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            Check(window.Content is FrameworkElement { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 }, "原生唤起后自动恢复真实界面内容和布局");

            window.Close();
            ShowWindow(handle, 4);
            window.Close();
            await Task.Delay(220);
            Check(!window.IsVisible && !Native.IsWindowVisible(handle), "原生恢复排队后再次关闭，旧恢复不会把窗口弹回");

            Native.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x40);
            await WaitFor(() => window.BrowserContentVisible);
            Check(window.BrowserContentVisible, "通过原生位置消息显示也能恢复内容");

            window.Close();
            BrowserApplication.PresentBrowser(window, mayActivate: _ => false);
            await Task.Delay(120);
            Check(!window.IsVisible && !Native.IsWindowVisible(handle), "已取消的外部激活不会擅自显示后台窗口");

            app.HandleRequest(["--open", original]);
            Check(window.BrowserContentVisible && Locations.Same(window.CurrentLocation, original), "后台收到直接打开请求恢复原目录和内容");

            window.Close();
            Check(await window.ReceiveExternal(other, []) && window.BrowserContentVisible && Locations.Same(window.CurrentLocation, other), "后台外部请求新目录先恢复内容再处理焦点");

            window.WindowState = WindowState.Maximized;
            window.Close();
            Check(!window.BrowserContentVisible && window.WindowState == WindowState.Maximized, "最大化关闭到后台保留窗口状态");
            BrowserApplication.PresentBrowser(window, mayActivate: _ => false);
            Check(!window.BrowserContentVisible && !Native.IsWindowVisible(handle), "用户已切走时不显示后台最大化窗口");
            BrowserApplication.PresentBrowser(window, focusTarget: window.Current);
            await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            Check(window.WindowState == WindowState.Maximized && window.BrowserContentVisible && window.Content is FrameworkElement { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 }, "外部唤起后保持最大化并显示真实内容");
            window.WindowState = WindowState.Normal;
            window.WindowState = WindowState.Minimized;
            BrowserApplication.PresentBrowser(window);
            Check(window.WindowState == WindowState.Normal && window.BrowserContentVisible, "最小化后外部恢复保持真实内容可见");

            source.Show();
            app.Settings.TakeoverEnabled = true;
            window.Close();
            ExplorerHandoffReceipt? receipt = null;
            var foreground = Native.GetForegroundWindow();
            bool received = await window.ReceiveExternal(original, [Path.Combine(original, "定位文件.txt")], new WindowInteropHelper(source).Handle, foreground, () => true, value => receipt = value);
            Check(received && receipt?.StillReady() == true && window.BrowserContentVisible && window.Current!.Selected.Single().Name == "定位文件.txt", "模拟外部目录交接，后台恢复后选中正确文件且内容就绪");
            window.Close();
            Check(receipt?.StillReady() == false, "用户再次关闭后旧交接回执失效，不能按已就绪继续提起");

            for (int i = 0; i < 5; i++)
            {
                ShowWindow(handle, 4);
                await WaitFor(() => window.BrowserContentVisible);
                window.Close();
            }

            await Task.Delay(150);
            Check(!window.IsVisible && !Native.IsWindowVisible(handle), "连续五轮原生唤起和关闭后状态仍一致");
            window.RestoreBrowserVisibility("验证结束恢复");
        }
        finally
        {
            source.Close();
            app.Settings.CloseToTray = closeToTray;
            app.Settings.TakeoverEnabled = takeover;
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        long deadline = Environment.TickCount64 + 5000;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException("原生显示后未恢复界面内容");
            }

            await Task.Delay(25);
        }
    }
}
