using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace MTFileBrowser.App;
internal sealed class FileNameJump
{
    private static readonly TimeSpan inputWindow = TimeSpan.FromSeconds(1);
    private static readonly Lazy<Dictionary<int, uint>> initials = new(ReadInitials);
    private string prefix = "";
    private string? location;
    private long lastInput;

    internal void Reset() => prefix = "";

    internal bool TryMatch(IList entries, int selected, string currentLocation, string text, out FileEntry? match)
    {
        match = null;
        if (string.IsNullOrEmpty(text) || text.All(char.IsWhiteSpace) || text.Any(char.IsControl))
        {
            return false;
        }

        if (!string.Equals(location, currentLocation, StringComparison.OrdinalIgnoreCase) || Stopwatch.GetElapsedTime(lastInput) > inputWindow || prefix.Length + text.Length > 255)
        {
            Reset();
        }

        location = currentLocation;
        lastInput = Stopwatch.GetTimestamp();
        bool continuing = prefix.Length > 0;
        prefix += text;
        match = Find(entries, prefix, continuing && selected >= 0 ? selected : selected + 1);
        // 多次输入相同字母而没有更长的匹配时，在同首字母条目之间循环。
        if (match == null && continuing && text.Length == 1 && prefix.Length > 1 && prefix.All(letter => char.ToUpperInvariant(letter) == char.ToUpperInvariant(text[0])))
        {
            prefix = text;
            match = Find(entries, prefix, selected + 1);
        }
        return true;
    }

    private static FileEntry? Find(IList entries, string prefix, int start)
    {
        int count = entries.Count;
        if (count == 0)
        {
            return null;
        }

        bool canUsePinyin = prefix.All(character => char.IsAsciiLetterOrDigit(character) || char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character)));
        FileEntry? textMatch = null;
        FileEntry? pinyinMatch = null;
        start %= count;
        for (int offset = 0; offset < count; offset++)
        {
            if (entries[(int)(((long)start + offset) % count)] is not FileEntry entry)
            {
                continue;
            }

            if (entry.Name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                return entry;
            }

            if (textMatch == null && entry.Name.Contains(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                textMatch = entry;
            }
            if (textMatch == null && pinyinMatch == null && canUsePinyin && MatchesInitials(entry.Name, prefix))
            {
                pinyinMatch = entry;
            }
        }
        return textMatch ?? pinyinMatch;
    }

    private static bool MatchesInitials(string name, string prefix)
    {
        int index = 0;
        bool usesInitial = false;
        foreach (Rune rune in name.EnumerateRunes())
        {
            char key = char.ToLowerInvariant(prefix[index]);
            if (rune.IsAscii)
            {
                if (char.ToLowerInvariant((char)rune.Value) != key)
                {
                    return false;
                }
            }
            else if (key is >= 'a' and <= 'z' && Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherLetter && initials.Value.TryGetValue(rune.Value, out uint alternatives) && (alternatives & (1u << (key - 'a'))) != 0)
            {
                usesInitial = true;
            }
            else
            {
                return false;
            }

            if (++index == prefix.Length)
            {
                return usesInitial;
            }
        }
        return false;
    }

    private static Dictionary<int, uint> ReadInitials()
    {
        using var resource = typeof(FileNameJump).Assembly.GetManifestResourceStream("PinyinInitials.br")!;
        using var reader = new BinaryReader(new BrotliStream(resource, CompressionMode.Decompress));
        int count = reader.ReadInt32();
        var result = new Dictionary<int, uint>(count);
        for (int index = 0; index < count; index++)
        {
            result.Add(reader.ReadInt32(), reader.ReadUInt32());
        }
        return result;
    }
}
