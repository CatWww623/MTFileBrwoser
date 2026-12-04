using System.Text;

namespace MTFileBrowser.Core;
public sealed record IndexedName(string Path, bool IsFolder);
public sealed class SearchIndex
{
    private readonly object gate = new();
    private readonly Dictionary<string, List<IndexedName>> sources = new(StringComparer.OrdinalIgnoreCase);
    public int Count
    {
        get
        {
            lock (gate)
            {
                return sources.Values.Sum(x => x.Count);
            }
        }
    }

    public string[] Sources
    {
        get
        {
            lock (gate)
            {
                return sources.Keys.ToArray();
            }
        }
    }

    public void Replace(string source, IEnumerable<IndexedName> entries)
    {
        var snapshot = entries.DistinctBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
        lock (gate)
        {
            sources[Locations.Normalize(source)] = snapshot;
        }
    }

    public bool Covers(string scope)
    {
        lock (gate)
        {
            return sources.Any(x => x.Value.Count > 0 && Locations.IsWithin(scope, x.Key));
        }
    }

    public List<FileEntry> Query(string text, string? scope, int limit, CancellationToken token)
    {
        List<IndexedName>[] snapshot;
        lock (gate)
        {
            snapshot = sources.Values.ToArray();
        }

        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? normalizedScope = scope == null ? null : Locations.Normalize(scope);
        string? prefix = normalizedScope?.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var found = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in snapshot)
        {
            foreach (var entry in source)
            {
                token.ThrowIfCancellationRequested();
                if (normalizedScope != null && !entry.Path.StartsWith(prefix!, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileName(entry.Path.TrimEnd('\\'));
                if (!terms.All(term => name.Contains(term, StringComparison.OrdinalIgnoreCase)) || found.ContainsKey(entry.Path))
                {
                    continue;
                }

                long? size = entry.IsFolder ? null : ReadFileSize(entry.Path);
                found.Add(entry.Path, new FileEntry(name, entry.Path, entry.IsFolder, size ?? 0, Kind: entry.IsFolder ? "文件夹 · 索引" : "文件 · 索引")
                {
                    SizeKnown = size.HasValue
                });
                if (found.Count >= limit)
                {
                    return found.Values.ToList();
                }
            }
        }

        return found.Values.ToList();
    }

    private static long? ReadFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public void SaveSource(string source, string file)
    {
        List<IndexedName> snapshot;
        lock (gate)
        {
            snapshot = sources[Locations.Normalize(source)];
        }

        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new BinaryWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write("MTINDEX1");
            writer.Write(Locations.Normalize(source));
            writer.Write(snapshot.Count);
            foreach (var entry in snapshot)
            {
                writer.Write(entry.Path);
                writer.Write(entry.IsFolder);
            }
        }

        PublishSnapshot(temporary, file);
    }

    internal static void PublishSnapshot(string temporary, string file)
    {
        for (int retry = 0; ; retry++)
        {
            try
            {
                File.Move(temporary, file, true);
                return;
            }
            catch (Exception ex)when (retry < 40 && (ex is IOException or UnauthorizedAccessException) && (ex.HResult & 0xffff) is 5 or 32 or 33)
            {
                // Windows 可能拒绝替换正在被读取的目标，保留完整临时文件等待句柄释放。
                Thread.Sleep(250);
            }
        }
    }

    public void LoadSource(string file)
    {
        var (source, items) = ReadSource(file);
        Replace(source, items);
    }

    private static (string Source, List<IndexedName> Items) ReadSource(string file)
    {
        using var reader = new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), Encoding.UTF8);
        if (reader.ReadString() != "MTINDEX1")
        {
            throw new InvalidDataException("索引格式不受支持");
        }

        var source = reader.ReadString();
        var count = reader.ReadInt32();
        if (count < 0 || count > 30_000_000)
        {
            throw new InvalidDataException("索引条目数量无效");
        }

        var items = new List<IndexedName>(count);
        for (int i = 0; i < count; i++)
        {
            items.Add(new IndexedName(reader.ReadString(), reader.ReadBoolean()));
        }

        if (reader.BaseStream.Position != reader.BaseStream.Length)
        {
            throw new InvalidDataException("索引尾部数据无效");
        }

        return (source, items);
    }
}
