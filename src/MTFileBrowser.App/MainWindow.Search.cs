namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private async Task Search()
    {
        if (Current is not { } tab)
        {
            return;
        }

        var copied = App.PendingTransferSelections.GetValueOrDefault(tab.Location);
        int mode = searchMode.SelectedIndex;
        tab.SearchMode = mode;
        string text = search.Text.Trim();
        if (text.Length == 0 && !tab.IsSearch)
        {
            tab.ApplyFilter("");
            return;
        }

        var previousNavigation = tab.Loading;
        tab.Loading.Cancel();
        tab.Loading = new CancellationTokenSource();
        if (tab.OperationSelection is { } target && target.Navigation == previousNavigation)
        {
            tab.OperationSelection = (tab.Loading, target.Path);
        }
        tab.Navigating = false;
        var token = tab.Loading.Token;
        bool localOnly = mode == 0 || mode == 1 && (Locations.IsShell(tab.Location) || Locations.IsZip(tab.Location));
        if (localOnly || text.Length == 0)
        {
            if (tab.IsSearch)
            {
                if (!await Navigate(tab, tab.Location, false) || Current != tab)
                {
                    return;
                }

                changing = true;
                search.Text = text;
                changing = false;
            }

            tab.ApplyFilter(text);
            UpdateDevicePage(tab);
            string hint = text.Length > 0 && tab.List.Items.Count == 0 ? "；若文件在下级文件夹，请切换为“包含子目录”" : "";
            string scope = localOnly && mode == 1 ? "此位置按当前层筛选" : "仅当前层";
            SetStatus($"{scope}：{tab.List.Items.Count:N0} / {tab.Entries.Count:N0} 项{(mode == 0 ? hint : "")}");
            return;
        }

        tab.IsSearch = true;
        tab.Filter = text;
        StopDirectoryWatch();
        UpdateDevicePage(tab);

        if (mode == 2 && App.Index.Count == 0)
        {
            tab.Display([]);
            SetStatus("尚无可用磁盘或文件夹索引。请打开“搜索索引”建立索引，或切换为“包含子目录”直接扫描。");
            return;
        }

        try
        {
            SetStatus("正在搜索…");
            const int maximum = 5000;
            List<FileEntry> entries;
            if (mode == 2 || App.Index.Covers(tab.Location))
            {
                entries = await Task.Run(() => App.Index.Query(text, mode == 2 ? null : tab.Location, maximum, token), token);
                token.ThrowIfCancellationRequested();
                SetStatus($"找到 {entries.Count:N0} 项{(entries.Count == maximum ? "（达到显示上限，请缩小范围）" : "")}  ·  索引共 {App.Index.Count:N0} 项，未索引位置不在结果内");
            }
            else
            {
                SetStatus("此位置尚无索引，正在后台递归扫描；可在“搜索索引”中建立持久索引");
                var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                entries = await Task.Run(() => FileCatalog.Scan(tab.Location, App.Settings.ShowHidden, token).Where(x => terms.All(t => x.Name.Contains(t, StringComparison.OrdinalIgnoreCase))).Take(maximum).ToList(), token);
                token.ThrowIfCancellationRequested();
                SetStatus($"递归扫描找到 {entries.Count:N0} 项{(entries.Count == maximum ? "（达到显示上限）" : "")}；建立索引后可加速后续搜索");
            }

            tab.Filter = "";
            tab.Display(entries);
            tab.Filter = text;
            SelectOperationResult(tab);
            SelectCopiedItems(tab, copied);
            tab.SearchMode = mode;
            if (tab.List.Columns.Count == 4)
            {
                tab.List.Columns.Add(new DataGridTextColumn { Header = "所在路径", Binding = new System.Windows.Data.Binding("Location"), Width = 300 });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                SetStatus("搜索失败：" + ex.Message);
            }
        }
    }

    internal void OnIndexesLoaded()
    {
        if (Current is { IsSearch: true } && search.Text.Trim().Length > 0 && (searchMode.SelectedIndex == 2 || searchMode.SelectedIndex == 1 && App.Index.Covers(CurrentLocation)))
        {
            _ = Search();
        }
    }
}
