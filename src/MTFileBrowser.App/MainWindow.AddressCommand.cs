using System.Diagnostics;

namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    internal async Task OpenAddress(BrowserTab tab, string input)
    {
        string location = tab.Location;
        var navigation = tab.Loading;
        try
        {
            var target = await Task.Run(() => AddressCommand.Resolve(input, location));
            if (tab != Current || !ReferenceEquals(navigation, tab.Loading) || !Locations.Same(location, tab.Location))
            {
                return;
            }

            if (target.Command is { } command)
            {
                await Task.Run(() => Process.Start(command)?.Dispose());
                return;
            }

            if (target.Path is { Length: > 0 } path)
            {
                if (!Locations.IsNetwork(path) && !Locations.IsShell(path) && !Locations.IsZip(path) && await Task.Run(() => File.Exists(path)))
                {
                    if (tab == Current && ReferenceEquals(navigation, tab.Loading))
                    {
                        OpenLocation(path);
                    }
                    return;
                }
                await Navigate(tab, path);
            }
        }
        catch (Exception ex)
        {
            if (tab == Current && ReferenceEquals(navigation, tab.Loading))
            {
                ReportNavigationError(input, ex, false);
            }
        }
    }
}
