namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    internal void BuildFavorites()
    {
        bookmarks.Children.Clear();
        sidebar.Children.Clear();
        AddSideHeading("工作空间");
        foreach (var item in new[]
        {
            ("此电脑", Locations.Computer),
            ("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("下载", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            ("回收站", Locations.RecycleBin),
            ("网络", Locations.Network),
            ("Linux", Locations.Linux)
        }

        )
        {
            var location = item.Item2;
            var button = Appearance.Button(item.Item1, () => OpenLocation(location), location);
            button.Content = IconLabel(item.Item1, location, true);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            sidebar.Children.Add(button);
        }

        AddSideHeading("收藏夹");
        var groups = App.Settings.Favorites.ToLookup(favorite => favorite.Group, StringComparer.Ordinal);
        foreach (string groupName in App.Settings.FavoriteGroupOrder)
        {
            var groupPanel = new StackPanel();
            var expander = new Expander
            {
                Header = groupName,
                IsExpanded = true,
                Content = groupPanel,
                ContextMenu = FavoriteGroupMenu(groupName),
                Margin = new Thickness(2, 5, 0, 2)
            };
            Appearance.Brush(expander, Control.ForegroundProperty, "Muted");
            WireFavoriteGroupDrag(expander, groupName);
            sidebar.Children.Add(expander);
            var groupButton = Appearance.Button("▾ " + groupName, () =>
            {
            }, "点击展开，右键管理，拖动分组可排序");
            groupButton.ContextMenu = FavoriteGroupMenu(groupName);
            var groupMenu = new ContextMenu();
            groupButton.Click += (_, _) =>
            {
                groupMenu.PlacementTarget = groupButton;
                groupMenu.IsOpen = true;
            };
            WireFavoriteGroupDrag(groupButton, groupName);
            bookmarks.Children.Add(groupButton);
            foreach (var favorite in groups[groupName])
            {
                AddTopFavorite(groupButton, groupMenu, favorite);
                var button = FavoriteButton(favorite);
                groupPanel.Children.Add(button);
            }
        }

        bookmarks.Children.Add(Appearance.Button("＋ 收藏", AddFavorite));
        AddSideHeading("磁盘与设备", () => OpenLocation(Locations.Computer));
        var tree = new TreeView();
        sidebar.Children.Add(tree);
        var drives = DriveInfo.GetDrives();
        foreach (var drive in drives)
        {
            string name = drive.Name;
            try
            {
                if (drive.IsReady)
                {
                    name += "  " + drive.VolumeLabel;
                }
            }
            catch
            {
            }

            tree.Items.Add(TreeNode(name, drive.Name));
        }

        tree.Items.Add(TreeNode("移动设备与系统位置", Locations.Computer, drives.Select(drive => Locations.Normalize(drive.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase)));
    }

    private ContextMenu FavoriteGroupMenu(string groupName)
    {
        var menu = new ContextMenu();
        AddMenu(menu, "重命名分组", () => RenameFavoriteGroup(groupName));
        AddMenu(menu, "删除分组", () => RemoveFavoriteGroup(groupName));
        return menu;
    }

    private void RenameFavoriteGroup(string groupName)
    {
        var favorites = App.Settings.Favorites;
        string? ValidateName(string input)
        {
            string name = input.Trim();
            if (name.Length == 0)
            {
                return "请输入分组名称。";
            }

            if (!string.Equals(name, groupName, StringComparison.Ordinal) && favorites.Any(favorite => favorite.Group != groupName && string.Equals(favorite.Group, name, StringComparison.OrdinalIgnoreCase)))
            {
                return "已存在同名分组，请使用其他名称。";
            }

            return null;
        }

        string? newName = Dialogs.Input(this, "重命名收藏分组", "新分组名称", groupName, validate: ValidateName)?.Trim();
        if (newName == null || newName == groupName)
        {
            return;
        }

        foreach (var favorite in favorites.Where(favorite => favorite.Group == groupName))
        {
            favorite.Group = newName;
        }

        var order = App.Settings.FavoriteGroupOrder;
        int index = order.IndexOf(groupName);
        if (index >= 0)
        {
            order[index] = newName;
        }

        App.RefreshFavorites();
    }

    private void RemoveFavoriteGroup(string groupName)
    {
        var favorites = App.Settings.Favorites;
        int count = favorites.Count(favorite => favorite.Group == groupName);
        if (count == 0 || !Dialogs.ConfirmRemoval(this, "删除收藏分组", $"删除「{groupName}」会移除该组内全部 {count} 条收藏快捷方式。磁盘上的原文件和文件夹不受影响。"))
        {
            return;
        }

        favorites.RemoveAll(favorite => favorite.Group == groupName);
        App.RefreshFavorites();
    }

    private void AddSideHeading(string label, Action? open = null)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, 15, 0, 6)
        };
        Appearance.Brush(text, TextBlock.ForegroundProperty, "Muted");
        if (open == null)
        {
            sidebar.Children.Add(text);
        }
        else
        {
            text.Margin = new Thickness(0);
            var button = Appearance.Button(label, open, "打开此电脑");
            button.Content = text;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 10, 0, 0);
            sidebar.Children.Add(button);
        }
    }

    private Button FavoriteButton(Favorite favorite)
    {
        var button = Appearance.Button(favorite.Name, () => OpenLocation(favorite.Location), favorite.Location);
        button.Content = IconLabel(favorite.Name, favorite.Location, favorite.IsFolder);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.ContextMenu = FavoriteMenu(favorite);
        Point? start = null;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => start = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                start = null;
                return;
            }

            if (start is not Point origin)
            {
                return;
            }

            var delta = e.GetPosition(button) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            start = null;
            e.Handled = true;
            DragDrop.DoDragDrop(button, new DataObject("MTFileBrowser.Favorite", favorite.Id), DragDropEffects.Move);
        };
        button.AllowDrop = true;
        button.DragOver += (_, e) =>
        {
            if (FindDraggedFavorite(e.Data) is Favorite moved)
            {
                e.Effects = moved != favorite ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            }
        };
        button.Drop += (_, e) =>
        {
            if (FindDraggedFavorite(e.Data) is not Favorite moved)
            {
                return;
            }

            e.Handled = true;
            e.Effects = DragDropEffects.None;
            var favorites = App.Settings.Favorites;
            int source = favorites.IndexOf(moved);
            int target = favorites.IndexOf(favorite);
            if (source < 0 || target < 0 || source == target)
            {
                return;
            }

            bool after = e.GetPosition(button).Y >= button.ActualHeight / 2;
            int insertAt = target + (after ? 1 : 0) - (source < target ? 1 : 0);
            if (source == insertAt && moved.Group == favorite.Group)
            {
                return;
            }

            favorites.RemoveAt(source);
            moved.Group = favorite.Group;
            favorites.Insert(insertAt, moved);
            e.Effects = DragDropEffects.Move;
            App.RefreshFavorites();
        };
        return button;
    }

    private void AddTopFavorite(Button groupButton, ContextMenu groupMenu, Favorite favorite)
    {
        AddMenu(groupMenu, IconLabel(favorite.Name, favorite.Location, favorite.IsFolder), () => OpenLocation(favorite.Location));
        var item = (MenuItem)groupMenu.Items[groupMenu.Items.Count - 1];
        item.ContextMenu = FavoriteMenu(favorite);
        item.PreviewMouseRightButtonUp += (_, e) =>
        {
            // 先关闭收藏列表，让单条收藏的菜单接管鼠标。
            e.Handled = true;
            groupMenu.IsOpen = false;
            var menu = item.ContextMenu;
            menu.PlacementTarget = groupButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            Dispatcher.BeginInvoke(new Action(() => menu.IsOpen = groupButton.IsLoaded));
        };
    }

    private ContextMenu FavoriteMenu(Favorite favorite)
    {
        var menu = new ContextMenu();
        AddMenu(menu, "打开", () => OpenLocation(favorite.Location));
        AddMenu(menu, "修改名称", () =>
        {
            var value = Dialogs.Input(this, "修改收藏", "名称", favorite.Name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                favorite.Name = value;
                App.RefreshFavorites();
            }
        });
        AddMenu(menu, "修改位置", () =>
        {
            var value = Dialogs.Input(this, "修改收藏", "文件、程序、目录或系统位置", favorite.Location);
            if (!string.IsNullOrWhiteSpace(value))
            {
                favorite.Location = Locations.Normalize(value);
                favorite.IsFolder = null;
                App.RefreshFavorites();
            }
        });
        AddMenu(menu, "更换分组", () =>
        {
            var value = ChooseFavoriteGroup("更换分组", favorite.Group);
            if (!string.IsNullOrWhiteSpace(value))
            {
                favorite.Group = value;
                App.RefreshFavorites();
            }
        });
        AddMenu(menu, "向前移动", () =>
        {
            int index = App.Settings.Favorites.IndexOf(favorite);
            if (index > 0)
            {
                App.Settings.Favorites.RemoveAt(index);
                App.Settings.Favorites.Insert(index - 1, favorite);
                App.RefreshFavorites();
            }
        });
        AddMenu(menu, "移除收藏", () =>
        {
            App.Settings.Favorites.Remove(favorite);
            App.RefreshFavorites();
        });
        return menu;
    }

    private static FrameworkElement IconLabel(string label, string location, bool? isFolder)
    {
        string fileName = Path.GetFileName(location.TrimEnd('\\', '/'));
        bool folder = isFolder ?? (Locations.IsShell(location) || location.EndsWith('\\') || location.EndsWith('/') || location.EndsWith('|') || !Path.HasExtension(fileName));
        var image = new FileIconImage { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
        image.SetValue(FileIconImage.EntryProperty, new FileEntry(fileName, location, folder));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(image);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private Favorite? FindDraggedFavorite(IDataObject data) => data.GetData("MTFileBrowser.Favorite")is string id ? App.Settings.Favorites.FirstOrDefault(x => x.Id == id) : null;
    private TreeViewItem TreeNode(string name, string location, HashSet<string>? listedDrives = null, string? iconLocation = null, bool canBrowse = true)
    {
        var node = new TreeViewItem
        {
            Header = IconLabel(name, iconLocation ?? location, true),
            Tag = location
        };
        System.Windows.Automation.AutomationProperties.SetName(node, name);
        bool nativeNetwork = ShellRouting.IsNativeNetworkLocation(location);
        if (canBrowse && !nativeNetwork)
        {
            node.Items.Add(new TreeViewItem { Header = "正在读取…" });
        }
        bool loaded = false;
        node.Expanded += async (_, e) =>
        {
            if (e.OriginalSource != node || loaded || nativeNetwork || !canBrowse)
            {
                return;
            }

            loaded = true;
            try
            {
                var items = await ShellAccess.Read(location, App.Settings.ShowHidden, App.Lifetime.Token, new System.Windows.Interop.WindowInteropHelper(this).Handle);
                node.Items.Clear();
                foreach (var item in items.Where(x => x.IsFolder && (listedDrives == null || !listedDrives.Contains(Locations.Normalize(x.Location)))))
                {
                    bool network = item.Kind == "网络位置";
                    node.Items.Add(TreeNode(item.Name, item.BrowseTarget ?? item.Location, iconLocation: item.Location, canBrowse: !network || item.BrowseTarget != null));
                }
            }
            catch (Exception ex)
            {
                node.Items.Clear();
                node.Items.Add(new TreeViewItem { Header = "不可用：" + ex.Message });
                loaded = false;
            }
        };
        node.Selected += (_, e) =>
        {
            if (e.OriginalSource == node)
            {
                if (canBrowse)
                {
                    OpenLocation(location);
                    if (nativeNetwork)
                    {
                        node.IsSelected = false;
                    }
                }
                else
                {
                    SetStatus("无法读取网络快捷方式的目标：" + name);
                }
                e.Handled = true;
            }
        };
        return node;
    }

    private void AddFavorite()
    {
        var entry = Current?.Selected.FirstOrDefault();
        string location = entry?.Location ?? CurrentLocation;
        string? name = Dialogs.Input(this, "添加收藏", "收藏名称", Locations.Title(location));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        string? group = ChooseFavoriteGroup("收藏分组");
        if (string.IsNullOrWhiteSpace(group))
        {
            return;
        }

        App.Settings.Favorites.Add(new Favorite { Name = name, Location = location, Group = group, IsFolder = entry?.IsFolder ?? true });
        App.RefreshFavorites();
    }

    private string? ChooseFavoriteGroup(string title, string? current = null)
    {
        var groups = App.Settings.Favorites.Select(favorite => favorite.Group).Where(group => !string.IsNullOrWhiteSpace(group)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? chosen = Dialogs.Input(this, title, "选择已有分组，或在输入框填写新分组名称。", current ?? groups.FirstOrDefault() ?? "常用", groups)?.Trim();
        return groups.FirstOrDefault(group => string.Equals(group, chosen, StringComparison.OrdinalIgnoreCase)) ?? chosen;
    }

    internal void ImportFavorites()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "收藏文件 (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var items = SettingsStore.ImportFavorites(File.ReadAllText(dialog.FileName, System.Text.Encoding.UTF8));
            App.Settings.Favorites.AddRange(items.Where(x => !App.Settings.Favorites.Any(y => y.Group == x.Group && Locations.Same(y.Location, x.Location))));
            App.RefreshFavorites();
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, ex);
        }
    }

    internal void ExportFavorites()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "收藏文件 (*.json)|*.json",
            FileName = "MTFileBrowser-收藏.json"
        };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, SettingsStore.ExportFavorites(App.Settings.Favorites), new System.Text.UTF8Encoding(false));
        }
    }
}
