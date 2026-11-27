using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private DispatcherOperation? visibilityRecovery;
    private int visibilityRequestVersion;
    private bool restoringVisibility;
    private bool hidingToTray;
    private string visibilityChangeSource = "系统或外部";

    internal bool BrowserContentVisible => Visibility == Visibility.Visible && IsVisible && Native.IsWindowVisible(new WindowInteropHelper(this).Handle);

    internal bool RestoreBrowserVisibility(string source, bool restoreMinimized = true)
    {
        Dispatcher.VerifyAccess();
        if (App.Stopping || !App.Browsers.Contains(this) || hidingToTray)
        {
            return false;
        }

        bool restore = Visibility != Visibility.Visible || !IsVisible || restoreMinimized && WindowState == WindowState.Minimized;
        if (!restore)
        {
            return BrowserContentVisible;
        }

        TraceWindowVisibility("恢复前", source);
        bool activated = ShowActivated;
        string previousSource = visibilityChangeSource;
        restoringVisibility = true;
        visibilityChangeSource = source;
        try
        {
            if (Visibility != Visibility.Visible || !IsVisible)
            {
                // 框架只允许以可激活方式显示最大化窗口。
                ShowActivated = WindowState == WindowState.Maximized;
                Show();
            }

            if (restoreMinimized && WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
        }
        finally
        {
            ShowActivated = activated;
            visibilityChangeSource = previousSource;
            restoringVisibility = false;
            TraceWindowVisibility("恢复后", source);
        }

        return BrowserContentVisible;
    }

    private void QueueNativeVisibilityRecovery(string source)
    {
        if (App.Stopping || restoringVisibility || hidingToTray || IsVisible && Visibility == Visibility.Visible || !Native.IsWindowVisible(new WindowInteropHelper(this).Handle) || visibilityRecovery?.Status == DispatcherOperationStatus.Pending)
        {
            return;
        }

        int version = visibilityRequestVersion;
        TraceWindowVisibility("发现原生显示与内容隐藏不一致", source);
        visibilityRecovery = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            visibilityRecovery = null;
            // 等当前原生消息结束再核对，关闭到后台或后来的隐藏优先于旧恢复请求。
            if (version == visibilityRequestVersion && !App.Stopping && App.Browsers.Contains(this) && Native.IsWindowVisible(new WindowInteropHelper(this).Handle))
            {
                // 被动显示最大化窗口会激活它。若用户在其他窗口，等本窗口收到激活消息再恢复。
                if (WindowState != WindowState.Maximized || Native.GetForegroundWindow() == new WindowInteropHelper(this).Handle)
                {
                    RestoreBrowserVisibility(source, restoreMinimized: false);
                }
            }
        }));
    }

    private void TraceWindowVisibility(string stage, string source)
    {
        var handle = new WindowInteropHelper(this).Handle;
        App.LogHandoff([$"{DateTimeOffset.Now:O} 窗口显隐 窗口=0x{handle.ToInt64():X} 阶段={stage}，来源={source}，序号={visibilityRequestVersion}，Visibility={Visibility}，框架可见={IsVisible}，原生可见={handle != IntPtr.Zero && Native.IsWindowVisible(handle)}，窗口状态={WindowState}"]);
    }
}
