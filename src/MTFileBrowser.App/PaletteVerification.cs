using System.Reflection;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace MTFileBrowser.App;
internal static class PaletteVerification
{
    internal static async Task Run(BrowserApplication app, MainWindow main, List<string> results)
    {
        void Check(bool condition, string text)
        {
            if (!condition)
            {
                throw new InvalidOperationException(text);
            }

            results.Add(text + "：通过");
        }

        Check(Themes.All.Length == 24 && Themes.Categories.SequenceEqual(new[] { "精品尝鲜", "水墨国风", "神桃美学", "缤纷时刻", "幻彩机核", "深夜工作室" }), "完整迁移六类二十四套预设模板");
        var originalTheme = app.Settings.Theme;
        var originalLegacy = app.Settings.CustomColor;
        var originalPalettes = app.Settings.CustomPalettes.ToDictionary(pair => pair.Key, pair => pair.Value.Copy());
        string favorites = SettingsStore.ExportFavorites(app.Settings.Favorites);
        var tabs = main.AllTabs.Select(tab => tab.Item).ToArray();
        var grids = main.AllTabs.Select(tab => tab.List).ToArray();
        app.Settings.Theme = "自选颜色";
        app.Settings.CustomColor = "Red";
        main.ApplyAppearance(false);
        var legacyWindow = new PaletteWindow(main, false);
        legacyWindow.OpenCustom("水墨国风", false);
        Check(legacyWindow.CommitPending(false) && app.Settings.CustomPalettes["水墨国风"].Colors[0] == "#FF0000", "旧版命名颜色兼容并转为标准自选配色");
        legacyWindow.Close();
        foreach (var preset in Themes.All)
        {
            main.SetTheme(preset.Name);
            Check(app.Store.Load().Theme == preset.Name && main.Background is LinearGradientBrush, "模板即时切换与保存 " + preset.Name);
        }

        var palette = new PaletteWindow(main, false);
        try
        {
            var cards = (Dictionary<string, Button>)Field(palette, "themeCards");
            Check(cards.Count == 30, "二十四张预设卡片与六张分类自选卡片完整");
            palette.OpenCustom("缤纷时刻", false);
            palette.SetColorCount(3);
            palette.SetColorPoint(0, "#C6F6D5");
            palette.SetColorPoint(1, "#B8DDFF");
            palette.SetColorPoint(2, "#FBCFE8");
            var gradient = Themes.BackgroundBrush(Themes.Current(app.Settings));
            Check(gradient.GradientStops.Count == 3 && gradient.GradientStops[1].Offset == .5 && gradient.GradientStops[1].Color == Color.FromRgb(184, 221, 255), "三色渐变分别使用起点中点终点");
            Check(app.Store.Load().Theme != Themes.CustomName("缤纷时刻"), "即时预览与合并保存分开处理");
            Check(palette.CommitPending(false) && app.Store.Load().CustomPalettes["缤纷时刻"].Colors.SequenceEqual(new[] { "#C6F6D5", "#B8DDFF", "#FBCFE8" }), "自定义渐变自动持久化");
            string savedThree = JsonSerializer.Serialize(app.Settings.CustomPalettes["缤纷时刻"]);
            palette.OpenCustom("水墨国风", false);
            palette.SetColorCount(1);
            palette.SetColorPoint(0, "#668D86");
            Check(palette.CommitPending(false) && app.Store.Load().CustomPalettes["水墨国风"].ColorCount == 1 && JsonSerializer.Serialize(app.Settings.CustomPalettes["缤纷时刻"]) == savedThree, "单主色自动协调且各分类配色独立保存");
            string savedTheme = app.Settings.Theme;
            string savedPalettes = JsonSerializer.Serialize(app.Settings.CustomPalettes);
            palette.OpenCustom("幻彩机核", false);
            palette.SetColorCount(2);
            palette.SetColorPoint(0, "#AABBCC");
            palette.SetColorPoint(1, "#CCBBAA");
            using (var blocker = new FileStream(app.Store.FilePath + ".tmp", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Check(!palette.CommitPending(false) && app.Settings.Theme == savedTheme && JsonSerializer.Serialize(app.Settings.CustomPalettes) == savedPalettes, "保存失败回退主题颜色与预览");
            }

            // 不启动屏幕捕获；只验证内置取色控件的真实输入事件。
            var picker = new ColorPickerPanel();
            int changes = 0;
            picker.ColorChanged += _ => changes++;
            picker.SetColor(Colors.Purple);
            picker.SetColor(Colors.Teal, true);
            var hex = (TextBox)Field(picker, "hex");
            hex.Text = "#GGGGGG";
            Check(changes == 1 && picker.SelectedColor == Colors.Teal, "非法颜色输入不覆盖有效颜色");
            hex.Text = "#A1B2C3";
            Check(changes == 2 && PaletteColors.Hex(picker.SelectedColor) == "#A1B2C3", "十六进制输入同步色谱明暗与颜色分量");
            var components = (TextBox[])Field(picker, "components");
            components[0].Text = "12";
            components[1].Text = "34";
            components[2].Text = "56";
            Check(picker.SelectedColor == Color.FromRgb(12, 34, 56), "颜色分量输入更新取色面板");
            Check(PaletteColors.FromHsv(0, 1, 1) == Colors.Red && PaletteColors.FromHsv(120, 1, 1) == Colors.Lime && PaletteColors.FromHsv(240, 1, 1) == Colors.Blue, "色相饱和度明度转换基准正确");
            foreach (var category in Themes.Categories)
            {
                foreach (var colors in new[]
                {
                    new[]
                    {
                        "#000000",
                        "#FFFFFF",
                        "#FF00FF"
                    },
                    new[]
                    {
                        "#FFFF00",
                        "#0000FF",
                        "#00FF00"
                    },
                    new[]
                    {
                        "#C6F6D5",
                        "#B8DDFF",
                        "#FBCFE8"
                    }
                }

                )
                {
                    var theme = Themes.CustomTheme(category, new CustomPalette { ColorCount = 3, Colors = [..colors] });
                    var stops = Themes.BackgroundBrush(theme).GradientStops;
                    for (int step = 0; step <= 32; step++)
                    {
                        double progress = step / 32d;
                        var color = progress < .5 ? PaletteColors.Mix(stops[0].Color, stops[1].Color, progress * 2) : PaletteColors.Mix(stops[1].Color, stops[2].Color, (progress - .5) * 2);
                        if (PaletteColors.Contrast(theme.Text, color) < 4.5 || PaletteColors.Contrast(theme.Text, theme.Surface) < 4.5 || PaletteColors.Contrast(theme.AccentText, theme.Accent) < 4.5)
                        {
                            throw new InvalidOperationException(category + " 配色对比度不足");
                        }
                    }
                }
            }

            Check(true, "全部分类极端颜色渐变的文字和按钮保持可读");
            Check(tabs.SequenceEqual(main.AllTabs.Select(tab => tab.Item)) && grids.SequenceEqual(main.AllTabs.Select(tab => tab.List)) && favorites == SettingsStore.ExportFavorites(app.Settings.Favorites), "连续配色预览保持标签列表和收藏不变");
            palette.OpenCustom("神桃美学", false);
            palette.SetColorCount(2);
            palette.SetColorPoint(0, "#B8DDFF");
            palette.SetColorPoint(1, "#F9D3F5");
            bool saved = false;
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                await Task.Delay(50);
                var stored = app.Store.Load();
                saved = stored.Theme == Themes.CustomName("神桃美学") && stored.CustomPalettes.TryGetValue("神桃美学", out var savedCustom) && savedCustom.ColorCount == 2;
            }
            while (!saved && deadline.Elapsed < TimeSpan.FromSeconds(4));

            Check(saved, "合并保存定时器自动写入双色渐变");
            Render((FrameworkElement)((Window)palette).Content, 1080, 880, Path.Combine(app.Store.Root, "palette-templates.png"));
            Render((FrameworkElement)Field(palette, "editorFrame"), 380, 530, Path.Combine(app.Store.Root, "palette-custom.png"));
            Check(main.Icon != null && Branding.Logo is BitmapSource logo && logo.PixelWidth == 512, "炫彩图标资源在窗口和品牌区正确载入");
            using var trayIcon = Branding.CreateTrayIcon();
            Check(trayIcon.Width == 32 && trayIcon.Height == 32, "托盘载入独立多尺寸图标");
        }
        finally
        {
            palette.Close();
            app.Settings.Theme = originalTheme;
            app.Settings.CustomColor = originalLegacy;
            app.Settings.CustomPalettes = originalPalettes;
            main.ApplyAppearance(false);
            app.Save();
        }
    }

    private static object Field(object instance, string name) => instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(instance) ?? throw new InvalidOperationException("找不到验证控件 " + name);
    private static void Render(FrameworkElement content, int width, int height, string path)
    {
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
