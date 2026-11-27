namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    internal void ApplyAppearance(bool rebuild = true)
    {
        // 仅替换共享资源，取色预览不重建文件列表、标签和收藏控件。
        Appearance.Install(App, App.Settings.Theme, App.Settings.CustomColor, App.Settings.CustomPalettes);
    }

    internal void SetTheme(string name)
    {
        string previous = App.Settings.Theme;
        try
        {
            App.Settings.Theme = name;
            ApplyAppearance(false);
            App.Save();
        }
        catch
        {
            App.Settings.Theme = previous;
            ApplyAppearance(false);
            throw;
        }
    }
}
