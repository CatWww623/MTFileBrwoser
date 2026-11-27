using System.Windows.Controls.Primitives;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private const string FavoriteGroupDragFormat = "MTFileBrowser.FavoriteGroup";

    private void WireFavoriteGroupDrag(FrameworkElement control, string groupName)
    {
        FrameworkElement? HeaderAt(DependencyObject? source)
        {
            if (control is not Expander expander)
            {
                return control;
            }

            for (var node = source; node != null && node != expander; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            {
                if (node is ToggleButton toggle && toggle.TemplatedParent == expander)
                {
                    return toggle;
                }
            }

            return null;
        }

        FrameworkElement? pressedHeader = null;
        Point start = default;
        control.AllowDrop = true;
        control.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressedHeader = HeaderAt(e.OriginalSource as DependencyObject);
            if (pressedHeader != null)
            {
                start = e.GetPosition(pressedHeader);
            }
        };
        control.PreviewMouseLeftButtonUp += (_, _) => pressedHeader = null;
        control.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                pressedHeader = null;
                return;
            }

            if (pressedHeader == null)
            {
                return;
            }

            var delta = e.GetPosition(pressedHeader) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            var source = pressedHeader;
            pressedHeader = null;
            e.Handled = true;
            DragDrop.DoDragDrop(source, new DataObject(FavoriteGroupDragFormat, groupName), DragDropEffects.Move);
        };
        control.DragOver += (_, e) =>
        {
            if (e.Data.GetData(FavoriteGroupDragFormat, false) is string source)
            {
                bool canMove = source != groupName && App.Settings.FavoriteGroupOrder.Contains(source) && HeaderAt(e.OriginalSource as DependencyObject) != null;
                e.Effects = canMove ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            }
            else if (control is Button && FindDraggedFavorite(e.Data) is Favorite favorite)
            {
                e.Effects = favorite.Group == groupName ? DragDropEffects.None : DragDropEffects.Move;
                e.Handled = true;
            }
        };
        control.Drop += (_, e) =>
        {
            if (e.Data.GetData(FavoriteGroupDragFormat, false) is string source)
            {
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if (HeaderAt(e.OriginalSource as DependencyObject) is FrameworkElement header)
                {
                    var point = e.GetPosition(header);
                    bool after = control is Expander ? point.Y >= header.ActualHeight / 2 : point.X >= header.ActualWidth / 2;
                    if (MoveFavoriteGroup(source, groupName, after))
                    {
                        e.Effects = DragDropEffects.Move;
                    }
                }
            }
            else if (control is Button && FindDraggedFavorite(e.Data) is Favorite favorite && favorite.Group != groupName)
            {
                favorite.Group = groupName;
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                App.RefreshFavorites();
            }
        };
    }

    private bool MoveFavoriteGroup(string source, string target, bool after)
    {
        var order = App.Settings.FavoriteGroupOrder;
        int sourceIndex = order.IndexOf(source);
        int targetIndex = order.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
        {
            return false;
        }

        int insertAt = targetIndex + (after ? 1 : 0) - (sourceIndex < targetIndex ? 1 : 0);
        if (insertAt == sourceIndex)
        {
            return false;
        }

        order.RemoveAt(sourceIndex);
        order.Insert(insertAt, source);
        App.RefreshFavorites();
        return true;
    }
}
