using System.Diagnostics;
using System.Text;

namespace MTFileBrowser.App;
internal static class LinuxAccess
{
    internal static async Task<bool> IsRunning(string location, CancellationToken token)
    {
        var parts = Locations.NetworkParts(location);
        if (!Locations.IsLinuxShare(location) || parts.Length < 2)
        {
            return true;
        }

        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.Unicode,
            StandardErrorEncoding = Encoding.Unicode
        };
        start.ArgumentList.Add("--list");
        start.ArgumentList.Add("--running");
        start.ArgumentList.Add("--quiet");
        using var process = Process.Start(start) ?? throw new IOException("无法读取Linux发行版状态");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
            string text = await output;
            string detail = await error;
            if (process.ExitCode != 0)
            {
                throw new IOException("无法读取Linux发行版状态：" + detail.Trim());
            }

            return text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(name => name.Trim('\0', '\ufeff', ' ', '*').Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            throw;
        }
    }
}
