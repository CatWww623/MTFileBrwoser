using System.Diagnostics;
using System.Text.Json;
using System.Windows.Interop;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private string? diagnosticSelectionSource;
    private string diagnosticHandoff = "无";

    private void SelectTabWithTrace(TabItem item, string source)
    {
        string? previous = diagnosticSelectionSource;
        diagnosticSelectionSource = source;
        try
        {
            TraceTabEvent("设置目标标签", $"来源={source}，目标={(item.Tag as BrowserTab)?.Location}");
            tabs.SelectedItem = item;
        }
        finally
        {
            diagnosticSelectionSource = previous;
        }
    }

    private void TraceTabChange(SelectionChangedEventArgs change)
    {
        if (!App.Settings.TakeoverEnabled)
        {
            return;
        }

        var removed = change.RemovedItems.OfType<TabItem>().Select(item => (item.Tag as BrowserTab)?.Location).ToArray();
        var added = change.AddedItems.OfType<TabItem>().Select(item => (item.Tag as BrowserTab)?.Location).ToArray();
        string stack = string.Join(" <- ", new StackTrace(false).GetFrames().Skip(1).Take(22).Select(frame => frame.GetMethod()).Select(method => $"{method?.DeclaringType?.FullName}.{method?.Name}"));
        TraceTabEvent("标签已切换", $"来源={diagnosticSelectionSource ?? "控件或输入事件，见调用链"}，旧={JsonSerializer.Serialize(removed)}，新={JsonSerializer.Serialize(added)}，焦点={DescribeFocus(Keyboard.FocusedElement)}，调用链={stack}");
    }

    private void TraceFocus(string stage, IInputElement? oldFocus, IInputElement? newFocus)
    {
        if (App.Settings.TakeoverEnabled)
        {
            TraceTabEvent(stage, $"旧={DescribeFocus(oldFocus)}，新={DescribeFocus(newFocus)}");
        }
    }

    internal string DescribeFocus(object? element)
    {
        string type = element?.GetType().Name ?? "空";
        for (var current = element as DependencyObject; current != null && current != this; current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is TabItem { Tag: BrowserTab tab })
            {
                return $"{type}（标签={tab.Location}）";
            }
        }

        return type;
    }

    internal void TraceTabEvent(string stage, string detail)
    {
        if (!App.Settings.TakeoverEnabled)
        {
            return;
        }

        App.LogHandoff([$"{DateTimeOffset.Now:O} 标签诊断 交接={diagnosticHandoff} 窗口=0x{new WindowInteropHelper(this).Handle.ToInt64():X} 阶段={stage} 当前标签={Current?.Id} 当前目录={Current?.Location} 活动={IsActive} 左键={Mouse.LeftButton} 修饰键={Keyboard.Modifiers} 详情={detail}"]);
    }
}
