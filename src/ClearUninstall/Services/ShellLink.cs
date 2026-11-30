using System.Text;

namespace ClearUninstall.Services;

public static class ShellLink
{
    private const uint HasLinkTargetIdList = 0x00000001;
    private const uint HasLinkInfo = 0x00000002;
    private const uint VolumeIdAndLocalBasePath = 0x00000001;

    public static string? TryGetTarget(string shortcutPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(shortcutPath);
            if (bytes.Length < 0x4C)
                return null;

            var flags = BitConverter.ToUInt32(bytes, 0x14);
            var position = 0x4C;
            if ((flags & HasLinkTargetIdList) != 0)
            {
                if (position + 2 > bytes.Length)
                    return null;
                var listSize = BitConverter.ToUInt16(bytes, position);
                position += 2 + listSize;
            }

            if ((flags & HasLinkInfo) == 0 || position + 28 > bytes.Length)
                return null;

            var infoStart = position;
            var infoSize = BitConverter.ToUInt32(bytes, infoStart);
            var headerSize = BitConverter.ToUInt32(bytes, infoStart + 4);
            var infoFlags = BitConverter.ToUInt32(bytes, infoStart + 8);
            if (infoSize < 28 || infoStart + infoSize > bytes.Length)
                return null;

            uint unicodeOffset = 0;
            if (headerSize >= 0x24 && infoStart + 28 < bytes.Length)
                unicodeOffset = BitConverter.ToUInt32(bytes, infoStart + 28);

            if (unicodeOffset != 0)
            {
                var text = ReadUnicode(bytes, infoStart + (int)unicodeOffset, infoStart + (int)infoSize);
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }

            if ((infoFlags & VolumeIdAndLocalBasePath) == 0)
                return null;

            var ansiOffset = BitConverter.ToUInt32(bytes, infoStart + 16);
            if (ansiOffset == 0)
                return null;
            return ReadAnsi(bytes, infoStart + (int)ansiOffset, infoStart + (int)infoSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? ReadUnicode(byte[] bytes, int start, int limit)
    {
        if (start < 0 || start >= bytes.Length)
            return null;
        var end = start;
        while (end + 1 < bytes.Length && end + 1 < limit && (bytes[end] != 0 || bytes[end + 1] != 0))
            end += 2;
        if (end == start)
            return null;
        return Encoding.Unicode.GetString(bytes, start, end - start);
    }

    private static string? ReadAnsi(byte[] bytes, int start, int limit)
    {
        if (start < 0 || start >= bytes.Length)
            return null;
        var end = start;
        var stop = Math.Min(bytes.Length, limit);
        while (end < stop && bytes[end] != 0)
            end++;
        if (end == start)
            return null;
        return Encoding.Default.GetString(bytes, start, end - start);
    }
}
