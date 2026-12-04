using System.ComponentModel;
using System.Collections;
using System.Runtime.InteropServices;
using System.Windows.Data;

namespace MTFileBrowser.App;
internal sealed class FileListGrid : DataGrid
{
    internal void ReplaceSelection(IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == Items.Count && entries.Count != 0)
        {
            SelectAll();
            return;
        }
        BeginUpdateSelectedItems();
        try
        {
            SelectedItems.Clear();
            foreach (var entry in entries)
            {
                SelectedItems.Add(entry);
            }
        }
        finally
        {
            EndUpdateSelectedItems();
        }
    }
}

internal sealed class BrowserTab
{
    internal readonly string Id;
    internal string Location;
    internal bool Pinned;
    internal readonly NavigationHistory History = new();
    internal readonly TabItem Item = new();
    internal readonly Grid ContentRoot = new();
    internal readonly DockPanel FilePane = new();
    internal readonly Border BlankLane = new() { Width = 18, ToolTip = "右键打开目录菜单" };
    internal ScrollViewer? DevicePage;
    internal readonly FileListGrid List = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        IsTextSearchEnabled = false,
        SelectionMode = DataGridSelectionMode.Extended,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        EnableRowVirtualization = true,
        EnableColumnVirtualization = true,
        RowHeaderWidth = 0
    };
    internal List<FileEntry> Entries = [];
    internal CancellationTokenSource Loading = new();
    internal string Filter = "";
    internal bool IsSearch;
    internal bool Navigating;
    internal (CancellationTokenSource Navigation, string Path)? OperationSelection;
    internal int SearchMode;
    internal string? DeleteSummary;
    internal string? ShellDisplayName;
    internal string DisplayName => ShellDisplayName ?? Locations.Title(Location);
    private DataGridTextColumn? deletedAtColumn;
    private DataGridColumn? sortColumn;
    private ListSortDirection sortDirection = ListSortDirection.Ascending;
    private readonly FileNameJump fileNameJump = new();
    internal BrowserTab(string location, bool pinned, string? id = null)
    {
        Id = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id;
        Location = location;
        Pinned = pinned;
        Item.Tag = this;
        List.SetResourceReference(FrameworkElement.StyleProperty, typeof(DataGrid));
        Appearance.Brush(BlankLane, Border.BackgroundProperty, "Surface");
        DockPanel.SetDock(BlankLane, Dock.Right);
        FilePane.Children.Add(BlankLane);
        FilePane.Children.Add(List);
        ContentRoot.Children.Add(FilePane);
        Item.Content = ContentRoot;
        VirtualizingPanel.SetIsVirtualizing(List, true);
        VirtualizingPanel.SetVirtualizationMode(List, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(List, true);
        List.PreviewTextInput += (_, e) =>
        {
            if (List.IsVisible && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == ModifierKeys.None)
            {
                e.Handled = JumpToName(e.Text);
            }
        };
        List.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!List.IsKeyboardFocusWithin)
            {
                fileNameJump.Reset();
            }
        };
        List.PreviewMouseDown += (_, _) => fileNameJump.Reset();
        var template = new DataTemplate();
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icon = new FrameworkElementFactory(typeof(FileIconImage));
        icon.SetValue(FrameworkElement.WidthProperty, 20d);
        icon.SetValue(FrameworkElement.HeightProperty, 20d);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
        icon.SetBinding(FileIconImage.EntryProperty, new Binding());
        row.AppendChild(icon);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        row.AppendChild(name);
        template.VisualTree = row;
        List.Columns.Add(new DataGridTemplateColumn { Header = "名称", CellTemplate = template, Width = new DataGridLength(1, DataGridLengthUnitType.Star), SortMemberPath = "Name", MinWidth = 200 });
        List.Columns.Add(new DataGridTextColumn { Header = "修改日期", Binding = new Binding("ModifiedText"), Width = 170, SortMemberPath = "Modified" });
        List.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding("Kind"), Width = 130, SortMemberPath = "Kind" });
        List.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Binding("SizeText"), Width = 95, SortMemberPath = "Size" });
        List.Sorting += (_, e) =>
        {
            e.Handled = true;
            var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            ApplySort(e.Column, direction);
        };
    }

    internal void Display(List<FileEntry> entries)
    {
        if (!IsSearch && Locations.Same(Location, Locations.RecycleBin))
        {
            if (deletedAtColumn == null)
            {
                deletedAtColumn = new DataGridTextColumn { Header = "删除日期", Binding = new Binding(nameof(FileEntry.DeletedAtText)), SortMemberPath = nameof(FileEntry.DeletedAtUtc), Width = 170 };
                List.Columns.Insert(1, deletedAtColumn);
            }
        }
        else if (deletedAtColumn != null)
        {
            List.Columns.Remove(deletedAtColumn);
            deletedAtColumn = null;
        }

        Entries = entries;
        List.ItemsSource = entries;
        ApplyFilter(Filter);
        if (sortColumn != null && !List.Columns.Contains(sortColumn))
        {
            ResetSort();
        }

        ApplySort(sortColumn ?? List.Columns[0], sortDirection);
    }

    internal void ResetSort()
    {
        sortColumn = null;
        sortDirection = ListSortDirection.Ascending;
    }

    private void ApplySort(DataGridColumn column, ListSortDirection direction)
    {
        if (CollectionViewSource.GetDefaultView(List.ItemsSource) is not ListCollectionView view)
        {
            return;
        }

        sortColumn = column;
        sortDirection = direction;
        view.CustomSort = new EntryOrder(column.SortMemberPath, direction);

        foreach (var header in List.Columns)
        {
            header.SortDirection = header == column ? direction : null;
        }
    }

    internal void ApplyFilter(string value)
    {
        Filter = value;
        var view = CollectionViewSource.GetDefaultView(List.ItemsSource);
        if (view != null)
        {
            view.Filter = item => item is FileEntry entry && entry.Name.Contains(value, StringComparison.CurrentCultureIgnoreCase);
        }
    }

    internal FileEntry[] Selected => List.SelectedItems.Cast<FileEntry>().ToArray();

    internal bool JumpToName(string text)
    {
        if (!fileNameJump.TryMatch(List.Items, List.SelectedIndex, Location, text, out var entry))
        {
            return false;
        }

        if (entry != null)
        {
            List.CurrentCell = new DataGridCellInfo(entry, List.Columns[0]);
            List.SelectedItem = entry;
            List.ScrollIntoView(entry);
        }
        return true;
    }

    private sealed class EntryOrder(string column, ListSortDirection direction) : IComparer
    {
        public int Compare(object? left, object? right)
        {
            if (left is not FileEntry a || right is not FileEntry b)
            {
                return 0;
            }

            int group = b.IsFolder.CompareTo(a.IsFolder);
            if (group != 0)
            {
                return group;
            }

            int result = column switch
            {
                nameof(FileEntry.DeletedAtUtc) => Nullable.Compare(a.DeletedAtUtc, b.DeletedAtUtc),
                nameof(FileEntry.Modified) => a.Modified.CompareTo(b.Modified),
                nameof(FileEntry.Size) => Nullable.Compare<long>(a.SizeKnown ? a.Size : null, b.SizeKnown ? b.Size : null),
                nameof(FileEntry.Kind) => NaturalCompare(a.Kind, b.Kind),
                "Location" => NaturalCompare(a.Location, b.Location),
                _ => NaturalCompare(a.Name, b.Name)
            };
            if (result != 0)
            {
                return direction == ListSortDirection.Ascending ? Math.Sign(result) : -Math.Sign(result);
            }

            result = NaturalCompare(a.Name, b.Name);
            return result != 0 ? result : StringComparer.OrdinalIgnoreCase.Compare(a.Location, b.Location);
        }
    }

    internal static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string a, string b);
}

internal sealed class FileIconImage : Image
{
    internal static readonly DependencyProperty EntryProperty = DependencyProperty.Register("Entry", typeof(FileEntry), typeof(FileIconImage), new PropertyMetadata(null, (target, args) => ((FileIconImage)target).UpdateIcon(args.NewValue as FileEntry)));
    private int version;
    private int loadedPixels;
    private static HashSet<string> cutPaths = new(StringComparer.OrdinalIgnoreCase);
    private static uint cutSequence;
    private static event Action? CutChanged;

    internal static void SetCutPaths(IEnumerable<string> paths, uint sequence)
    {
        cutPaths = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        cutSequence = sequence;
        CutChanged?.Invoke();
    }

    internal static void ReconcileCutClipboard()
    {
        if (cutPaths.Count > 0 && cutSequence != Native.GetClipboardSequenceNumber())
        {
            SetCutPaths([], 0);
        }
    }

    private void RefreshCutAppearance()
    {
        Opacity = GetValue(EntryProperty) is FileEntry entry && cutPaths.Contains(entry.Location) ? 0.45 : 1;
    }

    internal void ReloadOverlay()
    {
        if (GetValue(EntryProperty) is FileEntry entry)
        {
            UpdateIcon(entry, TargetPixels(VisualTreeHelper.GetDpi(this)), true);
        }
    }

    public FileIconImage()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += (_, _) =>
        {
            CutChanged += RefreshCutAppearance;
            RefreshCutAppearance();
            ReloadOverlay();
        };
        Unloaded += (_, _) => CutChanged -= RefreshCutAppearance;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshForScale(newDpi);
    }

    private int TargetPixels(DpiScale dpi)
    {
        double width = double.IsFinite(Width) && Width > 0 ? Width : 16;
        double height = double.IsFinite(Height) && Height > 0 ? Height : 16;
        return Math.Clamp((int)Math.Ceiling(Math.Max(width * dpi.DpiScaleX, height * dpi.DpiScaleY)), 16, 256);
    }

    private void RefreshForScale(DpiScale dpi)
    {
        int pixels = TargetPixels(dpi);
        if (pixels != loadedPixels && GetValue(EntryProperty) is FileEntry entry)
        {
            UpdateIcon(entry, pixels);
        }
    }

    private void UpdateIcon(FileEntry? entry) => UpdateIcon(entry, TargetPixels(VisualTreeHelper.GetDpi(this)));

    private async void UpdateIcon(FileEntry? entry, int pixels, bool keepCurrent = false)
    {
        int requested = Interlocked.Increment(ref version);
        loadedPixels = pixels;
        RefreshCutAppearance();
        if (!keepCurrent || Source == null)
        {
            Source = entry == null ? null : Native.Icon(entry, pixels);
        }
        var iconEntry = entry?.IconLocation is { Length: > 0 } location ? entry with { Location = location } : entry;
        if (iconEntry != null && await Native.ResolveIcon(iconEntry, () => Volatile.Read(ref version) == requested, pixels) is { } actual && version == requested)
        {
            Source = actual;
        }
    }
}
