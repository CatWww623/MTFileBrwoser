using System.Windows.Markup;

namespace MTFileBrowser.App;
internal sealed record Palette(string Name, string Background, string Surface, string Raised, string Text, string Muted, string Accent);
internal static class Appearance
{
    internal static readonly Theme[] Palettes = Themes.All;
    internal static void Install(Application app, string name, string custom, Dictionary<string, CustomPalette>? palettes = null)
    {
        app.Resources["ApplicationIcon"] = Branding.WindowIcon;
        if (name == "自选颜色" && !PaletteColors.TryHex(custom, out _))
        {
            try
            {
                custom = PaletteColors.Hex((Color)ColorConverter.ConvertFromString(custom));
            }
            catch
            {
                custom = "#6688DD";
            }
        }

        var theme = Themes.Find(name, custom, palettes ?? (app as BrowserApplication)?.Settings.CustomPalettes);
        app.Resources["Bg"] = Themes.BackgroundBrush(theme);
        app.Resources["Surface"] = new SolidColorBrush(theme.Surface);
        app.Resources["Raised"] = new SolidColorBrush(PaletteColors.Mix(theme.Surface, theme.Accent, .12));
        app.Resources["Text"] = new SolidColorBrush(theme.Text);
        app.Resources["Muted"] = new SolidColorBrush(PaletteColors.Mix(theme.Text, theme.Surface, .30));
        app.Resources["Accent"] = new SolidColorBrush(theme.Accent);
        var toolbar = theme.Middle ?? PaletteColors.Mix(theme.Background, theme.Secondary, .5);
        var focus = PaletteColors.EnsureContrast(theme.Accent, toolbar, 3.5);
        var hover = PaletteColors.EnsureContrast(PaletteColors.Mix(toolbar, focus, .60), toolbar, 1.8);
        app.Resources["BrowserHover"] = new SolidColorBrush(hover);
        app.Resources["BrowserHoverText"] = new SolidColorBrush(PaletteColors.ReadableOn(hover));
        app.Resources["BrowserFocus"] = new SolidColorBrush(focus);
        app.Resources["BrowserFocusText"] = new SolidColorBrush(PaletteColors.ReadableOn(focus));
        app.Resources["SelectedTabText"] = new SolidColorBrush(PaletteColors.EnsureContrast(theme.Accent, Colors.White, 4.5));
        app.Resources["TextColor"] = app.Resources["Text"];
        app.Resources["AccentColor"] = app.Resources["Accent"];
        app.Resources["AccentTextColor"] = new SolidColorBrush(theme.AccentText);
        app.Resources["WindowBackground"] = app.Resources["Bg"];
        app.Resources["SurfaceColor"] = app.Resources["Surface"];
        app.Resources["InputSurface"] = new SolidColorBrush(theme.Surface);
        app.Resources["PopupSurface"] = new SolidColorBrush(theme.Surface);
        app.Resources["HoverColor"] = new SolidColorBrush(PaletteColors.Mix(theme.Background, theme.Accent, .18));
        app.Resources["ScrollThumb"] = new SolidColorBrush(PaletteColors.Mix(theme.Background, theme.Text, .40));
        app.Resources["OutlineColor"] = new SolidColorBrush(theme.Accent)
        {
            Opacity = .35
        };
        foreach (Window window in app.Windows)
        {
            Native.ApplyWindowTheme(window);
        }

        if (app.Resources.Contains("StylesInstalled"))
        {
            return;
        }

        var styles = (ResourceDictionary)XamlReader.Parse("""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <Style TargetType="Window"><Setter Property="Background" Value="{DynamicResource Bg}"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Icon" Value="{DynamicResource ApplicationIcon}"/><Setter Property="FontFamily" Value="Microsoft YaHei UI"/><Setter Property="FontSize" Value="13"/></Style>
 <Style TargetType="Button"><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Background" Value="Transparent"/><Setter Property="Padding" Value="12,8"/><Setter Property="Margin" Value="2"/><Setter Property="Cursor" Value="Hand"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="b" CornerRadius="7" Padding="{TemplateBinding Padding}" Background="{TemplateBinding Background}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="{DynamicResource Raised}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="TextBox"><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="CaretBrush" Value="{DynamicResource Accent}"/><Setter Property="BorderBrush" Value="{DynamicResource Raised}"/><Setter Property="Padding" Value="9,7"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="SelectionBrush" Value="{DynamicResource Accent}"/></Style>
 <Style TargetType="ComboBox"><Setter Property="Padding" Value="8,6"/><Setter Property="Margin" Value="3"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox"><Grid><ToggleButton Focusable="False" IsChecked="{Binding IsDropDownOpen,Mode=TwoWay,RelativeSource={RelativeSource TemplatedParent}}"><ToggleButton.Template><ControlTemplate TargetType="ToggleButton"><Border CornerRadius="6" Background="{DynamicResource Surface}" BorderBrush="{DynamicResource Raised}" BorderThickness="1"><TextBlock Text="⌄" Foreground="{DynamicResource Muted}" HorizontalAlignment="Right" Margin="0,0,8,0" VerticalAlignment="Center"/></Border></ControlTemplate></ToggleButton.Template></ToggleButton><ContentPresenter IsHitTestVisible="False" Margin="10,7,25,7" Content="{TemplateBinding SelectionBoxItem}" VerticalAlignment="Center"/><Popup x:Name="PART_Popup" IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False"><Border MinWidth="{Binding ActualWidth,RelativeSource={RelativeSource TemplatedParent}}" MaxHeight="400" Background="{DynamicResource Surface}" BorderBrush="{DynamicResource Raised}" BorderThickness="1" CornerRadius="8" Padding="5"><ScrollViewer><ItemsPresenter/></ScrollViewer></Border></Popup></Grid></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="ComboBoxItem"><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Padding" Value="10,8"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem"><Border x:Name="row" Padding="{TemplateBinding Padding}" CornerRadius="5" Background="Transparent"><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="row" Property="Background" Value="{DynamicResource Raised}"/></Trigger><Trigger Property="IsSelected" Value="True"><Setter Property="Foreground" Value="{DynamicResource Accent}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="ScrollBar"><Setter Property="Width" Value="10"/><Setter Property="Background" Value="Transparent"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar"><Track x:Name="PART_Track" Orientation="{TemplateBinding Orientation}" IsDirectionReversed="True"><Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0"/></Track.DecreaseRepeatButton><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="{DynamicResource Raised}" CornerRadius="4" Margin="2"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0"/></Track.IncreaseRepeatButton></Track></ControlTemplate></Setter.Value></Setter><Style.Triggers><Trigger Property="Orientation" Value="Horizontal"><Setter Property="Width" Value="Auto"/><Setter Property="Height" Value="10"/></Trigger></Style.Triggers></Style>
 <Style TargetType="CheckBox"><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Margin" Value="4,8"/></Style>
 <Style TargetType="ContextMenu"><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="BorderBrush" Value="{DynamicResource Raised}"/></Style>
 <Style TargetType="MenuItem"><Setter Property="Padding" Value="12,6"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="MenuItem"><Border x:Name="row" CornerRadius="5" Padding="{TemplateBinding Padding}" Background="Transparent"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><ContentPresenter ContentSource="Header"/><TextBlock Grid.Column="1" Text="{TemplateBinding InputGestureText}" Margin="22,0,0,0" Opacity="0.6"/></Grid></Border><ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="row" Property="Background" Value="{DynamicResource Raised}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="DataGrid"><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="BorderThickness" Value="0"/><Setter Property="RowBackground" Value="Transparent"/><Setter Property="AlternatingRowBackground" Value="Transparent"/><Setter Property="HorizontalGridLinesBrush" Value="Transparent"/><Setter Property="VerticalGridLinesBrush" Value="Transparent"/><Setter Property="RowHeight" Value="36"/><Setter Property="ColumnHeaderHeight" Value="38"/></Style>
 <Style TargetType="DataGridColumnHeader">
  <Style.Resources>
   <Style x:Key="ColumnGripper" TargetType="Thumb">
    <Setter Property="Width" Value="8"/><Setter Property="Cursor" Value="SizeWE"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Thumb"><Border Background="Transparent"/></ControlTemplate></Setter.Value></Setter>
   </Style>
  </Style.Resources>
  <Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Muted}"/>
  <Setter Property="BorderBrush" Value="{DynamicResource Raised}"/><Setter Property="BorderThickness" Value="0,0,0,1"/><Setter Property="Padding" Value="10,0"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="DataGridColumnHeader">
   <Grid>
    <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" Padding="{TemplateBinding Padding}">
     <StackPanel Orientation="Horizontal" VerticalAlignment="Center" ClipToBounds="True">
      <ContentPresenter/>
      <TextBlock x:Name="SortArrow" Margin="6,0,0,0" Foreground="{DynamicResource Text}" FontWeight="SemiBold" Visibility="Collapsed"/>
     </StackPanel>
    </Border>
    <Thumb x:Name="PART_LeftHeaderGripper" HorizontalAlignment="Left" Style="{StaticResource ColumnGripper}"/>
    <Thumb x:Name="PART_RightHeaderGripper" HorizontalAlignment="Right" Style="{StaticResource ColumnGripper}"/>
   </Grid>
   <ControlTemplate.Triggers>
    <Trigger Property="SortDirection" Value="Ascending"><Setter TargetName="SortArrow" Property="Text" Value="↑"/><Setter TargetName="SortArrow" Property="Visibility" Value="Visible"/></Trigger>
    <Trigger Property="SortDirection" Value="Descending"><Setter TargetName="SortArrow" Property="Text" Value="↓"/><Setter TargetName="SortArrow" Property="Visibility" Value="Visible"/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="DataGridCell"><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="8,0"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="DataGridCell"><Border Padding="{TemplateBinding Padding}" Background="{TemplateBinding Background}"><ContentPresenter VerticalAlignment="Center"/></Border></ControlTemplate></Setter.Value></Setter><Style.Triggers><Trigger Property="IsSelected" Value="True"><Setter Property="Background" Value="{DynamicResource Raised}"/><Setter Property="Foreground" Value="{DynamicResource Text}"/></Trigger></Style.Triggers></Style>
 <Style TargetType="TreeView"><Setter Property="Background" Value="Transparent"/><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="BorderThickness" Value="0"/></Style>
 <Style TargetType="TreeViewItem"><Setter Property="Foreground" Value="{DynamicResource Text}"/><Setter Property="Padding" Value="4,6"/></Style>
 <Style TargetType="TabControl"><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="BorderThickness" Value="0"/></Style>
 <Style TargetType="TabItem">
  <Setter Property="Foreground" Value="{DynamicResource Muted}"/><Setter Property="Padding" Value="8,5"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TabItem">
   <Border x:Name="b" Background="Transparent" CornerRadius="9,9,0,0" Padding="{TemplateBinding Padding}" Margin="1,3,1,0"><ContentPresenter ContentSource="Header"/></Border>
   <ControlTemplate.Triggers>
    <MultiTrigger>
     <MultiTrigger.Conditions><Condition Property="IsMouseOver" Value="True"/><Condition Property="IsSelected" Value="False"/></MultiTrigger.Conditions>
     <Setter TargetName="b" Property="Background" Value="{DynamicResource Raised}"/>
    </MultiTrigger>
    <Trigger Property="IsSelected" Value="True"><Setter TargetName="b" Property="Background" Value="White"/><Setter Property="Foreground" Value="{DynamicResource SelectedTabText}"/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
</ResourceDictionary>
""");
        app.Resources.MergedDictionaries.Add(styles);
        Themes.Install(app);
        app.Resources["StylesInstalled"] = true;
    }

    internal static void Brush(FrameworkElement element, DependencyProperty property, string resource) => element.SetResourceReference(property, resource);
    internal static void Window(Window window)
    {
        window.SetResourceReference(System.Windows.Window.IconProperty, "ApplicationIcon");
        Brush(window, Control.BackgroundProperty, "Bg");
        Brush(window, Control.ForegroundProperty, "Text");
        window.FontFamily = new FontFamily("Microsoft YaHei UI");
        window.FontSize = 13;
        window.SourceInitialized += (_, _) => Native.ApplyWindowTheme(window);
    }

    internal static Button Button(string label, Action action, string? tip = null)
    {
        var button = new Button
        {
            Content = label,
            ToolTip = tip ?? label
        };
        button.Click += (_, _) => action();
        return button;
    }
}
