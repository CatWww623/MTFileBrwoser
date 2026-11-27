using System.IO.Compression;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MTFileBrowser.App;
internal static class PreviewService
{
    internal static async Task<FrameworkElement> Create(FileEntry entry, CancellationToken token)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = entry.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        stack.Children.Add(new TextBlock { Text = entry.Location, Opacity = .55, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 0, 0, 16) });
        if (entry.IsFolder || entry.IsVirtual)
        {
            stack.Children.Add(new TextBlock { Text = entry.IsFolder ? "文件夹\n双击打开 · Ctrl+D 收藏" : "此设备或压缩项目可通过系统菜单打开", TextWrapping = TextWrapping.Wrap });
            return new ScrollViewer
            {
                Content = stack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }

        string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
        if (new[]
        {
            ".png",
            ".jpg",
            ".jpeg",
            ".bmp",
            ".gif",
            ".tif",
            ".tiff",
            ".ico"
        }.Contains(extension))
        {
            var bitmap = await Task.Run(() =>
            {
                using var input = File.Open(entry.Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 1200;
                image.StreamSource = input;
                image.EndInit();
                image.Freeze();
                return image;
            }, token);
            stack.Children.Add(new System.Windows.Controls.Image { Source = bitmap, Stretch = Stretch.Uniform });
            stack.Children.Add(new TextBlock { Text = $"{bitmap.PixelWidth} × {bitmap.PixelHeight}  ·  {entry.SizeText}", Margin = new Thickness(0, 12, 0, 0), Opacity = .65 });
        }
        else if (extension is ".webp" or ".heic" or ".heif")
        {
            var file = await StorageFile.GetFileFromPathAsync(entry.Location);
            using var input = await file.OpenReadAsync();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
            double scale = Math.Min(1, 1200d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            uint width = Math.Max(1, (uint)(decoder.PixelWidth * scale));
            uint height = Math.Max(1, (uint)(decoder.PixelHeight * scale));
            using var software = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = width, ScaledHeight = height }, Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);
            token.ThrowIfCancellationRequested();
            var pixels = new byte[software.PixelWidth * software.PixelHeight * 4];
            var buffer = new Windows.Storage.Streams.Buffer((uint)pixels.Length);
            software.CopyToBuffer(buffer);
            using (var reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(pixels);
            }

            var bitmap = BitmapSource.Create(software.PixelWidth, software.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, software.PixelWidth * 4);
            bitmap.Freeze();
            stack.Children.Add(new System.Windows.Controls.Image { Source = bitmap, Stretch = Stretch.Uniform });
        }
        else if (extension == ".pdf")
        {
            var file = await StorageFile.GetFileFromPathAsync(entry.Location);
            var document = await PdfDocument.LoadFromFileAsync(file);
            token.ThrowIfCancellationRequested();
            var picture = new System.Windows.Controls.Image
            {
                Stretch = Stretch.Uniform
            };
            var controls = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            var caption = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8)
            };
            uint pageIndex = 0;
            async Task Render()
            {
                using var page = document.GetPage(pageIndex);
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 1000 });
                token.ThrowIfCancellationRequested();
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream.AsStreamForRead();
                image.EndInit();
                image.Freeze();
                picture.Source = image;
                caption.Text = $"{pageIndex + 1} / {document.PageCount}";
            }

            controls.Children.Add(Appearance.Button("上一页", async () =>
            {
                if (pageIndex > 0)
                {
                    pageIndex--;
                    await Render();
                }
            }));
            controls.Children.Add(caption);
            controls.Children.Add(Appearance.Button("下一页", async () =>
            {
                if (pageIndex + 1 < document.PageCount)
                {
                    pageIndex++;
                    await Render();
                }
            }));
            stack.Children.Add(controls);
            stack.Children.Add(picture);
            await Render();
        }
        else if (new[]
        {
            ".mp3",
            ".wav",
            ".wma",
            ".mp4",
            ".wmv",
            ".avi",
            ".m4a",
            ".mov"
        }.Contains(extension))
        {
            var media = new MediaElement
            {
                Source = new Uri(entry.Location),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                Height = 230,
                Stretch = Stretch.Uniform
            };
            stack.Children.Add(media);
            var controls = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            controls.Children.Add(Appearance.Button("播放", media.Play));
            controls.Children.Add(Appearance.Button("暂停", media.Pause));
            controls.Children.Add(Appearance.Button("停止", media.Stop));
            stack.Children.Add(controls);
            var time = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Margin = new Thickness(5, 12, 5, 8)
            };
            media.MediaOpened += (_, _) =>
            {
                if (media.NaturalDuration.HasTimeSpan)
                {
                    time.Maximum = media.NaturalDuration.TimeSpan.TotalSeconds;
                }
            };
            time.PreviewMouseLeftButtonUp += (_, _) => media.Position = TimeSpan.FromSeconds(time.Value);
            media.MediaFailed += (_, e) => stack.Children.Add(new TextBlock { Text = "系统解码器无法播放：" + e.ErrorException.Message, TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(time);
            media.Unloaded += (_, _) => media.Close();
        }
        else if (Locations.IsArchiveFile(entry.Location))
        {
            var items = await Task.Run(() => FileCatalog.ReadZip("zip:" + entry.Location + "|", token), token);
            stack.Children.Add(Text("压缩包目录\r\n\r\n" + string.Join("\r\n", items.Take(2000).Select(x => (x.IsFolder ? "[目录] " : "") + x.Name + "  " + x.SizeText))));
        }
        else if (new[]
        {
            ".docx",
            ".xlsx",
            ".pptx",
            ".zip"
        }.Contains(extension))
        {
            string text = await Task.Run(() => ReadContainer(entry.Location, extension, token), token);
            stack.Children.Add(Text(text));
        }
        else if (new[]
        {
            ".txt",
            ".md",
            ".cs",
            ".cpp",
            ".c",
            ".h",
            ".hpp",
            ".json",
            ".xml",
            ".yaml",
            ".yml",
            ".ini",
            ".log",
            ".csv",
            ".ps1",
            ".py",
            ".js",
            ".ts",
            ".html",
            ".css",
            ".bat",
            ".cmd",
            ".sql",
            ".gitignore"
        }.Contains(extension) || extension.Length == 0)
        {
            string text = await Task.Run(() => ReadText(entry.Location), token);
            stack.Children.Add(Text(text));
        }
        else
        {
            stack.Children.Add(new TextBlock { Text = "此格式暂无内置预览。可双击打开，或通过系统原生菜单调用已安装软件。\n\n旧版办公文档、加密文件以及部分媒体编码需要对应软件或解码器。", TextWrapping = TextWrapping.Wrap, Opacity = .7 });
        }

        token.ThrowIfCancellationRequested();
        return new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private static TextBox Text(string text) => new()
    {
        Text = text,
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        BorderThickness = new Thickness(0),
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 12,
        AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private static string ReadText(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[Math.Min(stream.Length, 256 * 1024)];
        int length = stream.ReadAtLeast(buffer, buffer.Length, false);
        if (buffer.Take(Math.Min(length, 1024)).Count(x => x == 0) > 10 && !(length > 1 && (buffer[0] == 0xff && buffer[1] == 0xfe || buffer[0] == 0xfe && buffer[1] == 0xff)))
        {
            return "检测为二进制文件，未按文本显示。";
        }

        string text;
        try
        {
            if (length > 1 && buffer[0] == 0xff && buffer[1] == 0xfe)
            {
                text = Encoding.Unicode.GetString(buffer, 2, (length - 2) & ~1);
            }
            else if (length > 1 && buffer[0] == 0xfe && buffer[1] == 0xff)
            {
                text = Encoding.BigEndianUnicode.GetString(buffer, 2, (length - 2) & ~1);
            }
            else
            {
                var decoder = new UTF8Encoding(false, true).GetDecoder();
                var chars = new char[length];
                int decoded = decoder.GetChars(buffer, 0, length, chars, 0, stream.Length <= length);
                text = new string (chars, 0, decoded);
            }
        }
        catch (DecoderFallbackException)
        {
            if (length > 1 && buffer[0] == 0xff && buffer[1] == 0xfe)
            {
                text = Encoding.Unicode.GetString(buffer, 2, length - 2);
            }
            else if (length > 1 && buffer[0] == 0xfe && buffer[1] == 0xff)
            {
                text = Encoding.BigEndianUnicode.GetString(buffer, 2, length - 2);
            }
            else
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                try
                {
                    text = "[只读预览：按 GB2312 解码]\r\n" + Encoding.GetEncoding("GB2312", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(buffer, 0, length);
                }
                catch (DecoderFallbackException)
                {
                    text = "[只读预览：按 GB18030 解码]\r\n" + Encoding.GetEncoding("GB18030").GetString(buffer, 0, length);
                }
            }
        }

        return text.TrimStart('\ufeff') + (stream.Length > length ? "\r\n\r\n[仅显示前 256 KB]" : "");
    }

    private static string ReadContainer(string path, string extension, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(path);
        if (extension == ".zip")
        {
            return "压缩包目录（最多 2000 项）\r\n\r\n" + string.Join("\r\n", zip.Entries.Take(2000).Select(x => x.FullName + "  " + FileEntry.FormatSize(x.Length)));
        }

        var targets = zip.Entries.Where(x => extension switch
        {
            ".docx" => x.FullName == "word/document.xml",
            ".xlsx" => x.FullName == "xl/sharedStrings.xml" || x.FullName.StartsWith("xl/worksheets/sheet") && x.FullName.EndsWith(".xml"),
            _ => x.FullName.StartsWith("ppt/slides/slide") && x.FullName.EndsWith(".xml")}).OrderBy(x => x.FullName == "xl/sharedStrings.xml" ? 0 : 1).Take(30);
        var output = new StringBuilder("内容预览：提取文档文字，保留原文件；不还原复杂排版。\r\n\r\n");
        var shared = new List<string>();
        foreach (var item in targets)
        {
            token.ThrowIfCancellationRequested();
            if (item.Length > 8 * 1024 * 1024)
            {
                output.AppendLine("[部分内容过大，未展开]");
                continue;
            }

            using var input = item.Open();
            using var xml = System.Xml.XmlReader.Create(input, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 });
            var doc = XDocument.Load(xml);
            if (extension == ".xlsx" && item.FullName == "xl/sharedStrings.xml")
            {
                shared.AddRange(doc.Descendants().Where(x => x.Name.LocalName == "si").Select(x => string.Concat(x.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value))));
                continue;
            }

            output.AppendLine(item.FullName);
            if (extension == ".xlsx")
            {
                foreach (var row in doc.Descendants().Where(x => x.Name.LocalName == "row"))
                {
                    var cells = row.Elements().Where(x => x.Name.LocalName == "c").Select(cell =>
                    {
                        string value = string.Concat(cell.Descendants().Where(x => x.Name.LocalName is "v" or "t").Select(x => x.Value));
                        if ((string? )cell.Attribute("t") == "s" && int.TryParse(value, out int index) && index >= 0 && index < shared.Count)
                        {
                            value = shared[index];
                        }

                        return ((string? )cell.Attribute("r") ?? "") + ": " + value;
                    });
                    output.AppendLine(string.Join("    ", cells));
                    if (output.Length > 200_000)
                    {
                        return output.ToString() + "\r\n[内容已截断]";
                    }
                }

                continue;
            }

            foreach (var element in doc.Descendants().Where(x => x.Name.LocalName is "t" or "v"))
            {
                output.AppendLine(element.Value);
                if (output.Length > 200_000)
                {
                    return output.ToString() + "\r\n[内容已截断]";
                }
            }

            output.AppendLine();
        }

        return output.ToString();
    }
}
