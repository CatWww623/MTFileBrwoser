using System.Text;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("MTFileBrowser.Tests")]
namespace MTFileBrowser.Core;
internal sealed record UsnNameChange(ulong FileId, ulong ParentId, string Name, bool Folder, uint Reason);
internal static class UsnRecords
{
    internal static List<UsnNameChange> Read(byte[] buffer, int length)
    {
        if (length < 8 || length > buffer.Length)
        {
            throw new InvalidDataException("日志缓冲区长度无效");
        }

        var result = new List<UsnNameChange>();
        int offset = 8;
        while (offset < length)
        {
            if (length - offset < 60)
            {
                throw new InvalidDataException("日志记录头不完整");
            }

            int size = BitConverter.ToInt32(buffer, offset);
            if (size < 60 || size > length - offset)
            {
                throw new InvalidDataException("主文件表记录长度无效");
            }

            var major = BitConverter.ToUInt16(buffer, offset + 4);
            if (major != 2)
            {
                throw new NotSupportedException($"暂不支持磁盘记录版本 {major}，请使用文件夹扫描索引");
            }

            int nameLength = BitConverter.ToUInt16(buffer, offset + 56);
            int nameOffset = BitConverter.ToUInt16(buffer, offset + 58);
            if (nameOffset < 60 || nameOffset + nameLength > size || (nameLength & 1) != 0)
            {
                throw new InvalidDataException("主文件表名称长度无效");
            }

            result.Add(new UsnNameChange(BitConverter.ToUInt64(buffer, offset + 8), BitConverter.ToUInt64(buffer, offset + 16), Encoding.Unicode.GetString(buffer, offset + nameOffset, nameLength), (BitConverter.ToUInt32(buffer, offset + 52) & 0x10) != 0, BitConverter.ToUInt32(buffer, offset + 40)));
            offset += size;
        }

        return result;
    }
}
