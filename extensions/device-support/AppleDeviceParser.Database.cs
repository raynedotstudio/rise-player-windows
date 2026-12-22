using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Rise.DeviceSupport;

// Reads the iTunesDB track list and playlist names. Records are tagged ("mhbd", "mhit") and carry their own sizes.
public static partial class AppleDeviceParser
{
    private const uint MediaTypeVideo = 0x00000002;
    private const uint MediaTypeMusicVideo = 0x00000020;
    private const uint MediaTypeTvShow = 0x00000040;

    public static IReadOnlyList<AppleDeviceMediaEntry> Parse(ReadOnlySpan<byte> data)
    {
        var results = new List<AppleDeviceMediaEntry>();
        if (!TryReadHeader(data, 0, "mhbd", out var dbHeader, out var dbTotal) || dbTotal > data.Length)
            return results;

        var offset = dbHeader;
        while (offset + 12 <= dbTotal)
        {
            if (!TryReadHeader(data, offset, "mhsd", out var sdHeader, out var sdTotal) || sdTotal < sdHeader || offset + sdTotal > dbTotal)
                break;

            var listType = offset + 16 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4)) : 0;
            if (listType == 1)
            {
                ParseTrackList(data.Slice(offset + sdHeader, sdTotal - sdHeader), results);
                break;
            }

            offset += sdTotal;
        }

        return results;
    }

    public static string ConvertIpodPath(string rootPath, string ipodLocation)
    {
        var trimmed = ipodLocation.Trim().TrimStart(':').Replace(':', Path.DirectorySeparatorChar);
        return string.IsNullOrEmpty(trimmed) ? string.Empty : Path.Combine(rootPath, trimmed);
    }

    public static string ParseDeviceInfoName(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return string.Empty;
        var maxBytes = Math.Min(data.Length & ~1, 512);
        var charCount = 0;
        while (charCount * 2 + 1 < maxBytes)
        {
            if (data[charCount * 2] == 0 && data[charCount * 2 + 1] == 0) break;
            charCount++;
        }
        return charCount == 0 ? string.Empty : Encoding.Unicode.GetString(data[..(charCount * 2)]).Trim();
    }

    public static string ParseMasterPlaylistName(ReadOnlySpan<byte> data)
    {
        if (!TryReadHeader(data, 0, "mhbd", out var dbHeader, out var dbTotal) || dbTotal > data.Length)
            return string.Empty;

        var offset = dbHeader;
        while (offset + 12 <= dbTotal)
        {
            if (!TryReadHeader(data, offset, "mhsd", out var sdHeader, out var sdTotal) || sdTotal < sdHeader || offset + sdTotal > dbTotal)
                break;

            var listType = offset + 16 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4)) : 0;
            if (listType is 2 or 3)
            {
                var name = ParseFirstPlaylistName(data.Slice(offset + sdHeader, sdTotal - sdHeader));
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }

            offset += sdTotal;
        }

        return string.Empty;
    }

    private static string ParseFirstPlaylistName(ReadOnlySpan<byte> span)
    {
        if (span.Length < 12 || !MatchesTag(span, 0, "mhlp")) return string.Empty;
        var lpHeader = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        var count = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4));
        if (count == 0 || lpHeader < 12 || lpHeader + 12 > span.Length) return string.Empty;

        if (!TryReadHeader(span, lpHeader, "mhyp", out var ypHeader, out var ypTotal) ||
            ypTotal < ypHeader ||
            lpHeader + ypTotal > span.Length)
            return string.Empty;

        var mhodCount = lpHeader + 16 <= span.Length ? BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(lpHeader + 12, 4)) : 0;
        var itemSpan = span.Slice(lpHeader, ypTotal);
        var offset = ypHeader;
        for (uint i = 0; i < mhodCount && offset + 16 <= itemSpan.Length; i++)
        {
            if (!TryReadHeader(itemSpan, offset, "mhod", out var mhodHeader, out var mhodTotal) ||
                mhodTotal < mhodHeader ||
                offset + mhodTotal > itemSpan.Length)
                break;

            var type = BinaryPrimitives.ReadUInt32LittleEndian(itemSpan.Slice(offset + 12, 4));
            if (type == 1)
                return ReadMhodString(itemSpan.Slice(offset, mhodTotal), mhodHeader);

            offset += mhodTotal;
        }

        return string.Empty;
    }

    private static void ParseTrackList(ReadOnlySpan<byte> span, List<AppleDeviceMediaEntry> results)
    {
        if (span.Length < 12 || !MatchesTag(span, 0, "mhlt")) return;

        var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        var trackCount = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4));
        if (headerSize < 12 || headerSize > span.Length) return;

        var offset = headerSize;
        for (uint i = 0; i < trackCount && offset + 12 <= span.Length; i++)
        {
            if (!TryReadHeader(span, offset, "mhit", out var itemHeader, out var itemTotal) ||
                itemTotal < itemHeader ||
                offset + itemTotal > span.Length)
                break;

            var entry = ParseTrackItem(span.Slice(offset, itemTotal), itemHeader);
            if (entry is not null)
                results.Add(entry);

            offset += itemTotal;
        }
    }

    private static AppleDeviceMediaEntry? ParseTrackItem(ReadOnlySpan<byte> item, int headerSize)
    {
        var mhodCount = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(12, 4));
        var fileSizeBytes = headerSize >= 0x28 ? BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0x24, 4)) : 0u;
        var lengthMs = headerSize >= 0x2C ? BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0x28, 4)) : 0;
        var trackNumber = headerSize >= 0x30 ? BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0x2C, 4)) : 0;
        var mediaType = headerSize >= 0xD4 ? BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0xD0, 4)) : 0;

        string title = string.Empty;
        string location = string.Empty;
        string album = string.Empty;
        string artist = string.Empty;
        string showName = string.Empty;

        var offset = headerSize;
        for (uint i = 0; i < mhodCount && offset + 16 <= item.Length; i++)
        {
            if (!TryReadHeader(item, offset, "mhod", out var mhodHeader, out var mhodTotal) ||
                mhodTotal < mhodHeader ||
                offset + mhodTotal > item.Length)
                break;

            var type = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(offset + 12, 4));
            if (type is 1 or 2 or 3 or 4 or 18)
            {
                var value = ReadMhodString(item.Slice(offset, mhodTotal), mhodHeader);
                switch (type)
                {
                    case 1: title = value; break;
                    case 2: location = value; break;
                    case 3: album = value; break;
                    case 4: artist = value; break;
                    case 18: showName = value; break;
                }
            }

            offset += mhodTotal;
        }

        if (string.IsNullOrWhiteSpace(location)) return null;

        var category = ClassifyMediaType(mediaType, location, showName);
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(location.Replace(':', Path.DirectorySeparatorChar));

        return new AppleDeviceMediaEntry(
            Title: title,
            Artist: artist,
            Album: album,
            ShowName: showName,
            RelativeOrFullPath: location,
            Duration: TimeSpan.FromMilliseconds(lengthMs),
            TrackNumber: trackNumber,
            Category: category,
            FileSizeBytes: fileSizeBytes);
    }

    private static AppleDeviceMediaCategory ClassifyMediaType(uint mediaType, string location, string showName)
    {
        if ((mediaType & MediaTypeTvShow) != 0 || !string.IsNullOrWhiteSpace(showName))
            return AppleDeviceMediaCategory.TvShow;

        if ((mediaType & (MediaTypeVideo | MediaTypeMusicVideo)) != 0)
            return AppleDeviceMediaCategory.Movie;

        if (mediaType == 0 && IsVideoExtension(location))
            return AppleDeviceMediaCategory.Movie;

        return AppleDeviceMediaCategory.Music;
    }

    private static bool IsVideoExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".mov", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadMhodString(ReadOnlySpan<byte> mhod, int headerSize)
    {
        if (headerSize + 16 > mhod.Length) return string.Empty;
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(mhod.Slice(headerSize + 4, 4));
        var encoding = BinaryPrimitives.ReadUInt32LittleEndian(mhod.Slice(headerSize + 8, 4));
        var textStart = headerSize + 16;
        if (length <= 0 || textStart + length > mhod.Length) return string.Empty;

        var bytes = mhod.Slice(textStart, length);
        return encoding == 2
            ? Encoding.UTF8.GetString(bytes)
            : Encoding.Unicode.GetString(bytes);
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> span, int offset, string tag, out int headerSize, out int totalSize)
    {
        headerSize = 0;
        totalSize = 0;
        if (offset < 0 || offset + 12 > span.Length || !MatchesTag(span, offset, tag))
            return false;

        var hs = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset + 4, 4));
        var ts = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset + 8, 4));
        if (hs < 12 || hs > int.MaxValue || ts > int.MaxValue)
            return false;

        headerSize = (int)hs;
        totalSize = (int)ts;
        return true;
    }

    private static bool MatchesTag(ReadOnlySpan<byte> span, int offset, string tag) =>
        span[offset] == (byte)tag[0] &&
        span[offset + 1] == (byte)tag[1] &&
        span[offset + 2] == (byte)tag[2] &&
        span[offset + 3] == (byte)tag[3];
}
