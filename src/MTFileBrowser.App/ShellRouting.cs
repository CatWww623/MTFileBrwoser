using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace MTFileBrowser.App;
internal static class ShellRouting
{
    private static readonly ConcurrentDictionary<string, byte> deviceFolders = new(StringComparer.OrdinalIgnoreCase);
    internal const string ControlPanelHome = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";
    private static readonly string NativeRequestPrefix = @"Local\MTFileBrowser.NativeOpen." + WindowsIdentity.GetCurrent().User!.Value + ".";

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
        target = NativeTarget(target);
        string request = NativeRequestPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
        using var active = new Mutex(true, request, out bool first);
        // The Shell's next process has a fresh command line, so the guard must exist outside the caller process.
        if (!first)
        {
            return;
        }
        try
        {
            if (Locations.IsShell(target) || IsNativeNetworkLocation(target))
            {
                NativeExplorer.Browse(target);
            }
            else if (Path.GetExtension(target).Equals(".cpl", StringComparison.OrdinalIgnoreCase))
            {
                Start(Path.Combine(Environment.SystemDirectory, "control.exe"), target);
            }
            else
            {
                ShellAccess.OpenFile(target);
            }

        }
        finally
        {
            active.ReleaseMutex();
        }
    }

    internal static string NativeTarget(string target)
    {
        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        string value = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? target[6..] : target;
        if (value.Equals("ControlPanelFolder", StringComparison.OrdinalIgnoreCase) || value.Equals(ControlPanelHome, StringComparison.OrdinalIgnoreCase)
            || target.Equals("control.exe", StringComparison.OrdinalIgnoreCase)
            || target.Equals(Path.Combine(Environment.SystemDirectory, "control.exe"), StringComparison.OrdinalIgnoreCase))
        {
            return ControlPanelHome;
        }
        if (IsNativeNetworkLocation(target))
        {
            if (target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                target = new Uri(target).LocalPath;
            }
            target = Locations.Normalize(target);
            return target.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + target[8..] : target;
        }
        return value.StartsWith("::{", StringComparison.Ordinal) ? value : target;
    }

    internal static bool IsControlPanel(string path) => Locations.IsShell(path)
        && (path.Contains("{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase)
        || path.Contains("{21EC2020-3AEA-1069-A2DD-08002B30309D}", StringComparison.OrdinalIgnoreCase)
        || path.Contains("{7007ACC7-3202-11D1-AAD2-00805FC1270E}", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("shell:ControlPanelFolder", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("shell:Administrative Tools", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("shell:Common Administrative Tools", StringComparison.OrdinalIgnoreCase));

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
