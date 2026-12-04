using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;

namespace MTFileBrowser.App;
internal sealed class IndexWindow : Window
{
    private readonly MainWindow browser;
    private readonly TextBox information = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 200
    };
    private readonly CancellationTokenSource cancellation = new();
    private readonly Dictionary<string, (Button Start, CheckBox Auto)> volumeButtons = new(StringComparer.OrdinalIgnoreCase);
    private bool refreshingVolumes;
    private string folderMessage = "";
    private readonly DispatcherTimer timer = new()
    {
        Interval = TimeSpan.FromSeconds(2)
    };
    internal IndexWindow(MainWindow owner)
    {
        browser = owner;
        Appearance.Window(this);
        Owner = owner;
        Title = "独立搜索索引";
        Width = 680;
        Height = 570;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel
        {
            Margin = new Thickness(22)
        };
        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "建立一次，搜索时直接查询", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        top.Children.Add(new TextBlock { Text = "磁盘快速索引由辅助进程申请管理员权限，读取主文件表和更新日志。目录扫描不需要提权，适用于网络目录及其他文件系统。索引仅包含名称和路径；当前索引为最近一次更新的快照。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        foreach (string volume in VolumeIndexStatus.AvailableVolumes())
        {
            var button = Appearance.Button("建立 / 增量更新 " + volume + " 索引（管理员）", () => StartVolume(volume));
            var auto = new CheckBox { Content = "启动时恢复监视", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
            Appearance.Brush(auto, ForegroundProperty, "Text");
            auto.Checked += (_, _) => ChangeAuto(volume, true);
            auto.Unchecked += (_, _) => ChangeAuto(volume, false);
            var row = new DockPanel();
            DockPanel.SetDock(auto, Dock.Right);
            row.Children.Add(auto);
            row.Children.Add(button);
            volumeButtons.Add(volume, (button, auto));
            top.Children.Add(row);
        }

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        actions.Children.Add(Appearance.Button("添加文件夹索引", AddFolder));
        actions.Children.Add(Appearance.Button("更新已添加文件夹", UpdateFolders));
        actions.Children.Add(Appearance.Button("重新载入索引", async () =>
        {
            await browser.App.LoadIndexes(force: true);
            UpdateInfo();
        }));
        actions.Children.Add(Appearance.Button("取消扫描", () => cancellation.Cancel()));
        top.Children.Add(actions);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(information);
        Content = root;
        timer.Tick += (_, _) => UpdateInfo();
        timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            cancellation.Cancel();
        };
        UpdateInfo();
    }

    private void StartVolume(string volume)
    {
        _ = browser.App.StartVolumeIndex(volume);
        UpdateInfo();
    }

    private void ChangeAuto(string volume, bool enabled)
    {
        if (!refreshingVolumes)
        {
            browser.App.SetVolumeAutoEnabled(volume, enabled);
        }
    }

    private async void AddFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择要索引的文件夹"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!browser.App.Settings.IndexedFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
        {
            browser.App.Settings.IndexedFolders.Add(dialog.FolderName);
            browser.App.Save();
        }

        await ScanFolder(dialog.FolderName);
    }

    private async void UpdateFolders()
    {
        foreach (var folder in browser.App.Settings.IndexedFolders.ToArray())
        {
            if (cancellation.IsCancellationRequested)
            {
                break;
            }

            await ScanFolder(folder);
        }
    }

    private async Task ScanFolder(string folder)
    {
        try
        {
            folderMessage = "正在扫描：" + folder;
            UpdateInfo();
            var entries = await Task.Run(() => FileCatalog.Scan(folder, browser.App.Settings.ShowHidden, cancellation.Token).Select(x => new IndexedName(x.Location, x.IsFolder)).ToList(), cancellation.Token);
            browser.App.Index.Replace(folder, entries);
            string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16];
            await Task.Run(() =>
            {
                string directory = Path.Combine(browser.App.Store.Root, "indexes");
                Directory.CreateDirectory(directory);
                browser.App.Index.SaveSource(folder, Path.Combine(directory, "folder-" + name + ".mtidx"));
            });
            folderMessage = $"文件夹索引完成：{folder} · {entries.Count:N0} 项";
        }
        catch (OperationCanceledException)
        {
            folderMessage = "扫描已取消；关闭并重新打开索引窗口可重新扫描。";
        }
        catch (Exception ex)
        {
            browser.App.Store.Log(ex, "扫描或写入文件夹索引 " + folder);
            folderMessage = $"文件夹索引失败：{folder}。{ex.Message}";
        }
        finally
        {
            UpdateInfo();
        }
    }

    private void UpdateInfo()
    {
        var text = new StringBuilder($"索引总数：{browser.App.Index.Count:N0}\r\n");
        foreach (string message in new[] { browser.App.IndexLoadMessage, browser.App.VolumeWorkerMessage, folderMessage }.Where(value => value.Length > 0))
        {
            text.AppendLine(message);
        }

        text.AppendLine().AppendLine("已载入范围：");
        foreach (var source in browser.App.Index.Sources)
        {
            text.AppendLine(source + (browser.App.Index.Covers(source) ? "" : "（0 项；如磁盘有文件，请重新建立）"));
        }

        var sources = browser.App.Index.Sources.ToHashSet(StringComparer.OrdinalIgnoreCase);
        text.AppendLine().AppendLine("磁盘状态：");
        refreshingVolumes = true;
        foreach (var (volume, controls) in volumeButtons)
        {
            var status = VolumeIndexStatus.Read(browser.App.Store.Root, volume);
            bool active = browser.App.IsVolumeIndexRunning(volume, status);
            bool live = status?.IsLive() == true;
            bool loaded = sources.Contains(volume) && browser.App.Index.Covers(volume);
            controls.Start.IsEnabled = !active;
            controls.Auto.IsChecked = browser.App.IsVolumeAutoEnabled(volume);
            text.Append(volume).Append("  ").Append(loaded ? "快照可搜索" : "暂无可用快照");
            text.AppendLine(live ? status!.Watching ? " · 增量监视运行中" : " · 正在更新索引"
                : active ? " · 正在启动" : " · 当前未监视");
            if (status?.Message is { Length: > 0 } message)
            {
                text.AppendLine("  " + message.Replace(" · 增量监视运行中", "", StringComparison.Ordinal));
            }
        }

        refreshingVolumes = false;
        text.AppendLine("\r\n启动时载入已有快照，并为选中的磁盘申请管理员权限以恢复监视。运行期间约每 5 秒读取一次新增文件变更日志。日志失效时重建。目录扫描索引需要手动更新。");
        string next = text.ToString();
        if (!string.Equals(information.Text, next, StringComparison.Ordinal))
        {
            information.Text = next;
        }
    }
}
