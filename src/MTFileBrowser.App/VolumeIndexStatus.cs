using System.Diagnostics;

namespace MTFileBrowser.App;
internal sealed record VolumeIndexStatus(string Message, int Owner, int Worker, string Request)
{
    internal bool Failed => Message.StartsWith("失败：", StringComparison.Ordinal);
    internal bool Watching => Message.EndsWith(" · 增量监视运行中", StringComparison.Ordinal);

    internal bool IsLive()
    {
        if (Failed || Owner != Environment.ProcessId || Worker <= 0)
        {
            return false;
        }

        try
        {
            using var worker = Process.GetProcessById(Worker);
            return worker.ProcessName.Equals("MTFileBrowser", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static VolumeIndexStatus? Read(string root, string volume)
    {
        try
        {
            using var file = new FileStream(Path.Combine(root, "index-" + volume[0] + ".status"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            string message = reader.ReadLine() ?? "";
            string[]? identity = reader.ReadLine()?.Split('|', 3);
            if (identity?.Length == 3 && int.TryParse(identity[0], out int owner) && int.TryParse(identity[1], out int worker))
            {
                return new VolumeIndexStatus(message, owner, worker, identity[2]);
            }

            return new VolumeIndexStatus(message, 0, 0, "");
        }
        catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static IEnumerable<string> AvailableVolumes()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ready;
            try
            {
                ready = drive.IsReady && drive.DriveFormat == "NTFS";
            }
            catch (Exception ex)when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (ready)
            {
                yield return drive.Name;
            }
        }
    }
}
