namespace MTFileBrowser.App;
internal sealed partial class MainWindow
{
    private CancellationTokenSource previewCancellation = new();
    private bool previewQueued;
    private void QueueSelectionPreview()
    {
        if (previewQueued)
        {
            return;
        }
        previewQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            previewQueued = false;
            PreviewSelection();
        });
    }

    private void TogglePreview()
    {
        App.Settings.PreviewVisible = !App.Settings.PreviewVisible;
        UpdatePreviewVisibility();
        App.Save();
        PreviewSelection();
    }

    private void UpdatePreviewVisibility()
    {
        previewFrame.Visibility = App.Settings.PreviewVisible ? Visibility.Visible : Visibility.Collapsed;
        workArea.ColumnDefinitions[4].Width = App.Settings.PreviewVisible ? new GridLength(300) : new GridLength(0);
    }

    private async void PreviewSelection()
    {
        previewCancellation.Cancel();
        previewCancellation = new CancellationTokenSource();
        var token = previewCancellation.Token;
        if (!App.Settings.PreviewVisible)
        {
            return;
        }

        if (Current?.List.SelectedItem is not FileEntry entry)
        {
            preview.Content = new TextBlock
            {
                Text = "预览\n\n选择一个文件查看内容\n按空格打开独立预览窗口",
                Opacity = .55,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 20, 10, 0)
            };
            return;
        }

        try
        {
            preview.Content = new TextBlock
            {
                Text = "正在预览…",
                Opacity = .6
            };
            var content = await PreviewService.Create(entry, token);
            if (!token.IsCancellationRequested)
            {
                preview.Content = content;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                preview.Content = new TextBlock
                {
                    Text = "无法预览：" + ex.Message,
                    TextWrapping = TextWrapping.Wrap
                };
            }
        }
    }

    private void PreviewPopup()
    {
        if (Current?.List.SelectedItem is not FileEntry entry)
        {
            return;
        }

        ShowPreview(entry);
    }

    internal Window ShowPreview(FileEntry entry)
    {
        var window = new Window
        {
            Title = "预览 — " + entry.Name,
            Owner = this,
            Width = 800,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        bool closed = false;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Space)
            {
                window.Close();
                e.Handled = true;
            }
        };
        window.Content = new TextBlock
        {
            Text = "正在读取…",
            Margin = new Thickness(25)
        };
        var loading = Load();
        window.Closed += async (_, _) =>
        {
            closed = true;
            try
            {
                cancellation.Cancel();
                await loading;
            }
            finally
            {
                cancellation.Dispose();
            }
        };
        window.Show();
        return window;

        async Task Load()
        {
            try
            {
                var content = await PreviewService.Create(entry, token);
                if (!closed)
                {
                    window.Content = content;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!closed)
                {
                    window.Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(25) };
                }
            }
        }
    }
}
