using System.Windows.Automation;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private void SetupDevicePage(BrowserTab tab)
    {
        var page = new ScrollViewer
        {
            Name = "ComputerDevices",
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed
        };
        Appearance.Brush(page, Control.BackgroundProperty, "Surface");
        tab.DevicePage = page;
        tab.ContentRoot.Children.Add(page);
        UpdateDevicePage(tab);
    }

    private void UpdateDevicePage(BrowserTab tab)
    {
        if (tab.DevicePage == null)
        {
            return;
        }

        bool show = !tab.IsSearch && tab.Location == Locations.Computer;
        tab.DevicePage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        tab.FilePane.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (!show)
        {
            return;
        }

        var content = new StackPanel { Margin = new Thickness(14, 12, 14, 16) };
        var visible = tab.List.Items.Cast<FileEntry>().ToArray();
        AddSection("设备和驱动器", visible.Where(entry => !IsNetworkLocation(entry)));
        AddSection("网络位置", visible.Where(IsNetworkLocation));
        tab.DevicePage.Content = content;

        static bool IsNetworkLocation(FileEntry entry) => entry.Kind == "网络位置";

        void AddSection(string label, IEnumerable<FileEntry> entries)
        {
            var values = entries.OrderBy(entry => DriveLetter(entry.Location), StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Name, Comparer<string>.Create(BrowserTab.NaturalCompare)).ToArray();
            if (values.Length == 0 && label == "网络位置")
            {
                return;
            }

            var grid = new WrapPanel();
            var section = new Expander { Header = label, IsExpanded = true, Content = grid, Margin = new Thickness(0, 0, 0, 10) };
            Appearance.Brush(section, Control.ForegroundProperty, "Text");
            content.Children.Add(section);
            foreach (var entry in values)
            {
                grid.Children.Add(DeviceCard(tab, entry));
            }
        }
    }

    private Button DeviceCard(BrowserTab tab, FileEntry entry)
    {
        string? letter = DriveLetter(entry.Location);
        string label = letter != null && !entry.Name.Contains(letter, StringComparison.OrdinalIgnoreCase) ? $"{entry.Name} ({letter})" : entry.Name;
        var card = Appearance.Button(label, async () =>
        {
            if (Current != tab)
            {
                return;
            }

            if (entry.IsFolder)
            {
                if (entry.Kind == "网络位置")
                {
                    if (entry.BrowseTarget is string target)
                    {
                        OpenLocation(target);
                    }
                    else
                    {
                        SetStatus("无法读取网络快捷方式的目标：" + entry.Name);
                    }
                }
                else
                {
                    OpenEntry(entry);
                }
                return;
            }

            try
            {
                await ShellAccess.OpenComputerItem(entry);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, ex);
            }
        }, entry.Location);
        if (Equals(tab.List.SelectedItem, entry))
        {
            Appearance.Brush(card, Control.BackgroundProperty, "Raised");
        }
        card.Width = 250;
        card.Height = 66;
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.Margin = new Thickness(2, 2, 8, 4);
        AutomationProperties.SetName(card, label);
        var body = new DockPanel();
        var icon = new FileIconImage { Width = 42, Height = 42, Margin = new Thickness(0, 0, 9, 0) };
        icon.SetValue(FileIconImage.EntryProperty, entry);
        body.Children.Add(icon);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold });
        if (entry.Capacity is > 0 and long total)
        {
            double percent = DiskUsedPercent(total, entry.Size);
            var usage = new ProgressBar { Minimum = 0, Maximum = 100, Value = percent, Height = 13, Margin = new Thickness(0, 4, 0, 3), Focusable = false };
            if (DiskUsedColor(percent) is Color color)
            {
                usage.Foreground = new SolidColorBrush(color);
            }
            else
            {
                Appearance.Brush(usage, Control.ForegroundProperty, "Accent");
            }
            Appearance.Brush(usage, Control.BackgroundProperty, "Raised");
            AutomationProperties.SetName(usage, $"已使用 {percent:0.#}%");
            labels.Children.Add(usage);
            labels.Children.Add(new TextBlock { Text = FileEntry.FormatSize(entry.Size) + " 可用，共 " + FileEntry.FormatSize(total), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 });
        }
        else if (entry.Kind == "网络位置")
        {
            labels.Children.Add(new TextBlock { Text = entry.IsFolder ? "文件夹快捷方式" : "文件", FontSize = 11 });
        }

        body.Children.Add(labels);
        card.Content = body;
        return card;
    }

    internal static string? DriveLetter(string path) => path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' ? path[..2] : null;
    internal static double DiskUsedPercent(long total, long free) => 100d * (total - Math.Clamp(free, 0, total)) / total;
    internal static Color? DiskUsedColor(double percent) => percent >= 80 ? Color.FromRgb(205, 56, 62) : percent >= 50 ? Color.FromRgb(218, 161, 22) : null;
}
