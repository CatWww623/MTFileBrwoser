using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private sealed record TabListEntry(TabItem Item, string Label, string Location);

    private void InitializeTabStrip(object sender, RoutedEventArgs args)
    {
        tabs.Loaded -= InitializeTabStrip;
        var template = tabs.Template;
        var strip = (Grid)template.FindName("TabStrip", tabs);
        var scroll = (ScrollViewer)template.FindName("HeaderScroll", tabs);
        var left = (Button)template.FindName("ScrollTabsLeft", tabs);
        var right = (Button)template.FindName("ScrollTabsRight", tabs);
        var showList = (Button)template.FindName("AllTabsButton", tabs);
        var popup = (Popup)template.FindName("AllTabsPopup", tabs);
        var searchBox = (TextBox)template.FindName("TabListSearch", tabs);
        var list = (ListBox)template.FindName("TabList", tabs);
        var empty = (TextBlock)template.FindName("TabListEmpty", tabs);

        void UpdateArrows()
        {
            // 溢出时为两侧箭头预留空间，滚动到边缘时只隐藏对应箭头。
            bool overflow = scroll.ExtentWidth > strip.ActualWidth - showList.ActualWidth - showList.Margin.Left - showList.Margin.Right + .5;
            left.Visibility = overflow ? scroll.HorizontalOffset > .5 ? Visibility.Visible : Visibility.Hidden : Visibility.Collapsed;
            right.Visibility = overflow ? scroll.HorizontalOffset < scroll.ScrollableWidth - .5 ? Visibility.Visible : Visibility.Hidden : Visibility.Collapsed;
        }

        void ScrollBy(double distance)
        {
            CancelTabHover();
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + distance);
        }

        left.Click += (_, _) => ScrollBy(-160);
        right.Click += (_, _) => ScrollBy(160);
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (scroll.ScrollableWidth > .5)
            {
                ScrollBy(-e.Delta);
                e.Handled = true;
            }
        };
        scroll.ScrollChanged += (_, e) =>
        {
            UpdateArrows();
            if (Math.Abs(e.ViewportWidthChange) > .5)
            {
                QueueTabReveal();
            }
        };
        strip.SizeChanged += (_, _) => UpdateArrows();
        UpdateArrows();

        void Filter()
        {
            string query = searchBox.Text.Trim();
            var entries = AllTabs.Select((tab, index) => new TabListEntry(tab.Item, $"{index + 1}. {tab.DisplayName}", tab.Location))
                .Where(entry => entry.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) || entry.Location.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = entries;
            list.SelectedItem = entries.FirstOrDefault(entry => entry.Item == tabs.SelectedItem) ?? entries.FirstOrDefault();
            if (list.SelectedItem != null)
            {
                list.ScrollIntoView(list.SelectedItem);
            }

            empty.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Select(TabListEntry entry)
        {
            popup.IsOpen = false;
            if (tabs.Items.Contains(entry.Item))
            {
                tabs.SelectedItem = entry.Item;
                QueueTabReveal();
            }
        }

        popup.PlacementTarget = showList;
        showList.Click += (_, _) =>
        {
            if (popup.IsOpen)
            {
                popup.IsOpen = false;
                return;
            }

            CancelTabHover();
            popup.HorizontalOffset = showList.ActualWidth - ((Border)popup.Child).Width;
            searchBox.Text = "";
            Filter();
            popup.IsOpen = true;
        };
        popup.Opened += (_, _) => searchBox.Focus();
        popup.Closed += (_, _) => list.ItemsSource = null;
        searchBox.TextChanged += (_, _) =>
        {
            if (popup.IsOpen)
            {
                Filter();
            }
        };
        searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && list.SelectedItem != null)
            {
                list.ScrollIntoView(list.SelectedItem);
                list.UpdateLayout();
                (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem)?.Focus();
                e.Handled = true;
            }
        };
        ((UIElement)popup.Child).PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                popup.IsOpen = false;
                showList.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && list.SelectedItem is TabListEntry entry)
            {
                Select(entry);
                e.Handled = true;
            }
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem { Content: TabListEntry entry })
            {
                Select(entry);
                e.Handled = true;
            }
        };
    }

    private void QueueTabReveal(bool includeAddButton = false)
    {
        if (tabs.SelectedItem is not TabItem target)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
        {
            if (!ReferenceEquals(tabs.SelectedItem, target) || !target.IsLoaded ||
                tabs.Template.FindName("HeaderScroll", tabs) is not ScrollViewer { Content: UIElement content } scroll ||
                scroll.ViewportWidth <= 0)
            {
                return;
            }

            double start = target.TranslatePoint(new Point(), content).X;
            double end = start + target.ActualWidth;
            if (includeAddButton && tabs.Items[tabs.Items.Count - 1] == target && tabs.Template.FindName("AddFolderTab", tabs) is Button add)
            {
                double addEnd = add.TranslatePoint(new Point(add.ActualWidth + add.Margin.Right, 0), content).X;
                if (addEnd - start <= scroll.ViewportWidth)
                {
                    end = addEnd;
                }
            }

            if (start < scroll.HorizontalOffset - .5)
            {
                scroll.ScrollToHorizontalOffset(start);
            }
            else if (end > scroll.HorizontalOffset + scroll.ViewportWidth + .5)
            {
                scroll.ScrollToHorizontalOffset(end - scroll.ViewportWidth);
            }
        }));
    }
}
