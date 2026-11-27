namespace MTFileBrowser.App;
internal static class Dialogs
{
    internal static void Notice(Window owner, string title, string text) => MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Information);
    internal static string? Input(Window owner, string title, string prompt, string value = "", string[]? choices = null, Func<string, string?>? validate = null, Action<StackPanel, TextBox>? configure = null)
    {
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var content = new StackPanel
        {
            Margin = new Thickness(22)
        };
        content.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap });
        var input = new TextBox
        {
            Text = value
        };
        ComboBox? picker = null;
        if (choices is { Length: > 0 })
        {
            picker = new ComboBox { ItemsSource = choices, SelectedItem = value, Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(picker, "已有分组");
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is string choice)
                {
                    input.Text = choice;
                }
            };
            content.Children.Add(picker);
        }

        configure?.Invoke(content, input);
        content.Children.Add(input);
        var validation = new TextBlock { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        if (validate != null)
        {
            Appearance.Brush(validation, TextBlock.ForegroundProperty, "Text");
            content.Children.Add(validation);
            input.TextChanged += (_, _) => validation.Visibility = Visibility.Collapsed;
        }

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = Appearance.Button("确定", () =>
        {
            if (validate?.Invoke(input.Text) is string error)
            {
                validation.Text = error;
                validation.Visibility = Visibility.Visible;
                input.Focus();
                return;
            }

            window.DialogResult = true;
        });
        ok.IsDefault = true;
        var cancel = Appearance.Button("取消", () => window.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(ok);
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        window.Content = content;
        window.Loaded += (_, _) =>
        {
            if (picker == null)
            {
                input.Focus();
                input.SelectAll();
            }
            else
            {
                picker.Focus();
            }
        };
        return window.ShowDialog() == true ? input.Text : null;
    }

    internal static (string Name, bool IsFolder)? NewEntry(Window owner)
    {
        const string folderName = "新建文件夹";
        const string fileName = "新建文件";
        bool isFolder = true;
        string? name = Input(owner, "新建", "选择要新建的类型，然后输入名称。", folderName, validate: name =>
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "请输入名称。";
            }
            return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' ') ? "名称含有无效字符，或以空格、句点结尾。" : null;
        }, configure: (content, input) =>
        {
            var type = new ComboBox { ItemsSource = new[] { "文件夹", "文件" }, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(type, "新建类型");
            type.SelectionChanged += (_, _) =>
            {
                bool usesDefaultName = input.Text == (isFolder ? folderName : fileName);
                isFolder = type.SelectedIndex == 0;
                if (usesDefaultName)
                {
                    input.Text = isFolder ? folderName : fileName;
                    input.SelectAll();
                }
            };
            content.Children.Add(type);
        });
        return name == null ? null : (name, isFolder);
    }

    internal static void Error(Window owner, Exception error) => MessageBox.Show(owner, error.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
    internal static bool ConfirmRemoval(Window owner, string title, string text) => Confirm(owner, title, text, "确认删除");

    internal static bool Confirm(Window owner, string title, string text, string confirmLabel)
    {
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        Appearance.Window(window);
        var content = new StackPanel { Margin = new Thickness(22) };
        content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(Appearance.Button(confirmLabel, () => window.DialogResult = true));
        var cancel = Appearance.Button("取消", () => window.DialogResult = false);
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        window.Content = content;
        window.Loaded += (_, _) => cancel.Focus();
        return window.ShowDialog() == true;
    }
}
