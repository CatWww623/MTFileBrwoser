using System.Collections.Concurrent;
using System.Diagnostics;

namespace MTFileBrowser.App;
internal static class ShellRouting
{
    private static readonly ConcurrentDictionary<string, byte> deviceFolders = new(StringComparer.OrdinalIgnoreCase);
    private static long nativeNetworkLaunchUntil;

    internal static bool NativeNetworkLaunchPending => Interlocked.Read(ref nativeNetworkLaunchUntil) > Environment.TickCount64;

    internal static bool IsNativeNetworkLocation(string location)
    {
        string target = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
        if (Uri.TryCreate(target, UriKind.Absolute, out var file) && file.IsFile && file.IsUnc && target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            target = file.LocalPath;
        }

        if (Locations.IsNetwork(target))
        {
            return !Locations.IsLinuxShare(target) && Locations.Normalize(target) != Locations.Linux;
        }
        return Locations.IsShell(target) && Locations.Normalize(target) == Locations.Network;
    }

    internal static bool IsExplorerHome(string location)
    {
        string identity = location.TrimEnd('\\', '/').ToUpperInvariant();
        if (identity.StartsWith("SHELL:", StringComparison.Ordinal))
        {
            identity = identity[6..];
        }

        return identity is "HOMEFOLDER" or "QUICKACCESS" or "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}" or "::{679F85CB-0220-4080-B29B-5540CC05AAB6}";
    }

    internal static bool UseNative(string location, bool folderView = false)
    {
        string target = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
        if (target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || IsNativeNetworkLocation(target))
        {
            return true;
        }

        if (Locations.IsShell(target))
        {
            if (Locations.IsKnownBrowserShellLocation(target) || IsExplorerHome(target))
            {
                return false;
            }

            if (IsControlPanel(target))
            {
                return true;
            }

            string identity = Locations.Normalize(target);
            return !deviceFolders.ContainsKey(identity) && !IsComputerChild(identity);
        }

        if (folderView || Locations.IsZip(target))
        {
            return false;
        }

        string name = Path.GetFileName(target);
        string extension = Path.GetExtension(name);
        bool executable = extension.Equals(".cpl", StringComparison.OrdinalIgnoreCase) || extension.Equals(".msc", StringComparison.OrdinalIgnoreCase) || name.Equals("control.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("mmc.exe", StringComparison.OrdinalIgnoreCase);
        return executable && !Directory.Exists(target);
    }

    internal static void RecognizeDeviceFolders(IEnumerable<FileEntry> entries)
    {
        foreach (var entry in entries.Where(entry => entry.IsFolder && Locations.IsShell(entry.Location) && !IsControlPanel(entry.Location)))
        {
            deviceFolders.TryAdd(Locations.Normalize(entry.Location), 0);
        }
    }

    internal static void OpenNative(string target)
    {
        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (IsNativeNetworkLocation(target))
        {
            Interlocked.Exchange(ref nativeNetworkLaunchUntil, Environment.TickCount64 + 8000);
            if (target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                target = new Uri(target).LocalPath;
            }
            target = Locations.Normalize(target);
            if (target.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                target = @"\\" + target[8..];
            }

            Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/e," + target);
            return;
        }

        if (!Locations.IsShell(target))
        {
            if (Path.GetExtension(target).Equals(".cpl", StringComparison.OrdinalIgnoreCase))
            {
                Start(Path.Combine(Environment.SystemDirectory, "control.exe"), target);
            }
            else
            {
                ShellAccess.OpenFile(target);
            }

            return;
        }

        string value = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? target[6..] : target;
        if (value.Equals("ControlPanelFolder", StringComparison.OrdinalIgnoreCase) || value.Equals("::{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase))
        {
            Start(Path.Combine(Environment.SystemDirectory, "control.exe"));
            return;
        }

        Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/e," + target);
    }

    private static bool IsControlPanel(string path) => path.Contains("{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase) || path.Contains("{21EC2020-3AEA-1069-A2DD-08002B30309D}", StringComparison.OrdinalIgnoreCase) || path.StartsWith("shell:ControlPanelFolder", StringComparison.OrdinalIgnoreCase) || path.StartsWith("shell:Administrative Tools", StringComparison.OrdinalIgnoreCase) || path.StartsWith("shell:Common Administrative Tools", StringComparison.OrdinalIgnoreCase);

    private static bool IsComputerChild(string identity) => identity.StartsWith("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\", StringComparison.OrdinalIgnoreCase) || identity.StartsWith("shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\", StringComparison.OrdinalIgnoreCase);

    private static void Start(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = true };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        Process.Start(info)?.Dispose();
    }
}
