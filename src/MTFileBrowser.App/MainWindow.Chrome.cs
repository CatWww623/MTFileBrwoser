using System.Windows.Markup;
using System.Windows.Shell;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private void SetupMaximizedWorkArea(FrameworkElement root)
    {
        DispatcherOperation? pending = null;
        void Queue()
        {
            if (WindowState != WindowState.Maximized)
            {
                root.Margin = new Thickness();
                return;
            }

            if (pending?.Status != DispatcherOperationStatus.Pending)
            {
                pending = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FitMaximizedWorkArea(root)));
            }
        }

        StateChanged += (_, _) => Queue();
        LocationChanged += (_, _) => Queue();
        SizeChanged += (_, _) => Queue();
        DpiChanged += (_, _) => Queue();
    }

    private void FitMaximizedWorkArea(FrameworkElement root)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (WindowState != WindowState.Maximized || handle == IntPtr.Zero || !root.IsLoaded)
        {
            return;
        }

        var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(root);
        var first = root.PointToScreen(new Point());
        var last = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
        var existing = root.Margin;
        // 最大化的不可见边框可超出工作区；只给确实超出的内容留出余量。
        var adjusted = new Thickness(
            Math.Max(0, Math.Ceiling(work.Left - first.X + existing.Left * dpi.DpiScaleX) / dpi.DpiScaleX),
            Math.Max(0, Math.Ceiling(work.Top - first.Y + existing.Top * dpi.DpiScaleY) / dpi.DpiScaleY),
            Math.Max(0, Math.Ceiling(last.X - work.Right + existing.Right * dpi.DpiScaleX) / dpi.DpiScaleX),
            Math.Max(0, Math.Ceiling(last.Y - work.Bottom + existing.Bottom * dpi.DpiScaleY) / dpi.DpiScaleY));
        if (adjusted != existing)
        {
            root.Margin = adjusted;
        }
    }

    private void ApplyStartupSize()
    {
        var workArea = SystemParameters.WorkArea.Size;
        if (Native.GetCursorPos(out var cursor))
        {
            // 与 CenterScreen 一样，以鼠标所在屏幕为启动屏幕。
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y));
            var area = screen.WorkingArea;
            if (area.Width > 0 && area.Height > 0)
            {
                double scale = Native.MonitorScale(screen);
                workArea = new Size(Math.Floor(area.Width / scale), Math.Floor(area.Height / scale));
            }
        }

        const double totalMargin = 32;
        double maxWidth = Math.Max(1, workArea.Width - totalMargin);
        double maxHeight = Math.Max(1, workArea.Height - totalMargin);
        MinWidth = Math.Min(900, maxWidth);
        MinHeight = Math.Min(600, maxHeight);
        Width = Math.Clamp(double.IsFinite(App.Settings.Width) && App.Settings.Width > 0 ? App.Settings.Width : 1280, MinWidth, maxWidth);
        Height = Math.Clamp(double.IsFinite(App.Settings.Height) && App.Settings.Height > 0 ? App.Settings.Height : 820, MinHeight, maxHeight);
    }

    internal void CaptureWindowSize()
    {
        // 最大化或最小化时保存还原后的尺寸，避免把整个屏幕的尺寸带到下次启动。
        var bounds = RestoreBounds;
        double width = WindowState == WindowState.Normal ? ActualWidth : bounds.Width;
        double height = WindowState == WindowState.Normal ? ActualHeight : bounds.Height;
        if (double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0)
        {
            App.Settings.Width = width;
            App.Settings.Height = height;
        }
    }

    private void InstallBrowserStyles()
    {
        var styles = (ResourceDictionary)XamlReader.Parse("""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <Style TargetType="Button">
  <Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="9,6"/><Setter Property="Margin" Value="1"/><Setter Property="FontSize" Value="12"/><Setter Property="Cursor" Value="Hand"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="surface" Background="{TemplateBinding Background}" BorderBrush="Transparent" BorderThickness="1" CornerRadius="5" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="surface" Property="Background" Value="{DynamicResource BrowserHover}"/><Setter Property="Foreground" Value="{DynamicResource BrowserHoverText}"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="surface" Property="Background" Value="{DynamicResource BrowserFocus}"/><Setter Property="Foreground" Value="{DynamicResource BrowserFocusText}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key="BrowserTabClose" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
  <Setter Property="Foreground" Value="{Binding Foreground, RelativeSource={RelativeSource AncestorType=TabItem}}"/>
 </Style>
 <Style x:Key="BrowserInput" TargetType="TextBox">
  <Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="CaretBrush" Value="{DynamicResource Accent}"/><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="BorderBrush" Value="{DynamicResource Raised}"/><Setter Property="Margin" Value="0"/><Setter Property="Padding" Value="9,5"/><Setter Property="MinHeight" Value="36"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="VerticalAlignment" Value="Center"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox"><Border x:Name="frame" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="7"><ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="{TemplateBinding VerticalContentAlignment}" Focusable="False"/></Border><ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="frame" Property="BorderBrush" Value="{DynamicResource BrowserFocus}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
</ResourceDictionary>
""");
        Resources.MergedDictionaries.Add(styles);
    }

    private void DragCommandRows(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || Mouse.Captured != null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        for (var element = e.OriginalSource as DependencyObject; element != sender; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is null or System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.ScrollBar)
            {
                return;
            }
        }
        if (!Native.GetCursorPos(out var point))
        {
            return;
        }
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            if (WindowState == WindowState.Maximized)
            {
                SystemCommands.RestoreWindow(this);
            }
            else
            {
                SystemCommands.MaximizeWindow(this);
            }
            return;
        }
        // 交给系统标题栏拖动流程，保留从最大化窗口拖下还原及窗口贴靠。
        var screenPoint = new IntPtr(unchecked((point.Y << 16) | (point.X & 0xffff)));
        Native.SendMessage(new WindowInteropHelper(this).Handle, 0x00a1, new IntPtr(2), screenPoint);
    }

    private FrameworkElement CreateTitleBar()
    {
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(12), GlassFrameThickness = new Thickness(0) });
        var bar = new Grid
        {
            Name = "TitleBar",
            Height = 44,
            Background = Brushes.Transparent
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        bar.Children.Add(new System.Windows.Controls.Image { Source = Branding.Logo, Width = 26, Height = 26, Margin = new Thickness(7, 0, 5, 0), ToolTip = "MTFileBrowser" });
        tabs.Template = (ControlTemplate)XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TabControl">
 <Grid x:Name="TabStrip">
  <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
  <Button x:Name="ScrollTabsLeft" Content="‹" ToolTip="向左滚动标签" AutomationProperties.Name="向左滚动标签" Width="26" Height="28" Padding="0" Margin="0,0,0,1" VerticalAlignment="Bottom" Visibility="Collapsed" FontSize="18"/>
  <ScrollViewer x:Name="HeaderScroll" Grid.Column="1" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Disabled" Focusable="False" CanContentScroll="False">
   <StackPanel Orientation="Horizontal" VerticalAlignment="Bottom">
    <StackPanel IsItemsHost="True" Orientation="Horizontal" KeyboardNavigation.TabNavigation="Once"/>
    <Button x:Name="AddFolderTab" Content="＋" ToolTip="新建标签 Ctrl+T" Width="31" Height="28" Padding="0" Margin="3,0,2,1" VerticalAlignment="Bottom"/>
   </StackPanel>
  </ScrollViewer>
  <Button x:Name="ScrollTabsRight" Grid.Column="2" Content="›" ToolTip="向右滚动标签" AutomationProperties.Name="向右滚动标签" Width="26" Height="28" Padding="0" Margin="0,0,0,1" VerticalAlignment="Bottom" Visibility="Collapsed" FontSize="18"/>
  <Button x:Name="AllTabsButton" Grid.Column="3" Content="全部标签 ▾" ToolTip="按名称或路径查找标签" AutomationProperties.Name="全部标签" Height="28" Padding="6,0" Margin="2,0,2,1" VerticalAlignment="Bottom"/>
  <Popup x:Name="AllTabsPopup" Grid.Column="3" Placement="Bottom" StaysOpen="False" AllowsTransparency="True" VerticalOffset="4">
   <Border Width="420" Padding="10" CornerRadius="10" Background="{DynamicResource Surface}" BorderBrush="{DynamicResource OutlineColor}" BorderThickness="1">
    <StackPanel>
     <TextBox x:Name="TabListSearch" Style="{DynamicResource BrowserInput}" AutomationProperties.Name="查找标签名称或路径" ToolTip="输入标签名称或路径"/>
     <TextBlock x:Name="TabListEmpty" Text="没有匹配的标签" Margin="6,8,6,6" Foreground="{DynamicResource Muted}" Visibility="Collapsed"/>
     <ListBox x:Name="TabList" Margin="0,6,0,0" MaxHeight="360" Background="Transparent" BorderThickness="0" IsTextSearchEnabled="False" ScrollViewer.HorizontalScrollBarVisibility="Disabled" AutomationProperties.Name="打开的标签">
      <ListBox.ItemContainerStyle>
       <Style TargetType="ListBoxItem">
        <Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="Padding" Value="8,5"/><Setter Property="Foreground" Value="{DynamicResource Text}"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem">
         <Border x:Name="row" Background="Transparent" CornerRadius="5" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border>
         <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="row" Property="Background" Value="{DynamicResource Raised}"/></Trigger>
          <Trigger Property="IsSelected" Value="True"><Setter TargetName="row" Property="Background" Value="{DynamicResource BrowserHover}"/><Setter Property="Foreground" Value="{DynamicResource BrowserHoverText}"/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate></Setter.Value></Setter>
       </Style>
      </ListBox.ItemContainerStyle>
      <ListBox.ItemTemplate>
       <DataTemplate>
        <StackPanel ToolTip="{Binding Location}">
         <TextBlock Text="{Binding Label}" TextTrimming="CharacterEllipsis"/>
         <TextBlock Text="{Binding Location}" TextTrimming="CharacterEllipsis" FontSize="11" Opacity=".75"/>
        </StackPanel>
       </DataTemplate>
      </ListBox.ItemTemplate>
     </ListBox>
    </StackPanel>
   </Border>
  </Popup>
 </Grid>
</ControlTemplate>
""");
        tabs.Name = "FolderTabs";
        tabs.Margin = new Thickness(0, 3, 0, 0);
        tabs.Background = Brushes.Transparent;
        WindowChrome.SetIsHitTestVisibleInChrome(tabs, true);
        Grid.SetColumn(tabs, 1);
        bar.Children.Add(tabs);
        tabs.AddHandler(Button.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { Name: "AddFolderTab" })
            {
                OpenLocation(Locations.Computer, newTab: true);
                e.Handled = true;
            }
        }));
        tabs.Loaded += InitializeTabStrip;
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        var actions = new (string Name, string Tip, string Geometry, Action Click)[]
        {
            ("MinimizeWindow", "最小化", "M3,8.5 H13", () => SystemCommands.MinimizeWindow(this)),
            ("MaximizeWindow", "最大化", "M3,3 H13 V13 H3 Z", () =>
            {
                if (WindowState == WindowState.Maximized)
                {
                    SystemCommands.RestoreWindow(this);
                }
                else
                {
                    SystemCommands.MaximizeWindow(this);
                }
            }),
            ("CloseWindow", "关闭", "M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5", () => SystemCommands.CloseWindow(this))
        };
        foreach (var action in actions)
        {
            var button = Appearance.Button(action.Tip, action.Click, action.Tip);
            button.Name = action.Name;
            button.Width = 44;
            button.Height = 38;
            button.Margin = new Thickness(0);
            button.Padding = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            var icon = new System.Windows.Shapes.Path
            {
                Width = 16,
                Height = 16,
                StrokeThickness = 1.3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Data = Geometry.Parse(action.Geometry)
            };
            icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = button });
            button.Content = icon;
            System.Windows.Automation.AutomationProperties.SetName(button, action.Tip);
            if (action.Name == "MaximizeWindow")
            {
                var maximize = icon.Data;
                var restore = Geometry.Parse("M5,5 H13 V13 H5 Z M5,11 H3 V3 H11 V5");
                StateChanged += (_, _) =>
                {
                    bool maximized = WindowState == WindowState.Maximized;
                    icon.Data = maximized ? restore : maximize;
                    string label = maximized ? "还原" : "最大化";
                    button.ToolTip = label;
                    System.Windows.Automation.AutomationProperties.SetName(button, label);
                };
            }

            controls.Children.Add(button);
        }

        WindowChrome.SetIsHitTestVisibleInChrome(controls, true);
        Grid.SetColumn(controls, 2);
        bar.Children.Add(controls);
        bar.MouseLeftButtonDown += (_, e) =>
        {
            var target = e.OriginalSource as DependencyObject;
            while (target != null && target != bar)
            {
                if (target is TabItem or Button)
                {
                    return;
                }

                target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
            }

            if (e.ClickCount == 2)
            {
                if (WindowState == WindowState.Maximized)
                {
                    SystemCommands.RestoreWindow(this);
                }
                else
                {
                    SystemCommands.MaximizeWindow(this);
                }
            }
            else if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }

            e.Handled = true;
        };
        return bar;
    }

    internal void ExitAddressEdit(bool focusList = false)
    {
        address.Visibility = Visibility.Collapsed;
        crumbScroll.Visibility = Visibility.Visible;
        address.Text = CurrentLocation;
        if (focusList)
        {
            Current?.List.Focus();
        }
    }

    private static bool IsInside(DependencyObject? target, DependencyObject parent)
    {
        while (target != null)
        {
            if (target == parent)
            {
                return true;
            }

            target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
        }

        return false;
    }
}
