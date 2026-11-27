namespace MTFileBrowser.Core;
public static class Locations
{
    public const string Computer = "shell:MyComputerFolder";
    public const string RecycleBin = "shell:RecycleBinFolder";
    public const string Network = "shell:NetworkPlacesFolder";
    public const string Linux = "shell:::{B2B4A4D1-2754-4140-A2EB-9A76D9D7CDC6}";
    public static bool IsNetwork(string path) => path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith("\\\\", StringComparison.Ordinal) && !path.StartsWith("\\\\?\\", StringComparison.Ordinal) && !path.StartsWith("\\\\.\\", StringComparison.Ordinal);
    public static bool IsLinuxShare(string path) => path.StartsWith("\\\\wsl.localhost\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith("\\\\wsl$\\", StringComparison.OrdinalIgnoreCase);
    public static bool IsServerRoot(string path) => IsNetwork(path) && NetworkParts(path).Length == 1;
    public static string[] NetworkParts(string path) => (path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase) ? path[8..] : path.TrimStart('\\')).Split('\\', StringSplitOptions.RemoveEmptyEntries);
    public static string NetworkResource(string path)
    {
        var parts = NetworkParts(path);
        if (!IsNetwork(path) || parts.Length == 0)
        {
            throw new ArgumentException("请输入网络服务器或共享路径");
        }

        return "\\\\" + parts[0] + "\\" + (parts.Length > 1 ? parts[1] : "IPC$");
    }

    public static bool IsShell(string path) => path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("::{", StringComparison.Ordinal);
    public static bool IsKnownBrowserShellLocation(string path) => Normalize(path) is Computer or RecycleBin or Network or Linux;
    public static bool IsZip(string path) => path.StartsWith("zip:", StringComparison.OrdinalIgnoreCase);
    public static bool IsArchiveFile(string path) => new[]
    {
        ".zip",
        ".7z",
        ".rar",
        ".tar",
        ".gz",
        ".bz2",
        ".xz"
    }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static string Normalize(string location)
    {
        location = Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(location))
        {
            return Computer;
        }

        if (location.Equals("\\\\wsl.localhost", StringComparison.OrdinalIgnoreCase) || location.Equals("\\\\wsl.localhost\\", StringComparison.OrdinalIgnoreCase) || location.Equals("\\\\wsl$", StringComparison.OrdinalIgnoreCase) || location.Equals("\\\\wsl$\\", StringComparison.OrdinalIgnoreCase) || location.Equals("::{B2B4A4D1-2754-4140-A2EB-9A76D9D7CDC6}", StringComparison.OrdinalIgnoreCase))
        {
            return Linux;
        }

        if (IsServerRoot(location))
        {
            return "\\\\" + NetworkParts(location)[0];
        }

        if (IsZip(location))
        {
            return location;
        }

        if (IsShell(location))
        {
            location = location.TrimEnd('\\', '/');
            string identity = (location.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? location[6..] : location).ToUpperInvariant();
            return identity switch
            {
                "MYCOMPUTERFOLDER" or "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" => Computer,
                "RECYCLEBINFOLDER" or "::{645FF040-5081-101B-9F08-00AA002F954E}" => RecycleBin,
                "NETWORKPLACESFOLDER" or "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" or "::{208D2C60-3AEA-1069-A2D7-08002B30309D}" => Network,
                "::{B2B4A4D1-2754-4140-A2EB-9A76D9D7CDC6}" => Linux,
                _ => location
            };
        }

        var path = Path.GetFullPath(location);
        var root = Path.GetPathRoot(path);
        return string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ? path : path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    public static bool IsWithin(string path, string directory)
    {
        path = Normalize(path);
        directory = Normalize(directory);
        return string.Equals(path, directory, StringComparison.OrdinalIgnoreCase) || path.StartsWith(directory.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string Title(string location)
    {
        if (Same(location, Computer))
        {
            return "此电脑";
        }

        if (Same(location, RecycleBin))
        {
            return "回收站";
        }

        if (Same(location, Network))
        {
            return "网络";
        }

        if (Same(location, Linux))
        {
            return "Linux";
        }

        if (IsZip(location))
        {
            return Path.GetFileName(location[4..].Split('|')[0]) + " · 压缩包";
        }

        if (IsShell(location))
        {
            return "系统位置";
        }

        return Path.GetFileName(location.TrimEnd('\\', '/'))is { Length: > 0 } title ? title : location;
    }

    public static string? Parent(string location)
    {
        location = Normalize(location);
        if (IsNetwork(location))
        {
            var parts = NetworkParts(location);
            if (parts.Length == 1)
            {
                return Network;
            }

            if (parts.Length == 2)
            {
                return IsLinuxShare(location) ? Linux : "\\\\" + parts[0];
            }
        }

        if (IsZip(location))
        {
            var parts = location[4..].Split('|', 2);
            if (parts.Length == 2 && parts[1].Length > 0)
            {
                var prefix = parts[1].TrimEnd('/');
                var slash = prefix.LastIndexOf('/');
                return "zip:" + parts[0] + "|" + (slash < 0 ? "" : prefix[..(slash + 1)]);
            }

            return Path.GetDirectoryName(parts[0]);
        }

        if (IsShell(location))
        {
            return Same(location, Computer) ? null : Computer;
        }

        return Directory.GetParent(location)?.FullName ?? Computer;
    }

    public static IReadOnlyList<LocationPart> Breadcrumbs(string location)
    {
        location = Normalize(location);
        if (IsShell(location) || IsZip(location))
        {
            return[new LocationPart(Title(location), location)];
        }

        var result = new List<LocationPart>();
        if (IsNetwork(location))
        {
            var parts = NetworkParts(location);
            if (IsLinuxShare(location))
            {
                result.Add(new LocationPart("Linux", Linux));
            }
            else
            {
                result.Add(new LocationPart("网络", Network));
            }

            string path = "\\\\" + parts[0];
            if (!IsLinuxShare(location))
            {
                result.Add(new LocationPart(parts[0], path));
            }

            for (int index = 1; index < parts.Length; index++)
            {
                path += "\\" + parts[index];
                result.Add(new LocationPart(parts[index], path));
            }
        }
        else
        {
            string root = Path.GetPathRoot(location) ?? "";
            string path = root;
            result.Add(new LocationPart(root, root));
            foreach (var segment in location[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, segment);
                result.Add(new LocationPart(segment, path));
            }
        }

        return result;
    }
}

public sealed record LocationPart(string Label, string Location);
public sealed class NavigationHistory
{
    private readonly List<string> items = [];
    private int position = -1;
    public bool CanBack => position > 0;
    public bool CanForward => position + 1 < items.Count;

    public void Visit(string path)
    {
        if (position >= 0 && Locations.Same(items[position], path))
        {
            return;
        }

        if (position + 1 < items.Count)
        {
            items.RemoveRange(position + 1, items.Count - position - 1);
        }

        items.Add(path);
        position = items.Count - 1;
    }

    public string? Back() => CanBack ? items[--position] : null;
    public string? Forward() => CanForward ? items[++position] : null;
}
