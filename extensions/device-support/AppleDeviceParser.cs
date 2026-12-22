using System;
using System.Collections.Generic;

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
public static partial class AppleDeviceParser
{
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
        var plist = ApplePlist.ParseFlatDict(sysInfoExtendedXml);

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

    private static string GetDictValue(Dictionary<string, string> dict, string key) =>
        dict.TryGetValue(key, out var val) ? val : string.Empty;

    internal static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return string.Empty;
    }
}
