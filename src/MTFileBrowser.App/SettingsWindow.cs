using System.Windows.Interop;

namespace MTFileBrowser.App;
internal sealed class SettingsWindow : Window
{
    private readonly MainWindow browser;
    internal SettingsWindow(MainWindow owner, string takeoverRegistryBase = TakeoverService.DefaultRegistryBase)
    {
        browser = owner;
        Appearance.Window(this);
        Owner = owner;
        Title = "设置与个性化";
        Width = 650;
        Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var content = new StackPanel
        {
            Margin = new Thickness(26)
        };
        content.Children.Add(new TextBlock { Text = "让文件管理更顺手", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 20) });
        Heading(content, "超级调色盘");
        content.Children.Add(new TextBlock { Text = "24 套模板 · 六大分类 · 单主色 / 双色 / 三色渐变 · 即时预览与自动保存", TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(4, 2, 4, 10) });
        content.Children.Add(Appearance.Button("打开超级调色盘", () => new PaletteWindow(owner).ShowDialog()));
        Heading(content, "浏览与会话");
        Check(content, "启动时恢复上次的标签", owner.App.Settings.RestoreSession, value => owner.App.Settings.RestoreSession = value);
        Check(content, "鼠标悬停时自动切换标签", owner.App.Settings.TabHoverSwitch, value => owner.App.Settings.TabHoverSwitch = value);
        AddTabHoverDelay(content);
        Check(content, "显示隐藏和系统文件", owner.App.Settings.ShowHidden, value =>
        {
            owner.App.Settings.ShowHidden = value;
            owner.Refresh();
        });
        Check(content, "关闭最后一个窗口时保留托盘运行", owner.App.Settings.CloseToTray, value => owner.App.Settings.CloseToTray = value);
        var favorites = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        favorites.Children.Add(Appearance.Button("导入收藏", owner.ImportFavorites));
        favorites.Children.Add(Appearance.Button("导出收藏", owner.ExportFavorites));
        content.Children.Add(favorites);
        Heading(content, "全盘搜索快捷键");
        content.Children.Add(new TextBlock { Text = "当前：" + HotkeyName(owner.App.Settings), Margin = new Thickness(4, 4, 4, 8) });
        var hotkey = new TextBox
        {
            IsReadOnly = true,
            Text = "点此后按下新的组合键（含 Ctrl 或 Alt）"
        };
        content.Children.Add(hotkey);
        hotkey.PreviewKeyDown += (_, e) =>
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                return;
            }

            if (!modifiers.HasFlag(ModifierKeys.Control) && !modifiers.HasFlag(ModifierKeys.Alt))
            {
                hotkey.Text = "组合键需要包含 Ctrl 或 Alt";
                e.Handled = true;
                return;
            }

            owner.App.Settings.GlobalSearchModifiers = (uint)modifiers;
            owner.App.Settings.GlobalSearchKey = KeyInterop.VirtualKeyFromKey(key);
            owner.RegisterSearchHotkey();
            owner.App.Save();
            hotkey.Text = HotkeyName(owner.App.Settings);
            e.Handled = true;
        };
        bool production = takeoverRegistryBase == TakeoverService.DefaultRegistryBase;
        Heading(content, "系统文件夹接管");
        var takeoverStatus = new TextBlock
        {
            Name = "TakeoverStatus",
            Margin = new Thickness(4, 4, 4, 8)
        };
        content.Children.Add(takeoverStatus);
        content.Children.Add(new TextBlock { Text = "启用前请关闭 360 文件夹的接管并退出。其他软件的“打开”和“另存为”窗口不受影响。", TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(4, 2, 4, 8) });
        content.Children.Add(new TextBlock { Text = "目录打开直接交给 MTFileBrowser，退出后也可自动启动。遇到新开的原生资源管理器窗口时，才尝试移开并接收；交接失败会恢复原窗口。启用期间请勿移动程序和数据目录。", TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(4, 2, 4, 8) });
        var takeoverActions = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        var enableTakeover = new Button { Content = production ? "为所有用户启用" : "启用接管", ToolTip = "启用接管" };
        enableTakeover.Click += (_, _) => EnableTakeover();
        takeoverActions.Children.Add(enableTakeover);
        takeoverActions.Children.Add(Appearance.Button("恢复系统默认", RestoreTakeover));
        content.Children.Add(takeoverActions);
        UpdateTakeoverState();
        Activated += (_, _) => UpdateTakeoverState();

        void UpdateTakeoverState()
        {
            if (production && (MachineRegistration.Enabled || MachineRegistration.Pending))
            {
                takeoverStatus.Text = MachineRegistration.Enabled ? "状态：全机接管已启用" : "状态：全机接管需恢复或重试";
                enableTakeover.IsEnabled = MachineRegistration.Enabled && !MachineRegistration.VerbsInstalled;
                if (enableTakeover.IsEnabled)
                {
                    takeoverStatus.Text = "状态：全机接管已启用，可升级目录打开入口";
                }
                return;
            }
            bool enabled = owner.App.Settings.TakeoverEnabled;
            bool residual = !enabled && TakeoverService.HasOwnedAssociations(owner.App, takeoverRegistryBase);
            takeoverStatus.Text = enabled ? owner.App.Settings.TakeoverRegistrationVersion >= 1 ? "状态：已启用（直接打开，移窗兜底）" : "状态：旧接管待升级" : residual ? "状态：恢复未完成（仍有系统打开入口）" : "状态：未启用";
            enableTakeover.IsEnabled = (!enabled || production) && !residual;
            if (enabled && production)
            {
                takeoverStatus.Text = "状态：当前用户已接管，可迁移为所有用户启用";
            }
        }

        void EnableTakeover()
        {
            string explanation = "启用后，系统目录打开入口直接启动 MTFileBrowser；运行期间保留原生窗口交接兜底。请先关闭 360 文件夹的接管，启用期间请勿移动本程序及数据目录。";
            if (production)
            {
                explanation = "将程序和现有 data 迁移到全机目录，所有用户共享配置、标签和索引。迁移时会保存并重启 MTF。";
            }
            if (!production && owner.App.Settings.TakeoverEnabled || !Dialogs.Confirm(this, "启用系统文件夹接管", explanation, "启用接管"))
            {
                return;
            }

            try
            {
                if (production)
                {
                    bool legacy = !MachineDeployment.Same(owner.App.Store.Root, MachineRegistration.Data) && owner.App.Settings.TakeoverEnabled;
                    if (legacy)
                    {
                        TakeoverService.Restore(owner.App, takeoverRegistryBase);
                    }
                    MachineDeployment.Start(Environment.ProcessPath!, false, "--machine-coordinate", Environment.ProcessId.ToString(), owner.App.Store.Root, legacy ? "1" : "0").Dispose();
                    owner.App.Quit();
                    return;
                }
                TakeoverService.Enable(owner.App, takeoverRegistryBase);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, ex);
            }
            finally
            {
                UpdateTakeoverState();
            }
        }

        void RestoreTakeover()
        {
            try
            {
                if (production && (MachineRegistration.Pending || MachineRegistration.Enabled))
                {
                    using var helper = MachineDeployment.Start(MachineRegistration.Exe, true, "--machine-restore");
                    helper.WaitForExit();
                    if (helper.ExitCode != 0 || MachineRegistration.Enabled)
                    {
                        throw new IOException("全机入口恢复校验未完成");
                    }
                    owner.App.Settings.TakeoverEnabled = false;
                    owner.App.Settings.TakeoverRegistrationVersion = 0;
                    owner.App.Save();
                    owner.App.UpdateTakeoverMonitor();
                }
                else
                {
                    TakeoverService.Restore(owner.App, takeoverRegistryBase);
                }
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, ex);
            }
            finally
            {
                UpdateTakeoverState();
            }
        }

        Heading(content, "程序数据");
        string version = typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3);
        content.Children.Add(new TextBlock { Text = $"当前运行版本  {version}", Margin = new Thickness(4) });
        content.Children.Add(new TextBlock { Text = owner.App.Store.Root, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        content.Children.Add(Appearance.Button("打开数据目录", () => owner.OpenLocation(owner.App.Store.Root)));
        content.Children.Add(Appearance.Button("退出程序", owner.App.Quit));
        Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private void Check(StackPanel panel, string label, bool value, Action<bool> change)
    {
        var control = new CheckBox
        {
            Content = label,
            IsChecked = value
        };
        control.Click += (_, _) =>
        {
            change(control.IsChecked == true);
            browser.App.Save();
        };
        panel.Children.Add(control);
    }

    private void AddTabHoverDelay(StackPanel panel)
    {
        const double controlHeight = 34;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        row.Children.Add(new TextBlock { Text = "悬停延时（毫秒）", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) });
        var input = new TextBox
        {
            Name = "TabHoverDelay",
            Width = 80,
            Height = controlHeight,
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 0),
            Text = browser.App.Settings.TabHoverDelay.ToString(),
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(input, "悬停延时（毫秒）");
        row.Children.Add(input);
        var feedback = new TextBlock { Text = $"{AppSettings.MinTabHoverDelay}–{AppSettings.MaxTabHoverDelay} 毫秒", Opacity = .75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        void Apply()
        {
            if (!int.TryParse(input.Text, out int delay) || delay < AppSettings.MinTabHoverDelay || delay > AppSettings.MaxTabHoverDelay)
            {
                feedback.Text = $"请输入 {AppSettings.MinTabHoverDelay}–{AppSettings.MaxTabHoverDelay} 的整数";
                return;
            }

            browser.App.Settings.TabHoverDelay = delay;
            browser.App.Save();
            input.Text = delay.ToString();
            feedback.Text = "已保存";
        }

        var apply = Appearance.Button("应用延时", Apply);
        apply.Height = controlHeight;
        apply.Margin = new Thickness(0);
        apply.Padding = new Thickness(12, 4, 12, 4);
        apply.VerticalAlignment = VerticalAlignment.Center;
        apply.VerticalContentAlignment = VerticalAlignment.Center;
        apply.HorizontalContentAlignment = HorizontalAlignment.Center;
        row.Children.Add(apply);
        row.Children.Add(feedback);
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Apply();
                e.Handled = true;
            }
        };
        panel.Children.Add(row);
    }

    private static void Heading(StackPanel panel, string text) => panel.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 18, 4, 10) });
    private static string HotkeyName(AppSettings settings) => ((ModifierKeys)settings.GlobalSearchModifiers) + " + " + KeyInterop.KeyFromVirtualKey(settings.GlobalSearchKey);
}
