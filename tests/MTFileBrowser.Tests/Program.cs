using System.IO.Compression;
using MTFileBrowser.Core;

string root = Path.Combine(AppContext.BaseDirectory, "fixtures-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
Directory.CreateDirectory(root);
int passed = 0;
void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new Exception("验证失败：" + name);
    }

    passed++;
    Console.WriteLine("通过：" + name);
}

Check(Locations.Same(root, root + Path.DirectorySeparatorChar), "路径末尾分隔符不创建重复位置");
Check(Locations.IsWithin(Path.Combine(root, "a", "file"), root), "目录范围匹配");
Check(!Locations.IsWithin(root + "-other", root), "目录范围不误匹配同名前缀");
Check(Locations.Parent(Locations.Computer) == null, "此电脑没有上级");
Check(Locations.Parent("zip:" + Path.Combine(root, "a.zip") + "|a/b/") == "zip:" + Path.Combine(root, "a.zip") + "|a/", "压缩包上级路径");
var history = new NavigationHistory();
history.Visit(root);
history.Visit(Path.Combine(root, "a"));
Check(history.Back() == root, "历史后退");
history.Visit(Path.Combine(root, "b"));
Check(!history.CanForward, "历史分支清除前进记录");
var store = new SettingsStore(Path.Combine(root, "profile"));
var settings = new AppSettings
{
    Favorites = [new Favorite
    {
        Name = "中文收藏",
        Location = root,
        Group = "项目"
    }

    ],
    Tabs = [new TabState
    {
        Location = root,
        Pinned = true
    }

    ]
};
store.Save(settings);
var loaded = store.Load();
Check(loaded.Favorites[0].Name == "中文收藏" && loaded.Tabs[0].Pinned, "中文收藏与固定标签持久化");
Check(!File.ReadAllBytes(store.FilePath).Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), "新建配置不包含字节顺序标记");
Check(SettingsStore.ImportFavorites(SettingsStore.ExportFavorites(settings.Favorites))[0].Group == "项目", "收藏导入导出保留分组");
var copiedStore = new SettingsStore(Path.Combine(root, "复制配置"));
var staleSession = copiedStore.Load();
File.Copy(store.FilePath, copiedStore.FilePath);
var externalBytes = File.ReadAllBytes(copiedStore.FilePath);
var copiedSession = copiedStore.Load();
bool refusedStaleSave = false;
try
{
    copiedStore.Save(staleSession);
}
catch (SettingsFileChangedException)
{
    refusedStaleSave = true;
}

Check(refusedStaleSave && File.ReadAllBytes(copiedStore.FilePath).SequenceEqual(externalBytes), "外部复制配置后旧会话保存不覆盖收藏，其他读配置不解除保护");
copiedSession.Theme = "极光青";
copiedStore.Save(copiedSession);
copiedSession.TabHoverDelay = 180;
copiedStore.Save(copiedSession);
var copiedVerified = copiedStore.Load();
Check(copiedVerified.Favorites.Single().Name == "中文收藏" && copiedVerified.Theme == "极光青" && copiedVerified.TabHoverDelay == 180, "重新载入复制的配置后可继续保存，保留收藏和分组");
bool rejected = false;
try
{
    SettingsStore.ImportFavorites("[{\"Name\":\"无路径\"}]");
}
catch (InvalidDataException)
{
    rejected = true;
}

Check(rejected, "拒绝无效收藏导入");
Directory.CreateDirectory(Path.Combine(root, "扫描目录", "子目录"));
File.WriteAllText(Path.Combine(root, "扫描目录", "子目录", "中文样例.txt"), "只读验证");
var scan = FileCatalog.Scan(Path.Combine(root, "扫描目录"), false, CancellationToken.None).ToList();
Check(scan.Count == 2 && scan.Any(x => x.Name == "中文样例.txt"), "递归扫描包含中文和子目录");
var index = new SearchIndex();
index.Replace(Path.Combine(root, "扫描目录"), scan.Select(x => new IndexedName(x.Location, x.IsFolder)));
Check(index.Query("中文 样例", root, 100, CancellationToken.None).Count == 1, "索引支持多个搜索词");
Check(index.Query("中文", root + "-other", 100, CancellationToken.None).Count == 0, "索引遵守目录边界");
string indexFile = Path.Combine(root, "test.mtidx");
index.SaveSource(Path.Combine(root, "扫描目录"), indexFile);
var reloaded = new SearchIndex();
reloaded.LoadSource(indexFile);
Check(reloaded.Count == 2 && reloaded.Query("中文", null, 100, CancellationToken.None).Count == 1, "索引保存与重新载入");
if (OperatingSystem.IsWindows())
{
    var updated = new SearchIndex();
    updated.Replace(Path.Combine(root, "扫描目录"), [new IndexedName(Path.Combine(root, "扫描目录", "更新.txt"), false)]);
    Task publishing;
    using (File.Open(indexFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        publishing = Task.Run(() => updated.SaveSource(Path.Combine(root, "扫描目录"), indexFile));
        Check(SpinWait.SpinUntil(() => Directory.EnumerateFiles(root, "test.mtidx.*.tmp").Any(), 2000), "快照先写入临时文件");
        Check(!publishing.Wait(400) && reloaded.Query("中文", null, 100, CancellationToken.None).Count == 1, "旧快照打开时等待发布且可继续搜索");
    }

    Check(publishing.Wait(5000), "读取句柄释放后发布自动恢复");
    reloaded.LoadSource(indexFile);
    Check(reloaded.Count == 1 && reloaded.Query("更新", null, 100, CancellationToken.None).Count == 1, "重试完成后载入完整的新快照");
}

index.Replace(Path.Combine(root, "扫描目录"), []);
Check(index.Count == 0, "更新索引移除过期条目");
var canceled = new CancellationTokenSource();
canceled.Cancel();
bool stopped = false;
try
{
    reloaded.Query("中文", null, 100, canceled.Token);
}
catch (OperationCanceledException)
{
    stopped = true;
}

Check(stopped, "索引搜索响应取消");
string zipPath = Path.Combine(root, "测试.zip");
using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
{
    using var writer = new StreamWriter(zip.CreateEntry("目录/中文.txt").Open());
    writer.Write("压缩内容");
}

var zipEntries = FileCatalog.ReadZip("zip:" + zipPath + "|", CancellationToken.None);
Check(zipEntries.Count == 1 && zipEntries[0].IsFolder, "压缩包虚拟目录");
Check(FileCatalog.ReadZip(zipEntries[0].Location, CancellationToken.None)[0].Name == "中文.txt", "压缩包子目录枚举");
string extracted = FileCatalog.ExtractForOpen(FileCatalog.ReadZip(zipEntries[0].Location, CancellationToken.None)[0].Location, Path.Combine(root, "archive-open"), CancellationToken.None);
Check(File.ReadAllText(extracted) == "压缩内容", "压缩项目独立解压后打开");
var sampleName = System.Text.Encoding.Unicode.GetBytes("中文文件夹");
var recordBytes = new byte[8 + 60 + sampleName.Length];
BitConverter.GetBytes(recordBytes.Length - 8).CopyTo(recordBytes, 8);
BitConverter.GetBytes((ushort)2).CopyTo(recordBytes, 12);
BitConverter.GetBytes(42UL).CopyTo(recordBytes, 16);
BitConverter.GetBytes(5UL).CopyTo(recordBytes, 24);
BitConverter.GetBytes(0x2000u).CopyTo(recordBytes, 48);
BitConverter.GetBytes(0x10u).CopyTo(recordBytes, 60);
BitConverter.GetBytes((ushort)sampleName.Length).CopyTo(recordBytes, 64);
BitConverter.GetBytes((ushort)60).CopyTo(recordBytes, 66);
sampleName.CopyTo(recordBytes, 68);
var decoded = UsnRecords.Read(recordBytes, recordBytes.Length).Single();
Check(decoded.Name == "中文文件夹" && decoded.FileId == 42 && decoded.ParentId == 5 && decoded.Folder && decoded.Reason == 0x2000, "主文件表记录解析保留名称、标识与变化原因");
bool badRecord = false;
try
{
    UsnRecords.Read(recordBytes, recordBytes.Length - 1);
}
catch (InvalidDataException)
{
    badRecord = true;
}

Check(badRecord, "拒绝截断的磁盘日志记录");
if (OperatingSystem.IsWindows())
{
    Check(NtfsIndex.IsVolumeRoot(0x0005000000000005) && NtfsIndex.IsVolumeRoot(5) && !NtfsIndex.IsVolumeRoot(0x000500000000000b) && !NtfsIndex.IsVolumeRoot(0x0000000100000005), "卷根识别忽略序列号且不会误判其他磁盘记录");
}

var emptyIndex = new SearchIndex();
emptyIndex.Replace(root, []);
Check(!emptyIndex.Covers(Path.Combine(root, "子目录")), "空索引不会阻断子目录递归扫描");
BitConverter.GetBytes((ushort)3).CopyTo(recordBytes, 12);
bool unsupportedVersion = false;
try
{
    UsnRecords.Read(recordBytes, recordBytes.Length);
}
catch (NotSupportedException)
{
    unsupportedVersion = true;
}

Check(unsupportedVersion, "明确拒绝未支持的日志版本");
var largeIndex = new SearchIndex();
largeIndex.Replace(root, Enumerable.Range(0, 200_000).Select(i => new IndexedName(Path.Combine(root, "目录" + i / 1000, $"file-{i:000000}.txt"), false)));
var clock = System.Diagnostics.Stopwatch.StartNew();
var measured = largeIndex.Query("199999", root, 100, CancellationToken.None);
clock.Stop();
Check(measured.Count == 1, "二十万条模拟索引查询结果正确");
Console.WriteLine($"二十万条模拟索引查询用时：{clock.Elapsed.TotalMilliseconds:N1} 毫秒（不是磁盘建表耗时）");
var legacyStore = new SettingsStore(Path.Combine(root, "legacy-colors"));
File.WriteAllText(legacyStore.FilePath, "{\"Theme\":\"自选颜色\",\"CustomColor\":\"#663399\"}", new System.Text.UTF8Encoding(false));
var legacyColors = legacyStore.Load();
Check(legacyColors.CustomPalettes.Count == 0 && legacyColors.CustomColor == "#663399", "旧版单色配置兼容新的分类配色模型");
legacyColors.CustomPalettes["水墨国风"] = new CustomPalette
{
    ColorCount = 1,
    Colors = ["#668D86", "#B8DDFF", "#FBCFE8"]
};
legacyColors.CustomPalettes["缤纷时刻"] = new CustomPalette
{
    ColorCount = 3,
    Colors = ["#C6F6D5", "#B8DDFF", "#FBCFE8"]
};
legacyStore.Save(legacyColors);
Check(legacyStore.Load().CustomPalettes["缤纷时刻"].Colors.SequenceEqual(new[] { "#C6F6D5", "#B8DDFF", "#FBCFE8" }), "各分类自选颜色可保存与恢复");
var independent = legacyColors.CustomPalettes["缤纷时刻"].Copy();
independent.Colors[0] = "#000000";
Check(legacyColors.CustomPalettes["缤纷时刻"].Colors[0] == "#C6F6D5", "编辑副本不会修改已保存的配色");
bool invalidPaletteRejected = false;
legacyColors.CustomPalettes["无效"] = new CustomPalette
{
    ColorCount = 3,
    Colors = ["#GGGGGG"]
};
try
{
    legacyStore.Save(legacyColors);
}
catch (InvalidDataException)
{
    invalidPaletteRejected = true;
}

Check(invalidPaletteRejected && !legacyStore.Load().CustomPalettes.ContainsKey("无效"), "无效配色保存被拒绝且不损坏原配置");
Check(Locations.Normalize("\\\\wsl.localhost") == Locations.Linux && Locations.Normalize("\\\\wsl$\\") == Locations.Linux, "旧Linux入口迁移到系统命名空间");
Check(Locations.Title(Locations.Linux) == "Linux", "Linux标签使用正确名称");
Check(Locations.Normalize("\\\\example-server\\") == "\\\\example-server" && Locations.IsServerRoot("\\\\example-server"), "网络服务器根目录不作为本地目录解析");
Check(Locations.NetworkResource("\\\\example-server\\documents\\folder") == "\\\\example-server\\documents", "认证使用共享根而不是子目录");
Check(Locations.NetworkResource("\\\\example-server") == "\\\\example-server\\IPC$", "服务器根目录使用系统通信共享认证");
Check(Locations.Parent("\\\\example-server\\documents") == "\\\\example-server" && Locations.Parent("\\\\example-server") == Locations.Network, "网络共享上级路径可回到服务器和网络");
Check(Locations.Parent("\\\\wsl.localhost\\docker-desktop") == Locations.Linux, "Linux发行版上级回到Linux入口");
Check(Locations.Breadcrumbs("\\\\example-server\\documents\\folder").Select(part => part.Label).SequenceEqual(new[] { "网络", "example-server", "documents", "folder" }), "网络地址按网络服务器共享和子目录分段");
Check(Locations.Breadcrumbs("\\\\wsl.localhost\\docker-desktop\\home").Select(part => part.Label).SequenceEqual(new[] { "Linux", "docker-desktop", "home" }), "Linux路径面包屑正确分段");
string sharedRoot = Path.Combine(root, "跨用户共享");
var firstStore = new SettingsStore(sharedRoot, true);
var otherStore = new SettingsStore(sharedRoot, true);
File.WriteAllText(firstStore.FilePath, """{"Tabs":[{"Location":"C:\\"},{"Location":"C:\\"}],"Favorites":[]}""");
var firstSession = firstStore.Load();
var otherSession = otherStore.Load();
Check(firstSession.Tabs.Select(x => x.Id).SequenceEqual(otherSession.Tabs.Select(x => x.Id)) && firstSession.Tabs[0].Id != firstSession.Tabs[1].Id, "旧版同路径两个标签得到稳定且独立的编号");
firstSession.Tabs.RemoveAt(0);
firstSession.Tabs.Add(new TabState { Id = "A", Location = @"X:\" });
firstSession.Favorites.Add(new Favorite { Location = @"X:\", Name = "甲" });
otherSession.Tabs.Add(new TabState { Id = "B", Location = @"Y:\" });
otherSession.Favorites.Add(new Favorite { Location = @"Y:\", Name = "乙" });
Parallel.Invoke(() => firstStore.Save(firstSession), () => otherStore.Save(otherSession));
var combined = firstStore.Load();
Check(combined.Tabs.Count == 3 && combined.Tabs.Any(t => t.Id == "A") && combined.Tabs.Any(t => t.Id == "B") && combined.Favorites.Count == 2, "两份会话同时保存保留两边新增标签和收藏，明确关闭的重复标签只删除一个");
otherSession.Width++;
otherStore.Save(otherSession);
Check(firstStore.Load().Tabs.Select(t => t.Id).ToHashSet().SetEquals(combined.Tabs.Select(t => t.Id)), "旧会话后续保存窗口尺寸不复活已关闭标签");
Console.WriteLine($"共 {passed} 项验证通过。验证数据保留在：{root}");
