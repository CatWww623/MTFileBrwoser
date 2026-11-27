using System.Runtime.InteropServices;

namespace MTFileBrowser.App;

internal sealed class DeleteBatch
{
    private readonly Dictionary<string, int?> results;
    private int batchResult;
    private bool interrupted;
    internal readonly List<UndoEntry> Undo = [];

    internal DeleteBatch(IEnumerable<string> paths)
    {
        results = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path => path, _ => (int?)null, StringComparer.OrdinalIgnoreCase);
    }

    internal void Record(string path, int result)
    {
        if (results.ContainsKey(path))
        {
            results[path] = result;
        }
    }

    internal void Finish(int result, bool aborted)
    {
        batchResult = result;
        interrupted = aborted;
    }

    private static string Outcome(int? result) => unchecked((uint?)result) switch
    {
        0 or 0x00270001 or 0x0027000A => "成功",
        0x80070002 or 0x80070003 or 0x80270023 => "已不存在",
        0x00270005 => "已跳过",
        0x800704C7 or 0x80270000 => "已取消",
        null or 0x80270001 => "未确认",
        _ when result < 0 => "失败",
        _ => "未确认"
    };

    internal string Summary()
    {
        var counts = results.Values.GroupBy(Outcome).ToDictionary(group => group.Key, group => group.Count());
        string summary = $"删除结果：成功 {counts.GetValueOrDefault("成功")}，已不存在 {counts.GetValueOrDefault("已不存在")}，失败 {counts.GetValueOrDefault("失败")}";
        foreach (var label in new[] { "已跳过", "已取消", "未确认" })
        {
            if (counts.TryGetValue(label, out int count))
            {
                summary += $"，{label} {count}";
            }
        }
        if (batchResult < 0)
        {
            summary += Outcome(batchResult) == "已取消" ? "（已取消操作）" : $"（系统操作中断，0x{batchResult:X8}）";
        }
        else if (interrupted && counts.ContainsKey("未确认"))
        {
            summary += "（部分项目未执行）";
        }
        return summary;
    }

    internal IEnumerable<string> Problems()
    {
        foreach (var (path, hr) in results)
        {
            if (Outcome(hr) is "失败" or "未确认")
            {
                string reason = hr.HasValue ? $"0x{hr:X8} {Marshal.GetExceptionForHR(hr.Value)?.Message}" : "系统未返回此项的执行结果";
                yield return $"{path}  {reason}";
            }
        }
    }
}
