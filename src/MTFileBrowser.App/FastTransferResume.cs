using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MTFileBrowser.App;

internal sealed class FastTransferResume : IDisposable
{
    internal sealed record Stage(string Parent, TransferWindows.Stamp Identity);
    internal sealed record File(string Source, string StageName, TransferWindows.Stamp SourceStamp, TransferWindows.Stamp TargetStamp);
    private sealed record State(Dictionary<string, Stage> Stages, Dictionary<string, File> Files);

    private readonly string path;
    private readonly FileStream lease;
    internal readonly Dictionary<string, Stage> Stages = [];
    internal readonly Dictionary<string, File> Files = new(StringComparer.Ordinal);

    private FastTransferResume(string path, FileStream lease)
    {
        this.path = path;
        this.lease = lease;
        try
        {
            using var input = System.IO.File.OpenRead(path);
            if (JsonSerializer.Deserialize<State>(input) is { Stages: not null, Files: not null } state)
            {
                foreach (var entry in state.Stages)
                {
                    Stages.Add(entry.Key, entry.Value);
                }
                foreach (var entry in state.Files)
                {
                    Files.Add(entry.Key, entry.Value);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }

    internal static FastTransferResume? TryOpen(string[] sources, string destination)
    {
        try
        {
            // Provenance belongs to the current user, outside the potentially shared destination.
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length == 0)
            {
                return null;
            }
            string directory = Directory.CreateDirectory(Path.Combine(local, "MTFileBrowser", "transfer-resume")).FullName;
            var paths = sources.Select(Locations.Normalize).Order(StringComparer.OrdinalIgnoreCase).Prepend(Locations.Normalize(destination));
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', paths).ToUpperInvariant())));
            string path = Path.Combine(directory, key + ".json");
            var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return new FastTransferResume(path, lease);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal void Save()
    {
        string temporary = path + ".tmp";
        try
        {
            using (var output = System.IO.File.Create(temporary))
            {
                JsonSerializer.Serialize(output, new State(Stages, Files));
                output.Flush(flushToDisk: true);
            }
            System.IO.File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            System.IO.File.Delete(temporary);
        }
    }

    internal void Clear() => System.IO.File.Delete(path);

    public void Dispose() => lease.Dispose();
}
