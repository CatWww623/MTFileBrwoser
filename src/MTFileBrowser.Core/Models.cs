using System.Text.Json;
using System.Runtime.CompilerServices;

namespace MTFileBrowser.Core;
public sealed record FileEntry(string Name, string Location, bool IsFolder, long Size = 0, DateTime Modified = default, string Kind = "", bool IsVirtual = false, long? Capacity = null, string? IconLocation = null, string? BrowseTarget = null)
{
    public DateTime? DeletedAtUtc { get; init; }
    public string DeletedAtText => DeletedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
    public string? RecycleIdentity { get; init; }
    public bool SizeKnown { get; init; } = true;
    public string SizeText => IsFolder || !SizeKnown ? "" : FormatSize(Size);
    public string ModifiedText => Modified == default ? "" : Modified.ToString("yyyy-MM-dd HH:mm");
    public string Symbol => IsFolder ? "📁" : Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => "▧",
        ".zip" or ".7z" or ".rar" => "▣",
        ".exe" or ".lnk" => "◈",
        ".mp4" or ".mp3" or ".wav" => "▷",
        _ => "▤"
    };

    public static string FormatSize(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1048576 ? $"{bytes / 1024d:N1} KB" : bytes < 1073741824 ? $"{bytes / 1048576d:N1} MB" : bytes < 1099511627776 ? $"{bytes / 1073741824d:N2} GB" : $"{bytes / 1099511627776d:N2} TB";
}

public sealed class Favorite
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Location { get; set; } = "";
    public string Group { get; set; } = "常用";
    public bool? IsFolder { get; set; }
}

public sealed class TabState
{
    public string Id { get; set; } = "";
    public string Location { get; set; } = Locations.Computer;
    public bool Pinned { get; set; }
}

public sealed class AppSettings
{
    public const int MinTabHoverDelay = 10;
    public const int MaxTabHoverDelay = 5000;
    public const int DefaultTabHoverDelay = 500;

    public string Theme { get; set; } = "星河夜色";
    public string CustomColor { get; set; } = "#6688DD";
    public Dictionary<string, CustomPalette> CustomPalettes { get; set; } = [];
    public bool PreviewVisible { get; set; } = true;
    public bool ShowHidden { get; set; }
    public bool RestoreSession { get; set; } = true;
    public bool TabHoverSwitch { get; set; } = true;
    public int TabHoverDelay { get; set; } = DefaultTabHoverDelay;
    public bool TakeoverEnabled { get; set; }
    public int TakeoverRegistrationVersion { get; set; }
    public bool TakeoverKeepExplorerEntry { get; set; }
    public bool CloseToTray { get; set; } = true;
    public int GlobalSearchKey { get; set; } = 0x46;
    public uint GlobalSearchModifiers { get; set; } = 3;
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 820;
    public List<Favorite> Favorites { get; set; } = [];
    public List<string> FavoriteGroupOrder { get; set; } = [];
    public List<TabState> Tabs { get; set; } = [];
    public string ActiveLocation { get; set; } = Locations.Computer;
    public List<string> IndexedFolders { get; set; } = [];
    public List<string>? AutoIndexVolumes { get; set; }

    public void NormalizeFavoriteGroupOrder()
    {
        var groups = Favorites.Select(favorite => favorite.Group).ToHashSet(StringComparer.Ordinal);
        FavoriteGroupOrder = (FavoriteGroupOrder ?? []).Concat(Favorites.Select(favorite => favorite.Group)).Where(groups.Remove).ToList();
    }
}

public sealed class SettingsFileChangedException() : IOException("配置文件已被替换或修改。已保留磁盘上的配置，请完全退出并重新打开 MTFileBrowser。");

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };
    private sealed record SettingsSnapshot(string? Text);
    private readonly ConditionalWeakTable<AppSettings, SettingsSnapshot> snapshots = new();
    public string Root { get; }
    public string FilePath => Path.Combine(Root, "settings.json");

    private readonly bool shared;

    public SettingsStore(string root, bool shared = false)
    {
        Root = root;
        this.shared = shared;
        Directory.CreateDirectory(root);
    }

    public AppSettings Load()
    {
        string? text = ReadSettingsText();
        var result = text == null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(text) ?? throw new InvalidDataException("配置内容为空");
        result.Favorites ??= [];
        result.Tabs ??= [];
        result.IndexedFolders ??= [];
        result.CustomPalettes ??= [];
        result.Theme ??= "星河夜色";
        result.CustomColor ??= "#6688DD";
        result.TabHoverDelay = Math.Clamp(result.TabHoverDelay, AppSettings.MinTabHoverDelay, AppSettings.MaxTabHoverDelay);
        ValidatePalettes(result);
        result.Favorites = result.Favorites.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Location)).ToList();
        result.NormalizeFavoriteGroupOrder();
        result.Tabs = result.Tabs.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Location)).ToList();
        SharedSettings.AssignLegacyTabIds(result);
        snapshots.Add(result, new SettingsSnapshot(shared ? JsonSerializer.Serialize(result, Options) : text));
        return result;
    }

    public void Save(AppSettings settings)
    {
        ValidatePalettes(settings);
        if (shared)
        {
            string local = JsonSerializer.Serialize(settings, Options);
            string baseline = snapshots.TryGetValue(settings, out var last) ? last.Text! : "{}";
            SharedSettings.Save(FilePath, baseline, local);
            snapshots.AddOrUpdate(settings, new SettingsSnapshot(local));
            return;
        }
        var expected = snapshots.TryGetValue(settings, out var snapshot) ? snapshot.Text : ReadSettingsText();
        EnsureUnchanged();
        var temporary = FilePath + ".tmp";
        string text = JsonSerializer.Serialize(settings, Options);
        File.WriteAllText(temporary, text, new System.Text.UTF8Encoding(false));
        EnsureUnchanged();
        File.Move(temporary, FilePath, true);
        snapshots.AddOrUpdate(settings, new SettingsSnapshot(text));

        void EnsureUnchanged()
        {
            if (!string.Equals(ReadSettingsText(), expected, StringComparison.Ordinal))
            {
                throw new SettingsFileChangedException();
            }
        }
    }

    private string? ReadSettingsText()
    {
        try
        {
            using var stream = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static void ValidatePalettes(AppSettings settings)
    {
        foreach (var palette in settings.CustomPalettes.Values)
        {
            if (palette == null || palette.ColorCount < 1 || palette.ColorCount > 3 || palette.Colors == null || palette.Colors.Count < palette.ColorCount || palette.Colors.Count > 3 || palette.Colors.Any(color => color == null || color.Length != 7 || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit)))
            {
                throw new InvalidDataException("自选配色数据无效，颜色应为六位十六进制值。");
            }
        }
    }

    public void Log(Exception error, string context)
    {
        try
        {
            File.AppendAllText(Path.Combine(Root, "errors.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{context}] {error}{Environment.NewLine}", new System.Text.UTF8Encoding(false));
        }
        catch (Exception failure)when (failure is IOException or UnauthorizedAccessException)
        {
        // 配色保存失败时，记录失败不能打断已经完成的状态回退。
        }
    }

    public static List<Favorite> ImportFavorites(string json)
    {
        var items = JsonSerializer.Deserialize<List<Favorite>>(json) ?? throw new InvalidDataException("收藏内容为空");
        if (items.Any(x => x == null || string.IsNullOrWhiteSpace(x.Location) || string.IsNullOrWhiteSpace(x.Name)))
        {
            throw new InvalidDataException("每个收藏必须包含名称和位置");
        }

        foreach (var item in items)
        {
            item.Id = Guid.NewGuid().ToString("N");
            item.Group = string.IsNullOrWhiteSpace(item.Group) ? "常用" : item.Group;
        }

        return items;
    }

    public static string ExportFavorites(IEnumerable<Favorite> items) => JsonSerializer.Serialize(items, Options);
}
