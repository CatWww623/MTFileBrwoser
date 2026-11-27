using System.Diagnostics;

namespace MTFileBrowser.App;
internal static class AddressCommand
{
    internal static (string? Path, ProcessStartInfo? Command) Resolve(string input, string currentDirectory)
    {
        string text = input.Trim();
        string target = Environment.ExpandEnvironmentVariables(text.Trim('"'));
        if (target.Length == 0 || Locations.IsShell(target) || Locations.IsZip(target) || Locations.IsNetwork(target) || ShellRouting.IsNativeNetworkLocation(target) || target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(currentDirectory) || Locations.IsLinuxShare(currentDirectory))
        {
            return (target, null);
        }

        string? candidate = FullPath(target, currentDirectory);
        bool predefinedShell = target.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) || target.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase);
        if (candidate != null && (Directory.Exists(candidate) || !predefinedShell && File.Exists(candidate)))
        {
            return (candidate, null);
        }

        int quotedEnd = text.StartsWith('"') ? text.IndexOf('"', 1) : -1;
        if (text.StartsWith('"') && quotedEnd < 0)
        {
            return (candidate ?? target, null);
        }

        int end = quotedEnd >= 0 ? quotedEnd + 1 : text.AsSpan().IndexOfAny(' ', '\t');
        string token = Environment.ExpandEnvironmentVariables((end < 0 ? text : text[..end]).Trim('"'));
        string arguments = end < 0 ? "" : text[end..].TrimStart();
        string? executable = FindExecutable(token, currentDirectory);
        if (executable == null)
        {
            return (candidate ?? target, null);
        }

        return (null, new ProcessStartInfo(executable) { Arguments = arguments, WorkingDirectory = currentDirectory, UseShellExecute = false });
    }

    private static string? FullPath(string path, string directory)
    {
        try
        {
            return Path.GetFullPath(path, directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? FindExecutable(string token, string directory)
    {
        if (token.Length == 0 || token.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        string extension = Path.GetExtension(token);
        if (extension.Length > 0 && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Path.GetFileName(token) != token)
        {
            string? qualified = FullPath(extension.Length == 0 ? token + ".exe" : token, directory);
            return File.Exists(qualified) ? qualified : null;
        }

        string file = extension.Length == 0 ? token + ".exe" : token;
        if (file.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }
        if (file.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }

        var search = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (string folder in search.Prepend(directory))
        {
            string root = folder.Trim('"');
            if (Path.IsPathFullyQualified(root))
            {
                string path = Path.Combine(root, file);
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }
        return null;
    }
}
