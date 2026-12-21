using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace Rise.DeviceSupport;

public enum AppleDeviceMediaCategory
{
    Music,
    Movie,
    TvShow,
    Photo,
}

public sealed record AppleDeviceMediaEntry(
    string Title,
    string Artist,
    string Album,
    string ShowName,
    string RelativeOrFullPath,
    TimeSpan Duration,
    uint TrackNumber,
    AppleDeviceMediaCategory Category,
    long FileSizeBytes = 0);

public sealed record AppleDeviceHardwareInfo(
    string DeviceType,
    string Generation,
    string Color,
    string SoftwareVersion,
    string ModelNumber,
    string SerialNumber,
    string BoardName,
    string Udid = "");

/// <summary>
/// Parses Apple device databases (iTunesDB, DeviceInfo, SysInfo, SysInfoExtended) and hardware identifiers without external Apple libraries.
/// </summary>
public static class AppleDeviceParser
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

    public static string DetectDeviceType(string? name, string? model, string? sysInfoContent, string? usbPid = null)
    {
        var combined = $"{name} {model} {sysInfoContent}";
        if (combined.Contains("iphone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (combined.Contains("ipad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (combined.Contains("touch", StringComparison.OrdinalIgnoreCase)) return "iPod touch";
        if (combined.Contains("nano", StringComparison.OrdinalIgnoreCase)) return "iPod nano";
        if (combined.Contains("shuffle", StringComparison.OrdinalIgnoreCase)) return "iPod shuffle";
        if (combined.Contains("mini", StringComparison.OrdinalIgnoreCase)) return "iPod mini";
        if (combined.Contains("classic", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("video", StringComparison.OrdinalIgnoreCase)) return "iPod classic";

        var (pidType, _) = InferFromUsbPid(usbPid);
        return string.IsNullOrEmpty(pidType) ? "iPod" : pidType;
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

    public static AppleDeviceHardwareInfo ParseHardwareInfo(
        string? sysInfoText,
        string? sysInfoExtendedXml,
        string? fallbackName,
        string? fallbackModel,
        string? usbPid = null,
        string? serial = null,
        string? firmwareRevision = null,
        string? wpdFirmwareVersion = null,
        string? wpdModelNumber = null,
        string? usbUdid = null,
        string? lockdownColor = null,
        string? lockdownHardwareModel = null)
    {
        var kv = ParseKeyValueSysInfo(sysInfoText);
        var plist = ParsePlistDict(sysInfoExtendedXml);

        var modelNumber = NormalizeModelNumber(FirstNonEmpty(
            GetDictValue(plist, "ModelNumStr"),
            GetDictValue(kv, "ModelNumStr"),
            wpdModelNumber));
        var serialNumber = FirstNonEmpty(
            GetDictValue(plist, "SerialNumber"),
            GetDictValue(kv, "pszSerialNumber"),
            serial,
            usbUdid);
        var boardName = FirstNonEmpty(
            GetDictValue(plist, "ProductType"),
            GetDictValue(kv, "BoardHwName"),
            lockdownHardwareModel);

        var (detectedType, generation, serialColor) = InferTypeGenerationAndColor(
            modelNumber, boardName, usbPid, serialNumber, usbUdid, fallbackName, fallbackModel, sysInfoText);

        var color = FirstNonEmpty(
            GetDictValue(plist, "Color"),
            InferColorFromModel(modelNumber),
            serialColor,
            MapLockdownColor(lockdownColor, modelNumber));

        var softwareVersion = FirstNonEmpty(
            wpdFirmwareVersion,
            GetDictValue(plist, "FirmwareVersion"),
            GetDictValue(plist, "VisibleBuildID"),
            FormatBuildId(GetDictValue(kv, "visibleBuildID")),
            FormatBuildId(GetDictValue(kv, "buildID")),
            MapScsiRevisionToOsVersion(detectedType, generation, firmwareRevision));

        return new AppleDeviceHardwareInfo(
            DeviceType: detectedType,
            Generation: generation,
            Color: color,
            SoftwareVersion: softwareVersion,
            ModelNumber: modelNumber,
            SerialNumber: serialNumber,
            BoardName: boardName,
            Udid: FirstNonEmpty(usbUdid));
    }

    public static string ResolveIconRelativePath(AppleDeviceHardwareInfo hardware)
    {
        var type = hardware.DeviceType.ToLowerInvariant();
        var gen = ExtractGenerationNumber(hardware.Generation);
        var color = NormalizeIconColor(hardware.Color);

        if (type.Contains("iphone"))
            return ResolveIphoneIconPath(hardware);

        if (type.Contains("ipad"))
            return ResolveIpadIconPath(hardware);

        if (type.Contains("touch"))
        {
            return gen switch
            {
                "7" => "ipod/Touch/ipod-touch-7-2.png",
                "6" => "ipod/Touch/ipod-touch-6-dadcdb.png",
                "5" => $"ipod/Touch/ipod-touch-5-{color.ToLowerInvariant()}.png",
                "4" => $"ipod/Touch/ipod-touch-4-{(color == "White" ? "white" : "black")}.png",
                "2" => "ipod/Touch/ipod-touch-2.png",
                _ => "ipod/Touch/ipod-touch.png",
            };
        }

        if (type.Contains("mini"))
            return $"ipod/Mini/iPodMini{(gen is "1" or "2" ? gen : "1")}-{color}.png";

        if (type.Contains("shuffle"))
            return gen == "1" ? "ipod/Shuffle/iPodShuffle1-White.png" : $"ipod/Shuffle/iPodShuffle{(gen is "2" or "3" or "4" ? gen : "2")}-{color}.png";

        if (type.Contains("nano"))
            return $"ipod/Nano/iPodNano{(gen is "1" or "2" or "3" or "4" or "5" or "6" or "7" ? gen : "4")}-{color}.png";

        if (type.Contains("classic"))
            return $"ipod/Classic/iPod6-7-{(color == "Black" ? "Black" : "Silver")}.png";

        if (type.Contains("photo"))
            return $"ipod/Classic/iPod4-color-{(color == "Black" ? "BlackRed" : "White")}.png";

        if (gen == "5")
            return $"ipod/Classic/iPod5-{(color == "Black" ? "Black" : "White")}.png";
        if (gen == "4")
            return $"ipod/Classic/iPod4-{(color == "Black" ? "BlackRed" : "White")}.png";
        if (gen == "3")
            return "ipod/Classic/iPod3.png";
        if (gen is "1" or "2")
            return "ipod/Classic/iPod1-2.png";

        return "iPodGeneric.png";
    }

    private static string ResolveIphoneIconPath(AppleDeviceHardwareInfo hardware)
    {
        var combined = $"{hardware.ModelNumber} {hardware.Generation} {hardware.BoardName}".ToLowerInvariant();
        var c = hardware.Color.ToLowerInvariant();

        if (combined.Contains("duo"))
            return c.Contains("black") || c.Contains("dark") ? "iphone/Standard/iphone-duo-9.png" : "iphone/Standard/iphone-duo-2.png";
        if (combined.Contains("iphone18,1") || combined.Contains("iphone18,2") || combined.Contains("17 pro"))
            return $"iphone/Pro/iphone-17-pro-{(c.Contains("orange") || c.Contains("gold") ? "8" : c.Contains("blue") || c.Contains("dark") || c.Contains("black") ? "9" : "2")}.png";
        if (combined.Contains("iphone18,3") || combined.Contains("iphone 17"))
            return "iphone/Standard/iphone-17-2.png";
        if (combined.Contains("iphone18,4") || combined.Contains("iphone air"))
            return $"iphone/Air/iphone-air-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : "1")}.png";
        if (combined.Contains("iphone18,5") || combined.Contains("17e"))
            return $"iphone/SE/iphone-17e-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("pink") ? "6" : "1")}.png";
        if (combined.Contains("iphone17,5") || combined.Contains("16e"))
            return $"iphone/SE/iphone-16-e-{(c.Contains("silver") || c.Contains("white") ? "2" : "1")}.png";
        if (combined.Contains("iphone17,1") || combined.Contains("iphone17,2") || combined.Contains("16 pro"))
            return $"iphone/Pro/iphone-16-pro-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("natural") ? "4" : c.Contains("desert") || c.Contains("gold") ? "5" : "1")}.png";
        if (combined.Contains("iphone17,3") || combined.Contains("iphone17,4") || combined.Contains("iphone 16"))
            return $"iphone/Standard/iphone-16-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("blue") || c.Contains("ultramarine") ? "4" : c.Contains("teal") || c.Contains("green") ? "12" : c.Contains("pink") ? "18" : "1")}.png";
        if (combined.Contains("iphone16,1") || combined.Contains("iphone16,2") || combined.Contains("15 pro"))
            return $"iphone/Pro/iphone-15-pro-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("blue") ? "5" : c.Contains("natural") ? "9" : "1")}.png";
        if (combined.Contains("iphone15,4") || combined.Contains("iphone15,5") || combined.Contains("iphone 15"))
            return $"iphone/Standard/iphone-15-{(c.Contains("blue") ? "4" : c.Contains("green") ? "7" : c.Contains("yellow") ? "9" : c.Contains("pink") ? "18" : "1")}.png";
        if (combined.Contains("iphone15,2") || combined.Contains("iphone15,3") || combined.Contains("14 pro"))
            return $"iphone/Pro/iphone-14-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("purple") ? "17" : "1")}.png";
        if (combined.Contains("iphone14,7") || combined.Contains("iphone14,8") || combined.Contains("iphone 14"))
            return $"iphone/Standard/iphone-14-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "6" : c.Contains("yellow") ? "9" : c.Contains("purple") ? "17" : "1")}.png";
        if (combined.Contains("iphone14,2") || combined.Contains("iphone14,3") || combined.Contains("13 pro"))
            return $"iphone/Pro/iphone-13-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone14,4") || combined.Contains("13 mini"))
            return $"iphone/Mini/iphone-13-mini-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "4" : c.Contains("pink") ? "6" : c.Contains("red") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone14,5") || combined.Contains("iphone 13"))
            return $"iphone/Standard/iphone-13-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("blue") ? "4" : c.Contains("pink") ? "6" : c.Contains("red") ? "9" : c.Contains("green") ? "18" : "1")}.png";
        if (combined.Contains("iphone13,3") || combined.Contains("iphone13,4") || combined.Contains("12 pro"))
            return $"iphone/Pro/iphone-12-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "3" : c.Contains("blue") ? "9" : "1")}.png";
        if (combined.Contains("iphone13,1") || combined.Contains("12 mini"))
            return $"iphone/Mini/iphone-12-mini-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("green") ? "6" : c.Contains("blue") ? "9" : c.Contains("red") ? "11" : c.Contains("purple") ? "18" : "1")}.png";
        if (combined.Contains("iphone13,2") || combined.Contains("iphone 12"))
            return $"iphone/Standard/iphone-12-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("green") ? "6" : c.Contains("blue") ? "9" : c.Contains("red") ? "11" : c.Contains("purple") ? "18" : "1")}.png";
        if (combined.Contains("iphone12,3") || combined.Contains("iphone12,5") || combined.Contains("11 pro"))
            return $"iphone/Pro/iphone-11-pro-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "4" : c.Contains("green") ? "12" : "1")}.png";
        if (combined.Contains("iphone12,1") || combined.Contains("iphone 11"))
            return $"iphone/Standard/iphone-11-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("yellow") ? "6" : c.Contains("green") ? "7" : c.Contains("purple") ? "11" : c.Contains("red") ? "12" : "1")}.png";
        if (combined.Contains("iphone11,8") || combined.Contains("xr"))
            return $"iphone/Standard/iphone-xr-{(c.Contains("white") || c.Contains("silver") ? "2" : c.Contains("yellow") ? "6" : c.Contains("blue") ? "7" : c.Contains("coral") || c.Contains("orange") ? "8" : c.Contains("red") ? "9" : "1")}.png";
        if (combined.Contains("iphone11,2") || combined.Contains("iphone11,4") || combined.Contains("iphone11,6") || combined.Contains("xs"))
            return $"iphone/Pro/iphone-xs-{(c.Contains("silver") || c.Contains("white") ? "2" : c.Contains("gold") ? "4" : "1")}.png";
        if (combined.Contains("iphone10,3") || combined.Contains("iphone10,6") || combined.Contains("iphone x"))
            return $"iphone/Pro/iphone-x-{(c.Contains("silver") || c.Contains("white") ? "2" : "1")}.png";
        if (combined.Contains("se"))
            return $"iphone/SE/iphone-se3-{(c.Contains("silver") || c.Contains("white") || c.Contains("starlight") ? "2" : c.Contains("red") ? "6" : "1")}.png";
        return "iphone/Standard/iphone.png";
    }

    private static string ResolveIpadIconPath(AppleDeviceHardwareInfo hardware)
    {
        var combined = $"{hardware.ModelNumber} {hardware.Generation} {hardware.BoardName}".ToLowerInvariant();
        var c = hardware.Color.ToLowerInvariant();
        var isCellular = combined.Contains("cellular") || combined.Contains("wwan") || combined.Contains("3g");
        var conn = isCellular ? "wwan" : "wifi";

        if (combined.Contains("pro"))
        {
            if (combined.Contains("m5"))
                return combined.Contains("11-inch") || combined.Contains("11 inch")
                    ? $"ipad/Pro/ipad-pro-11-inch-m5-{(IsLightColor(c) ? "2" : "1")}.png"
                    : $"ipad/Pro/ipad-pro-13-inch-m5-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("m4"))
                return $"ipad/Pro/ipad-pro-m4-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("10.5"))
                return $"ipad/Pro/ipad-pro-10point5-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : c.Contains("rose") ? "4" : "1")}.png";
            if (combined.Contains("9.7"))
                return $"ipad/Pro/ipad-pro-9point7-{conn}-{(c.Contains("silver") ? "dadcdb" : c.Contains("gold") ? "e1ccb7" : c.Contains("rose") ? "e4c1b9" : "b9b7ba")}.png";
            if (HasModel(combined, "ipad6,7", "ipad6,8", "ipad7,1", "ipad7,2") ||
                (combined.Contains("12.9") && (combined.Contains("1st") || combined.Contains("2nd"))))
                return $"ipad/Pro/ipad-pro-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("11-inch") || combined.Contains("11 inch") ||
                HasModel(combined, "ipad8,1", "ipad8,2", "ipad8,3", "ipad8,4", "ipad8,9", "ipad8,10",
                    "ipad13,4", "ipad13,5", "ipad13,6", "ipad13,7", "ipad14,3", "ipad14,4"))
                return $"ipad/Pro/ipad-pro-11-{(IsLightColor(c) ? "2" : "1")}.png";
            if (combined.Contains("12.9") ||
                HasModel(combined, "ipad8,5", "ipad8,6", "ipad8,7", "ipad8,8", "ipad8,11", "ipad8,12",
                    "ipad13,8", "ipad13,9", "ipad13,10", "ipad13,11", "ipad14,5", "ipad14,6"))
                return $"ipad/Pro/ipad-pro-12point9-{(IsLightColor(c) ? "2" : "1")}.png";

            return $"ipad/Pro/ipad-pro-m4-{(IsLightColor(c) ? "2" : "1")}.png";
        }

        if (combined.Contains("mini"))
        {
            if (combined.Contains("a17") || combined.Contains("ipad16,1") || combined.Contains("ipad16,2"))
                return $"ipad/Mini/ipad-mini-a17-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("6th") || combined.Contains("ipad14,1") || combined.Contains("ipad14,2"))
                return $"ipad/Mini/ipad-mini6-{(c.Contains("starlight") || c.Contains("silver") ? "3" : c.Contains("purple") ? "6" : c.Contains("pink") ? "7" : "1")}.png";
            if (combined.Contains("5th") || combined.Contains("ipad11,1") || combined.Contains("ipad11,2"))
                return $"ipad/Mini/ipad-mini5-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
            if (combined.Contains("mini 4") || combined.Contains("ipad5,1") || combined.Contains("ipad5,2"))
                return $"ipad/Mini/ipad-mini4-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("mini 3") || combined.Contains("ipad4,7") || combined.Contains("ipad4,8") || combined.Contains("ipad4,9"))
                return $"ipad/Mini/ipad-mini3-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("mini 2") || combined.Contains("ipad4,4") || combined.Contains("ipad4,5") || combined.Contains("ipad4,6"))
                return $"ipad/Mini/ipad-mini2-{(c.Contains("silver") ? "d7d9d8" : "99989b")}.png";
            if (combined.Contains("1st") || combined.Contains("ipad2,5") || combined.Contains("ipad2,6") || combined.Contains("ipad2,7"))
                return $"ipad/Mini/ipad-mini-{(IsLightColor(c) ? "white" : "black")}-{(isCellular ? "3g" : "wifi")}.png";
            return "ipad/Mini/ipad-mini6-1.png";
        }

        if (combined.Contains("air"))
        {
            if (combined.Contains("m4"))
                return combined.Contains("13-inch")
                    ? $"ipad/Air/ipad-air-13-inch-m4-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png"
                    : $"ipad/Air/ipad-air-11-inch-m4-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("m3"))
                return $"ipad/Air/ipad-air-m3-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("m2"))
                return $"ipad/Air/ipad-air-m2-{(c.Contains("blue") ? "4" : c.Contains("purple") ? "6" : c.Contains("starlight") || c.Contains("silver") ? "7" : "1")}.png";
            if (combined.Contains("5th") || combined.Contains("ipad13,16") || combined.Contains("ipad13,17"))
                return $"ipad/Air/ipad-air5-{(c.Contains("starlight") || c.Contains("silver") ? "3" : c.Contains("pink") ? "4" : c.Contains("purple") ? "6" : c.Contains("blue") ? "7" : "1")}.png";
            if (combined.Contains("4th") || combined.Contains("ipad13,1") || combined.Contains("ipad13,2"))
                return $"ipad/Air/ipad-air4-{(c.Contains("silver") ? "2" : c.Contains("rose") ? "3" : c.Contains("green") ? "4" : c.Contains("blue") ? "5" : "1")}.png";
            if (combined.Contains("3rd") || combined.Contains("ipad11,3") || combined.Contains("ipad11,4"))
                return $"ipad/Air/ipad-air3-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
            if (combined.Contains("air 2") || combined.Contains("ipad5,3") || combined.Contains("ipad5,4"))
                return $"ipad/Air/ipad-air2-{conn}-{(c.Contains("silver") ? "d7d9d8" : c.Contains("gold") ? "e1ccb5" : "b4b5b9")}.png";
            if (combined.Contains("1st") || combined.Contains("ipad4,1") || combined.Contains("ipad4,2") || combined.Contains("ipad4,3"))
                return $"ipad/Air/ipad-air-{(c.Contains("silver") ? "d7d9d8" : "99989b")}.png";
            return "ipad/Air/ipad-air5-1.png";
        }

        if (combined.Contains("a16") || combined.Contains("ipad15,7") || combined.Contains("ipad15,8"))
            return $"ipad/Standard/ipad-a16-{(c.Contains("blue") ? "2" : c.Contains("pink") ? "3" : c.Contains("yellow") ? "4" : "1")}.png";
        if (combined.Contains("10th") || combined.Contains("ipad13,18") || combined.Contains("ipad13,19"))
            return $"ipad/Standard/ipad-10-{(c.Contains("blue") ? "2" : c.Contains("pink") ? "3" : c.Contains("yellow") ? "4" : "1")}.png";
        if (combined.Contains("9th") || combined.Contains("ipad12,1") || combined.Contains("ipad12,2"))
            return $"ipad/Standard/ipad-9-{conn}-{(c.Contains("silver") ? "2" : "1")}.png";
        if (combined.Contains("8th") || combined.Contains("ipad11,6") || combined.Contains("ipad11,7"))
            return $"ipad/Standard/ipad-8-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("7th") || combined.Contains("ipad7,11") || combined.Contains("ipad7,12"))
            return $"ipad/Standard/ipad-7-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("6th") || combined.Contains("ipad7,5") || combined.Contains("ipad7,6"))
            return $"ipad/Standard/ipad-6-{conn}-{(c.Contains("silver") ? "2" : c.Contains("gold") ? "3" : "1")}.png";
        if (combined.Contains("ipad 2") || combined.Contains("ipad2,1") || combined.Contains("ipad2,2") || combined.Contains("ipad2,3") || combined.Contains("ipad2,4"))
            return $"ipad/Standard/ipad-2-{(IsLightColor(c) ? "white" : "black")}.png";

        return "ipad/Standard/ipad.png";
    }

    private static bool IsLightColor(string colorLower) =>
        colorLower.Contains("silver") || colorLower.Contains("white") || colorLower.Contains("starlight");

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

    private static Dictionary<string, string> ParseKeyValueSysInfo(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return result;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0)
                result[key] = value;
        }
        return result;
    }

    private static Dictionary<string, string> ParsePlistDict(string? xml)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(xml)) return result;
        try
        {
            var doc = XDocument.Parse(xml);
            var dict = doc.Root?.Element("dict");
            if (dict is null) return result;
            string? pendingKey = null;
            foreach (var el in dict.Elements())
            {
                if (el.Name == "key")
                {
                    pendingKey = el.Value.Trim();
                }
                else if (pendingKey is not null)
                {
                    if (el.Name is { LocalName: "string" or "integer" })
                        result[pendingKey] = el.Value.Trim();
                    pendingKey = null;
                }
            }
        }
        catch { }
        return result;
    }

    private static string MapScsiRevisionToOsVersion(string deviceType, string generation, string? scsiRevision)
    {
        if (string.IsNullOrWhiteSpace(scsiRevision)) return string.Empty;
        var rev = scsiRevision.Trim();

        if (deviceType.Equals("iPod classic", StringComparison.OrdinalIgnoreCase))
        {
            if (generation.Contains("120 GB", StringComparison.OrdinalIgnoreCase) && rev == "1.62")
                return "2.0.1";
            if (generation.Contains("7th", StringComparison.OrdinalIgnoreCase) && rev == "1.62")
                return "2.0.4";
            if (generation.Contains("6th", StringComparison.OrdinalIgnoreCase) && rev == "1.62")
                return "1.1.2";
        }

        if (deviceType.Equals("iPod", StringComparison.OrdinalIgnoreCase) &&
            generation.Contains("5th", StringComparison.OrdinalIgnoreCase) && rev == "1.62")
            return "1.3";

        return string.Empty;
    }

    private static string ExtractGenerationNumber(string generation)
    {
        foreach (var ch in generation)
            if (char.IsDigit(ch)) return ch.ToString();
        return string.Empty;
    }

    private static string NormalizeIconColor(string color)
    {
        if (string.IsNullOrWhiteSpace(color)) return "Silver";
        if (color.Contains("Space", StringComparison.OrdinalIgnoreCase)) return "SpaceGray";
        if (color.Contains("Dark", StringComparison.OrdinalIgnoreCase) || color.Contains("Graphite", StringComparison.OrdinalIgnoreCase)) return "DarkGray";
        if (color.Contains("Black", StringComparison.OrdinalIgnoreCase)) return "Black";
        if (color.Contains("White", StringComparison.OrdinalIgnoreCase)) return "White";
        if (color.Contains("Blue", StringComparison.OrdinalIgnoreCase)) return "Blue";
        if (color.Contains("Green", StringComparison.OrdinalIgnoreCase)) return "Green";
        if (color.Contains("Pink", StringComparison.OrdinalIgnoreCase)) return "Pink";
        if (color.Contains("Purple", StringComparison.OrdinalIgnoreCase)) return "Purple";
        if (color.Contains("Red", StringComparison.OrdinalIgnoreCase)) return "Red";
        if (color.Contains("Orange", StringComparison.OrdinalIgnoreCase)) return "Orange";
        if (color.Contains("Yellow", StringComparison.OrdinalIgnoreCase)) return "Yellow";
        if (color.Contains("Gold", StringComparison.OrdinalIgnoreCase)) return "Gold";
        return "Silver";
    }

    private static string NormalizeModelNumber(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length >= 5 && (trimmed[0] == 'x' || trimmed[0] == 'X') && char.IsLetter(trimmed[1]))
            return "M" + trimmed[1..];
        return trimmed;
    }

    private static string FormatBuildId(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var text = raw.Trim();
        var parenStart = text.IndexOf('(');
        var parenEnd = text.IndexOf(')');
        if (parenStart >= 0 && parenEnd > parenStart + 1)
            return text[(parenStart + 1)..parenEnd].Trim();

        var hex = text;
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (hex.Length == 8 && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var val))
        {
            var major = (val >> 24) & 0xFF;
            var minor = (val >> 20) & 0x0F;
            var patch = (val >> 16) & 0x0F;
            if (major is > 0 and < 30)
                return $"{major}.{minor}.{patch}";
        }
        return text;
    }

    private static (string Type, string Generation, string Color) InferTypeGenerationAndColor(
        string modelNumber,
        string boardName,
        string? usbPid,
        string? serialNumber,
        string? usbUdid,
        string? name,
        string? model,
        string? sysInfoText)
    {
        var (serialType, serialGen, serialColor) = InferFromSerialSuffix(serialNumber);

        var m = modelNumber.ToUpperInvariant();
        if (m.StartsWith("MA444") || m.StartsWith("MA446") || m.StartsWith("MA448") || m.StartsWith("MA450"))
            return ("iPod", "5th generation (Video)", serialColor);
        if (m.StartsWith("MB029") || m.StartsWith("MB145") || m.StartsWith("MB147") || m.StartsWith("MB150") ||
            m.StartsWith("MB562") || m.StartsWith("MB565") || m.StartsWith("MC293") || m.StartsWith("MC297"))
            return ("iPod classic", m.StartsWith("MC") ? "6th/7th generation" : "6th generation", serialColor);
        if (m.StartsWith("MA004") || m.StartsWith("MA005") || m.StartsWith("MA099") || m.StartsWith("MA107"))
            return ("iPod nano", "1st generation", serialColor);
        if (m.StartsWith("MA477") || m.StartsWith("MA426") || m.StartsWith("MA428") || m.StartsWith("MA487") || m.StartsWith("MA489") || m.StartsWith("MA497"))
            return ("iPod nano", "2nd generation", serialColor);
        if (m.StartsWith("MA978") || m.StartsWith("MA980") || m.StartsWith("MB249") || m.StartsWith("MB253") || m.StartsWith("MB257") || m.StartsWith("MB261"))
            return ("iPod nano", "3rd generation", serialColor);
        if (m.StartsWith("MB598") || m.StartsWith("MB732") || m.StartsWith("MB735") || m.StartsWith("MB739") || m.StartsWith("MB754") || m.StartsWith("MB903") || m.StartsWith("MB905"))
            return ("iPod nano", "4th generation", serialColor);
        if (m.StartsWith("MC027") || m.StartsWith("MC031") || m.StartsWith("MC034") || m.StartsWith("MC037") || m.StartsWith("MC040") || m.StartsWith("MC043") || m.StartsWith("MC046") || m.StartsWith("MC049") || m.StartsWith("MC050"))
            return ("iPod nano", "5th generation", serialColor);
        if (m.StartsWith("MC525") || m.StartsWith("MC526") || m.StartsWith("MC688") || m.StartsWith("MC689") || m.StartsWith("MC690") || m.StartsWith("MC691") || m.StartsWith("MC692") || m.StartsWith("MC693") || m.StartsWith("MC694") || m.StartsWith("MC695"))
            return ("iPod nano", "6th generation", serialColor);
        if (m.StartsWith("MD475") || m.StartsWith("MD476") || m.StartsWith("MD477") || m.StartsWith("MD478") || m.StartsWith("MD479") || m.StartsWith("MD480") || m.StartsWith("MD481") || m.StartsWith("MKMV2") || m.StartsWith("MKMX2"))
            return ("iPod nano", "7th generation", serialColor);
        if (m.StartsWith("M9160") || m.StartsWith("M9434") || m.StartsWith("M9435") || m.StartsWith("M9436") || m.StartsWith("M9437") || m.StartsWith("M9800") || m.StartsWith("M9801") || m.StartsWith("M9802") || m.StartsWith("M9803") || m.StartsWith("M9804") || m.StartsWith("M9805") || m.StartsWith("M9806") || m.StartsWith("M9807"))
            return ("iPod mini", m.StartsWith("M98") ? "2nd generation" : "1st generation", serialColor);

        if (!string.IsNullOrEmpty(serialType))
            return (serialType, serialGen, serialColor);

        var detectedType = DetectDeviceType(name, $"{model} {boardName} {modelNumber}", sysInfoText, usbPid);
        var productGen = InferFromProductType(modelNumber);
        if (!string.IsNullOrEmpty(productGen))
            return (detectedType, productGen, serialColor);

        var (udidGen, udidColor) = InferFromUdid(serialNumber, detectedType);
        if (string.IsNullOrEmpty(udidGen))
            (udidGen, udidColor) = InferFromUdid(usbUdid, detectedType);
        if (!string.IsNullOrEmpty(udidGen))
            return (detectedType, udidGen, FirstNonEmpty(serialColor, udidColor));

        var (pidType, pidGen) = InferFromUsbPid(usbPid);
        if (!string.IsNullOrEmpty(pidType))
            return (pidType, pidGen, serialColor);

        var fallbackGen = !string.IsNullOrWhiteSpace(model) && !model.Equals("Apple iPod USB Device", StringComparison.OrdinalIgnoreCase) &&
                          !model.Equals("Apple iPhone", StringComparison.OrdinalIgnoreCase) && !model.Equals("Apple iPad", StringComparison.OrdinalIgnoreCase)
            ? model
            : string.Empty;

        return (detectedType, fallbackGen, serialColor);
    }

    private static (string Generation, string Color) InferFromUdid(string? serialOrUdid, string deviceType)
    {
        if (string.IsNullOrWhiteSpace(serialOrUdid)) return (string.Empty, string.Empty);
        var clean = serialOrUdid.Replace("-", string.Empty).Trim().ToUpperInvariant();
        if (clean.Length < 20) return (string.Empty, string.Empty);

        // Modern Apple Silicon UDIDs begin with an 8-hex-digit chip ID (e.g. 00008130 = A17 Pro).
        var chip = clean[..8];
        if (deviceType.Equals("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return chip switch
            {
                "00008160" => ("iPhone Duo", string.Empty),
                "00008150" => ("iPhone 16 Pro", string.Empty),
                "00008140" => ("iPhone 16", string.Empty),
                "00008130" => ("iPhone 15 Pro", string.Empty),
                "00008120" => ("iPhone 14 Pro / iPhone 15", string.Empty),
                "00008110" => ("iPhone 13 / iPhone 14", string.Empty),
                "00008101" => ("iPhone 12", string.Empty),
                "00008030" => ("iPhone 11", string.Empty),
                "00008020" => ("iPhone XS / XR", string.Empty),
                "00008015" => ("iPhone X / 8", string.Empty),
                "00008010" => ("iPhone 7", string.Empty),
                _ => (string.Empty, string.Empty),
            };
        }

        if (deviceType.Equals("iPad", StringComparison.OrdinalIgnoreCase))
        {
            return chip switch
            {
                "00008132" => ("iPad Pro (M4)", string.Empty),
                "00008112" => ("iPad Air / Pro (M2)", string.Empty),
                "00008103" => ("iPad Air / Pro (M1)", string.Empty),
                "00008101" => ("iPad Air (4th generation)", string.Empty),
                "00008027" => ("iPad Pro (3rd/4th generation)", string.Empty),
                _ => (string.Empty, string.Empty),
            };
        }

        if (deviceType.Equals("iPod touch", StringComparison.OrdinalIgnoreCase) && chip == "00008010")
            return ("7th generation", string.Empty);

        return (string.Empty, string.Empty);
    }

    private static string InferFromProductType(string modelNumber)
    {
        return modelNumber.Trim().ToLowerInvariant() switch
        {
            // iPhone
            "iphone19,4" => "iPhone Duo",
            "iphone18,1" => "iPhone 17 Pro",
            "iphone18,2" => "iPhone 17 Pro Max",
            "iphone18,3" => "iPhone 17",
            "iphone18,4" => "iPhone Air",
            "iphone18,5" => "iPhone 17e",
            "iphone17,1" => "iPhone 16 Pro",
            "iphone17,2" => "iPhone 16 Pro Max",
            "iphone17,3" => "iPhone 16",
            "iphone17,4" => "iPhone 16 Plus",
            "iphone17,5" => "iPhone 16e",
            "iphone16,1" => "iPhone 15 Pro",
            "iphone16,2" => "iPhone 15 Pro Max",
            "iphone15,4" => "iPhone 15",
            "iphone15,5" => "iPhone 15 Plus",
            "iphone15,2" => "iPhone 14 Pro",
            "iphone15,3" => "iPhone 14 Pro Max",
            "iphone14,7" => "iPhone 14",
            "iphone14,8" => "iPhone 14 Plus",
            "iphone14,6" => "iPhone SE (3rd generation)",
            "iphone14,2" => "iPhone 13 Pro",
            "iphone14,3" => "iPhone 13 Pro Max",
            "iphone14,4" => "iPhone 13 mini",
            "iphone14,5" => "iPhone 13",
            "iphone13,3" => "iPhone 12 Pro",
            "iphone13,4" => "iPhone 12 Pro Max",
            "iphone13,1" => "iPhone 12 mini",
            "iphone13,2" => "iPhone 12",
            "iphone12,8" => "iPhone SE (2nd generation)",
            "iphone12,3" => "iPhone 11 Pro",
            "iphone12,5" => "iPhone 11 Pro Max",
            "iphone12,1" => "iPhone 11",
            "iphone11,8" => "iPhone XR",
            "iphone11,2" => "iPhone XS",
            "iphone11,4" or "iphone11,6" => "iPhone XS Max",
            "iphone10,3" or "iphone10,6" => "iPhone X",
            "iphone10,1" or "iphone10,4" => "iPhone 8",
            "iphone10,2" or "iphone10,5" => "iPhone 8 Plus",
            "iphone9,1" or "iphone9,3" => "iPhone 7",
            "iphone9,2" or "iphone9,4" => "iPhone 7 Plus",
            "iphone8,4" => "iPhone SE (1st generation)",
            "iphone8,1" => "iPhone 6s",
            "iphone8,2" => "iPhone 6s Plus",
            "iphone7,2" => "iPhone 6",
            "iphone7,1" => "iPhone 6 Plus",

            // iPad (Standard)
            "ipad1,1" => "iPad (1st generation) (Wi-Fi)",
            "ipad1,2" => "iPad (1st generation) (Wi-Fi + Cellular)",
            "ipad2,1" or "ipad2,4" => "iPad 2 (Wi-Fi)",
            "ipad2,2" or "ipad2,3" => "iPad 2 (Wi-Fi + Cellular)",
            "ipad3,1" => "iPad (3rd generation) (Wi-Fi)",
            "ipad3,2" or "ipad3,3" => "iPad (3rd generation) (Wi-Fi + Cellular)",
            "ipad3,4" => "iPad (4th generation) (Wi-Fi)",
            "ipad3,5" or "ipad3,6" => "iPad (4th generation) (Wi-Fi + Cellular)",
            "ipad6,11" => "iPad (5th generation) (Wi-Fi)",
            "ipad6,12" => "iPad (5th generation) (Wi-Fi + Cellular)",
            "ipad7,5" => "iPad (6th generation) (Wi-Fi)",
            "ipad7,6" => "iPad (6th generation) (Wi-Fi + Cellular)",
            "ipad7,11" => "iPad (7th generation) (Wi-Fi)",
            "ipad7,12" => "iPad (7th generation) (Wi-Fi + Cellular)",
            "ipad11,6" => "iPad (8th generation) (Wi-Fi)",
            "ipad11,7" => "iPad (8th generation) (Wi-Fi + Cellular)",
            "ipad12,1" => "iPad (9th generation) (Wi-Fi)",
            "ipad12,2" => "iPad (9th generation) (Wi-Fi + Cellular)",
            "ipad13,18" => "iPad (10th generation) (Wi-Fi)",
            "ipad13,19" => "iPad (10th generation) (Wi-Fi + Cellular)",
            "ipad15,7" => "iPad (A16) (Wi-Fi)",
            "ipad15,8" => "iPad (A16) (Wi-Fi + Cellular)",

            // iPad mini
            "ipad2,5" => "iPad mini (1st generation) (Wi-Fi)",
            "ipad2,6" or "ipad2,7" => "iPad mini (1st generation) (Wi-Fi + Cellular)",
            "ipad4,4" => "iPad mini 2 (Wi-Fi)",
            "ipad4,5" or "ipad4,6" => "iPad mini 2 (Wi-Fi + Cellular)",
            "ipad4,7" => "iPad mini 3 (Wi-Fi)",
            "ipad4,8" or "ipad4,9" => "iPad mini 3 (Wi-Fi + Cellular)",
            "ipad5,1" => "iPad mini 4 (Wi-Fi)",
            "ipad5,2" => "iPad mini 4 (Wi-Fi + Cellular)",
            "ipad11,1" => "iPad mini (5th generation) (Wi-Fi)",
            "ipad11,2" => "iPad mini (5th generation) (Wi-Fi + Cellular)",
            "ipad14,1" => "iPad mini (6th generation) (Wi-Fi)",
            "ipad14,2" => "iPad mini (6th generation) (Wi-Fi + Cellular)",
            "ipad16,1" => "iPad mini (A17 Pro) (Wi-Fi)",
            "ipad16,2" => "iPad mini (A17 Pro) (Wi-Fi + Cellular)",

            // iPad Air
            "ipad4,1" => "iPad Air (1st generation) (Wi-Fi)",
            "ipad4,2" or "ipad4,3" => "iPad Air (1st generation) (Wi-Fi + Cellular)",
            "ipad5,3" => "iPad Air 2 (Wi-Fi)",
            "ipad5,4" => "iPad Air 2 (Wi-Fi + Cellular)",
            "ipad11,3" => "iPad Air (3rd generation) (Wi-Fi)",
            "ipad11,4" => "iPad Air (3rd generation) (Wi-Fi + Cellular)",
            "ipad13,1" => "iPad Air (4th generation) (Wi-Fi)",
            "ipad13,2" => "iPad Air (4th generation) (Wi-Fi + Cellular)",
            "ipad13,16" => "iPad Air (5th generation) (Wi-Fi)",
            "ipad13,17" => "iPad Air (5th generation) (Wi-Fi + Cellular)",
            "ipad14,8" => "iPad Air 11-inch (M2) (Wi-Fi)",
            "ipad14,9" => "iPad Air 11-inch (M2) (Wi-Fi + Cellular)",
            "ipad14,10" => "iPad Air 13-inch (M2) (Wi-Fi)",
            "ipad14,11" => "iPad Air 13-inch (M2) (Wi-Fi + Cellular)",
            "ipad15,3" => "iPad Air 11-inch (M3) (Wi-Fi)",
            "ipad15,4" => "iPad Air 11-inch (M3) (Wi-Fi + Cellular)",
            "ipad15,5" => "iPad Air 13-inch (M3) (Wi-Fi)",
            "ipad15,6" => "iPad Air 13-inch (M3) (Wi-Fi + Cellular)",
            "ipad16,8" => "iPad Air 11-inch (M4) (Wi-Fi)",
            "ipad16,9" => "iPad Air 11-inch (M4) (Wi-Fi + Cellular)",
            "ipad16,10" => "iPad Air 13-inch (M4) (Wi-Fi)",
            "ipad16,11" => "iPad Air 13-inch (M4) (Wi-Fi + Cellular)",

            // iPad Pro
            "ipad6,7" => "iPad Pro 12.9-inch (1st generation) (Wi-Fi)",
            "ipad6,8" => "iPad Pro 12.9-inch (1st generation) (Wi-Fi + Cellular)",
            "ipad6,3" => "iPad Pro 9.7-inch (Wi-Fi)",
            "ipad6,4" => "iPad Pro 9.7-inch (Wi-Fi + Cellular)",
            "ipad7,1" => "iPad Pro 12.9-inch (2nd generation) (Wi-Fi)",
            "ipad7,2" => "iPad Pro 12.9-inch (2nd generation) (Wi-Fi + Cellular)",
            "ipad7,3" => "iPad Pro 10.5-inch (Wi-Fi)",
            "ipad7,4" => "iPad Pro 10.5-inch (Wi-Fi + Cellular)",
            "ipad8,1" or "ipad8,2" => "iPad Pro 11-inch (1st generation) (Wi-Fi)",
            "ipad8,3" or "ipad8,4" => "iPad Pro 11-inch (1st generation) (Wi-Fi + Cellular)",
            "ipad8,5" or "ipad8,6" => "iPad Pro 12.9-inch (3rd generation) (Wi-Fi)",
            "ipad8,7" or "ipad8,8" => "iPad Pro 12.9-inch (3rd generation) (Wi-Fi + Cellular)",
            "ipad8,9" => "iPad Pro 11-inch (2nd generation) (Wi-Fi)",
            "ipad8,10" => "iPad Pro 11-inch (2nd generation) (Wi-Fi + Cellular)",
            "ipad8,11" => "iPad Pro 12.9-inch (4th generation) (Wi-Fi)",
            "ipad8,12" => "iPad Pro 12.9-inch (4th generation) (Wi-Fi + Cellular)",
            "ipad13,4" or "ipad13,5" => "iPad Pro 11-inch (3rd generation) (Wi-Fi)",
            "ipad13,6" or "ipad13,7" => "iPad Pro 11-inch (3rd generation) (Wi-Fi + Cellular)",
            "ipad13,8" or "ipad13,9" => "iPad Pro 12.9-inch (5th generation) (Wi-Fi)",
            "ipad13,10" or "ipad13,11" => "iPad Pro 12.9-inch (5th generation) (Wi-Fi + Cellular)",
            "ipad14,3" => "iPad Pro 11-inch (4th generation) (Wi-Fi)",
            "ipad14,4" => "iPad Pro 11-inch (4th generation) (Wi-Fi + Cellular)",
            "ipad14,5" => "iPad Pro 12.9-inch (6th generation) (Wi-Fi)",
            "ipad14,6" => "iPad Pro 12.9-inch (6th generation) (Wi-Fi + Cellular)",
            "ipad16,3" => "iPad Pro 11-inch (M4) (Wi-Fi)",
            "ipad16,4" => "iPad Pro 11-inch (M4) (Wi-Fi + Cellular)",
            "ipad16,5" => "iPad Pro 13-inch (M4) (Wi-Fi)",
            "ipad16,6" => "iPad Pro 13-inch (M4) (Wi-Fi + Cellular)",
            "ipad17,1" => "iPad Pro 11-inch (M5) (Wi-Fi)",
            "ipad17,2" => "iPad Pro 11-inch (M5) (Wi-Fi + Cellular)",
            "ipad17,3" => "iPad Pro 13-inch (M5) (Wi-Fi)",
            "ipad17,4" => "iPad Pro 13-inch (M5) (Wi-Fi + Cellular)",

            // iPod touch
            "ipod9,1" => "7th generation",
            "ipod7,1" => "6th generation",
            "ipod5,1" => "5th generation",
            _ => string.Empty,
        };
    }

    private static string MapLockdownColor(string? rawColor, string modelNumber)
    {
        if (string.IsNullOrWhiteSpace(rawColor)) return string.Empty;
        var c = rawColor.Trim();
        var m = modelNumber.Trim().ToLowerInvariant();

        if (c.StartsWith('#'))
        {
            return c.ToLowerInvariant() switch
            {
                "#3b3b3c" or "#1c1c1e" or "#252627" or "#2b2b2b" or "#000000" => "Black",
                "#f5f4f7" or "#ffffff" or "#f5f5f5" => "White",
                "#d7d9d8" or "#dadcdb" or "#dcdede" or "#e3e4e5" => "Silver",
                "#b4b5b9" or "#99989b" or "#b9b7ba" or "#aeb1b8" or "#6b6a6d" => "Space Gray",
                "#e1ccb5" or "#e1ccb7" or "#d4c5b3" or "#e5bdb5" => "Gold",
                "#e4c1b9" or "#e6c7c2" => "Rose Gold",
                _ => c,
            };
        }

        if (m == "iphone19,4")
        {
            return c switch
            {
                "1" or "2" => "Silver",
                "9" => "Space Black",
                _ => c,
            };
        }

        if (m is "iphone16,1" or "iphone16,2")
        {
            return c switch
            {
                "1" => "Black Titanium",
                "2" => "White Titanium",
                "5" => "Blue Titanium",
                "9" => "Natural Titanium",
                _ => c,
            };
        }

        if (m is "iphone17,1" or "iphone17,2")
        {
            return c switch
            {
                "1" => "Black Titanium",
                "2" => "White Titanium",
                "4" => "Natural Titanium",
                "5" => "Desert Titanium",
                _ => c,
            };
        }

        if (m is "ipad16,3" or "ipad16,4" or "ipad16,5" or "ipad16,6" or "ipad17,1" or "ipad17,2" or "ipad17,3" or "ipad17,4")
        {
            return c switch
            {
                "1" => "Space Black",
                "2" => "Silver",
                _ => c,
            };
        }

        if (m is "ipad13,18" or "ipad13,19" or "ipad15,7" or "ipad15,8")
        {
            return c switch
            {
                "1" => "Silver",
                "2" => "Blue",
                "3" => "Pink",
                "4" => "Yellow",
                _ => c,
            };
        }

        if (m is "ipad13,1" or "ipad13,2")
        {
            return c switch
            {
                "1" => "Space Gray",
                "2" => "Silver",
                "3" => "Rose Gold",
                "4" => "Green",
                "5" => "Sky Blue",
                _ => c,
            };
        }

        if (m.StartsWith("ipad", StringComparison.Ordinal))
        {
            return c switch
            {
                "1" => "Space Gray",
                "2" => "Silver",
                "3" => "Gold",
                "4" => "Rose Gold",
                "6" => "Purple",
                "7" => "Blue",
                _ => c,
            };
        }

        return c switch
        {
            "1" => "Black",
            "2" => "Silver",
            "3" => "Gold",
            "4" => "Space Gray",
            "5" => "Blue",
            "6" => "Green",
            "7" => "Pink",
            "8" => "Purple",
            "9" => "Red",
            "10" => "Yellow",
            _ => c,
        };
    }

    private static (string Type, string Generation) InferFromUsbPid(string? usbPid)
    {
        if (string.IsNullOrWhiteSpace(usbPid)) return (string.Empty, string.Empty);
        return usbPid.Trim().ToUpperInvariant() switch
        {
            "1203" => ("iPod", "4th generation"),
            "1204" => ("iPod photo", "4th generation"),
            "1205" => ("iPod mini", string.Empty),
            "1209" => ("iPod", "5th generation (Video)"),
            "120A" => ("iPod nano", "1st generation"),
            "1260" => ("iPod nano", "2nd generation"),
            "1261" => ("iPod classic", string.Empty),
            "1262" => ("iPod nano", "3rd generation"),
            "1263" => ("iPod nano", "4th generation"),
            "1265" => ("iPod nano", "5th generation"),
            "1266" => ("iPod nano", "6th generation"),
            "1267" => ("iPod nano", "7th generation"),
            "1291" or "1293" or "1299" or "129E" or "12AA" => ("iPod touch", string.Empty),
            "1300" or "1301" or "1302" or "1303" => ("iPod shuffle", string.Empty),
            "1290" or "1292" or "1294" or "1297" or "129C" or "12A0" or "12A8" => ("iPhone", string.Empty),
            "129A" or "129F" or "12A2" or "12A3" or "12A4" or "12A5" or "12A6" or "12AB" => ("iPad", string.Empty),
            _ => (string.Empty, string.Empty),
        };
    }

    private static (string Type, string Generation, string Color) InferFromSerialSuffix(string? serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
            return (string.Empty, string.Empty, string.Empty);

        var clean = serialNumber.Trim().ToUpperInvariant();
        if (clean.Length == 12)
        {
            var s4 = clean[^4..];
            var match4 = s4 switch
            {
                // iPhone 11 / 12 / 13
                "N735" => ("iPhone", "iPhone 11", "Black"),
                "N736" => ("iPhone", "iPhone 11", "White"),
                "N737" => ("iPhone", "iPhone 11", "Green"),
                "N738" => ("iPhone", "iPhone 11", "Yellow"),
                "N739" => ("iPhone", "iPhone 11", "Purple"),
                "N73A" => ("iPhone", "iPhone 11", "Red"),
                "GRX7" => ("iPhone", "iPhone 11 Pro", "Space Gray"),
                "0D87" => ("iPhone", "iPhone 12", "Black"),
                "0D88" => ("iPhone", "iPhone 12", "White"),
                "0F0N" => ("iPhone", "iPhone 13", "Midnight"),
                // iPod touch 5G / 6G / 7G
                "F4JW" => ("iPod touch", "5th generation", "Silver"),
                "F4JX" => ("iPod touch", "5th generation", "Black"),
                "F4JY" => ("iPod touch", "5th generation", "Blue"),
                "F4K1" => ("iPod touch", "5th generation", "Red"),
                "G996" => ("iPod touch", "6th generation", "Space Gray"),
                "G997" => ("iPod touch", "6th generation", "Silver"),
                "L7G1" => ("iPod touch", "7th generation", "Space Gray"),
                "L7G3" => ("iPod touch", "7th generation", "Silver"),
                _ => (string.Empty, string.Empty, string.Empty),
            };
            if (!string.IsNullOrEmpty(match4.Item1)) return match4;
        }

        if (clean.Length < 3)
            return (string.Empty, string.Empty, string.Empty);

        var suffix = clean[^3..];
        return suffix switch
        {
            "YMV" => ("iPod classic", "6th generation (80 GB)", "Silver"),
            "YMX" => ("iPod classic", "6th generation (80 GB)", "Black"),
            "Y5N" => ("iPod classic", "6th generation (160 GB)", "Silver"),
            "YMU" => ("iPod classic", "6th generation (160 GB)", "Black"),
            "2C5" => ("iPod classic", "6th generation (120 GB)", "Silver"),
            "2C7" => ("iPod classic", "6th generation (120 GB)", "Black"),
            "9ZS" => ("iPod classic", "7th generation (160 GB)", "Silver"),
            "9ZU" => ("iPod classic", "7th generation (160 GB)", "Black"),
            "TXK" or "SZ9" => ("iPod", "5th generation (Video)", "White"),
            "TXL" or "SZB" => ("iPod", "5th generation (Video)", "Black"),
            "Y0P" => ("iPod nano", "3rd generation (4 GB)", "Silver"),
            "Y0R" => ("iPod nano", "3rd generation (8 GB)", "Silver"),
            "YXR" => ("iPod nano", "3rd generation (8 GB)", "Black"),
            "YXV" => ("iPod nano", "3rd generation (8 GB)", "Blue"),
            "YXX" => ("iPod nano", "3rd generation (8 GB)", "Green"),
            "YXW" => ("iPod nano", "3rd generation (8 GB)", "Red"),
            "3QS" => ("iPod nano", "4th generation (8 GB)", "Silver"),
            "3QT" => ("iPod nano", "4th generation (8 GB)", "Black"),
            "3QU" => ("iPod nano", "4th generation (8 GB)", "Purple"),
            "3R0" => ("iPod nano", "4th generation (8 GB)", "Blue"),
            "5B7" => ("iPod nano", "4th generation (16 GB)", "Silver"),
            "5B8" => ("iPod nano", "4th generation (16 GB)", "Black"),
            "5B9" => ("iPod nano", "4th generation (16 GB)", "Blue"),
            "71V" => ("iPod nano", "5th generation (8 GB)", "Silver"),
            "71Y" => ("iPod nano", "5th generation (8 GB)", "Black"),
            "721" => ("iPod nano", "5th generation (8 GB)", "Blue"),
            "726" => ("iPod nano", "5th generation (16 GB)", "Silver"),
            "CMN" => ("iPod nano", "6th generation (8 GB)", "Silver"),
            "DNM" => ("iPod nano", "6th generation (16 GB)", "Silver"),
            "DNP" => ("iPod nano", "6th generation (16 GB)", "Graphite"),
            "F0N" => ("iPod nano", "7th generation (16 GB)", "Slate"),
            "F0P" => ("iPod nano", "7th generation (16 GB)", "Silver"),
            "F0Q" => ("iPod nano", "7th generation (16 GB)", "Purple"),
            _ => (string.Empty, string.Empty, string.Empty),
        };
    }

    private static string InferColorFromModel(string modelNumber)
    {
        var m = modelNumber.ToUpperInvariant();
        if (m.StartsWith("MA444") || m.StartsWith("MA004") || m.StartsWith("MB029") || m.StartsWith("MB145") || m.StartsWith("MB562") || m.StartsWith("MC293"))
            return "Silver";
        if (m.StartsWith("MA446") || m.StartsWith("MA099") || m.StartsWith("MB147") || m.StartsWith("MB150") || m.StartsWith("MB565") || m.StartsWith("MC297"))
            return "Black";
        if (m.StartsWith("MC525") || m.StartsWith("MB598") || m.StartsWith("MA978"))
            return "Silver";
        if (m.StartsWith("MC688")) return "Graphite";
        if (m.StartsWith("MC689")) return "Blue";
        if (m.StartsWith("MC690")) return "Green";
        if (m.StartsWith("MC691")) return "Orange";
        if (m.StartsWith("MC692")) return "Pink";
        if (m.StartsWith("MC693")) return "Red";
        return string.Empty;
    }

    private static string GetDictValue(Dictionary<string, string> dict, string key) =>
        dict.TryGetValue(key, out var val) ? val : string.Empty;

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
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

    // Model identifiers are compared whole: "ipad8,11" is a different device from "ipad8,1".
    private static readonly char[] ModelSeparators = { ' ', '(', ')', ';', '\t' };

    private static bool HasModel(string combined, params string[] identifiers)
    {
        foreach (var token in combined.Split(ModelSeparators, StringSplitOptions.RemoveEmptyEntries))
            if (Array.IndexOf(identifiers, token) >= 0) return true;
        return false;
    }
}
