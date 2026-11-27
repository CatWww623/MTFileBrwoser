using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MTFileBrowser.Core;

internal static class SharedSettings
{
    internal static void AssignLegacyTabIds(AppSettings settings)
    {
        for (int index = 0; index < settings.Tabs.Count; index++)
        {
            var tab = settings.Tabs[index];
            if (string.IsNullOrEmpty(tab.Id))
            {
                tab.Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{index}|{tab.Location}")))[..32];
            }
        }
    }

    internal static void Save(string path, string baseline, string local)
    {
        using var lease = Lock(path + ".lock");
        var before = JsonNode.Parse(baseline)!.AsObject();
        var changes = JsonNode.Parse(local)!.AsObject();
        var disk = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : changes.DeepClone().AsObject();
        if (disk["Tabs"] is JsonArray tabs)
        {
            var legacy = new AppSettings { Tabs = tabs.Deserialize<List<TabState>>() ?? [] };
            AssignLegacyTabIds(legacy);
            for (int i = 0; i < tabs.Count; i++)
            {
                tabs[i]!["Id"] = legacy.Tabs[i].Id;
            }
        }
        foreach (var (name, value) in changes)
        {
            if (JsonNode.DeepEquals(before[name], value))
            {
                continue;
            }
            if (name is "Tabs" or "Favorites" && before[name] is JsonArray old && value is JsonArray current && disk[name] is JsonArray latest)
            {
                var original = old.ToDictionary(Id);
                var active = current.ToDictionary(Id);
                var saved = latest.ToDictionary(Id);
                foreach (string id in original.Keys.Except(active.Keys))
                {
                    saved.Remove(id);
                }
                foreach (var (id, item) in active)
                {
                    if (!original.TryGetValue(id, out var previous) || saved.ContainsKey(id) && !JsonNode.DeepEquals(previous, item))
                    {
                        saved[id] = item;
                    }
                }
                var order = original.Keys.SequenceEqual(active.Keys) ? latest.Select(Id).Concat(active.Keys) : active.Keys.Concat(latest.Select(Id));
                disk[name] = new JsonArray(order.Distinct().Where(saved.ContainsKey).Select(id => saved[id]!.DeepClone()).ToArray());
            }
            else
            {
                disk[name] = value?.DeepClone();
            }
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, disk.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }

    private static string Id(JsonNode? node) => node!["Id"]!.GetValue<string>();

    internal static FileStream Lock(string path)
    {
        long until = Environment.TickCount64 + 3000;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && Environment.TickCount64 < until)
            {
                Thread.Sleep(25);
            }
        }
    }
}
