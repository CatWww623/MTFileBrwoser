using System.Windows.Media.Imaging;

namespace MTFileBrowser.App;
internal static class Branding
{
    private static readonly Uri IconUri = new("pack://application:,,,/Assets/App.ico", UriKind.Absolute);
    internal static readonly ImageSource Logo = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/App.png", UriKind.Absolute));
    internal static readonly ImageSource WindowIcon = BitmapFrame.Create(IconUri);
    internal static System.Drawing.Icon CreateTrayIcon()
    {
        using var resource = Application.GetResourceStream(IconUri)?.Stream ?? throw new IOException("应用图标资源缺失");
        using var original = new System.Drawing.Icon(resource, new System.Drawing.Size(32, 32));
        return (System.Drawing.Icon)original.Clone();
    }
}
