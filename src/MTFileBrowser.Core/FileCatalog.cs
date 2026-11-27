using System.IO.Compression;
using SharpCompress.Archives;

namespace MTFileBrowser.Core;
public static class FileCatalog
{
    public static List<FileEntry> ReadDirectory(string path, bool hidden, CancellationToken token)
    {
        var result = new List<FileEntry>();
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = hidden ? 0 : FileAttributes.Hidden | FileAttributes.System }))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                bool folder = (item.Attributes & FileAttributes.Directory) != 0;
                result.Add(new FileEntry(item.Name, item.FullName, folder, item is FileInfo f ? f.Length : 0, item.LastWriteTime, folder ? "文件夹" : item.Extension.Length > 0 ? item.Extension[1..].ToUpperInvariant() + " 文件" : "文件"));
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }

        return result.OrderByDescending(x => x.IsFolder).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<FileEntry> ReadZip(string location, CancellationToken token)
    {
        var parts = location[4..].Split('|', 2);
        var prefix = parts.Length == 2 ? parts[1] : "";
        using var zip = ArchiveFactory.OpenArchive(parts[0]);
        var result = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string key = (entry.Key ?? "").Replace('\\', '/');
            if (!key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = key[prefix.Length..];
            if (relative.Length == 0)
            {
                continue;
            }

            var slash = relative.IndexOf('/');
            bool folder = slash >= 0 || entry.IsDirectory;
            var name = slash >= 0 ? relative[..slash] : relative;
            if (name.Length == 0)
            {
                continue;
            }

            result.TryAdd(name, new FileEntry(name, "zip:" + parts[0] + "|" + prefix + name + (folder ? "/" : ""), folder, folder ? 0 : entry.Size, entry.LastModifiedTime ?? default, folder ? "压缩目录" : "压缩文件", true));
        }

        return result.Values.OrderByDescending(x => x.IsFolder).ThenBy(x => x.Name).ToList();
    }

    public static IEnumerable<FileEntry> Scan(string root, bool hidden, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = pending.Pop();
            List<FileEntry> items;
            try
            {
                items = ReadDirectory(current, hidden, token);
            }
            catch (Exception ex)when (current != root && (ex is IOException or UnauthorizedAccessException))
            {
                continue;
            }

            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                yield return item;
                if (item.IsFolder)
                {
                    try
                    {
                        if ((File.GetAttributes(item.Location) & FileAttributes.ReparsePoint) == 0)
                        {
                            pending.Push(item.Location);
                        }
                    }
                    catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }

    public static string ExtractForOpen(string location, string outputDirectory, CancellationToken token)
    {
        var parts = location[4..].Split('|', 2);
        using var archive = ArchiveFactory.OpenArchive(parts[0]);
        var entry = archive.Entries.FirstOrDefault(x => (x.Key ?? "").Replace('\\', '/') == parts[1]) ?? throw new IOException("压缩项目已不存在");
        const long maximum = 512 * 1024 * 1024;
        if (entry.Size > maximum)
        {
            throw new IOException("此项目超过 512 MB，请先解压后打开");
        }

        Directory.CreateDirectory(outputDirectory);
        string name = Path.GetFileName(parts[1].Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IOException("压缩文件名无效");
        }

        string output = Path.Combine(outputDirectory, name);
        using var input = entry.OpenEntryStream();
        using var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            total += read;
            if (total > maximum)
            {
                throw new IOException("解压内容超过 512 MB 限制");
            }

            destination.Write(buffer, 0, read);
        }

        return output;
    }
}
