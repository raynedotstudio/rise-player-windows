using System.Collections.Generic;
using System.Globalization;

namespace Rise.DeviceSupport;

public enum MediaDeviceKind
{
    MediaPlayer,
    AppleDevice,
    Zune,
    Phone,
    Camera,
    AudioRecorder,
}

public sealed record MediaDeviceProbe(
    string Id,
    string Name,
    string Manufacturer,
    string Model,
    IReadOnlyList<string> HardwareIds,
    IReadOnlyList<string> CompatibleIds,
    uint? WpdDeviceType = null,
    bool IsMassStorage = false,
    bool HasIpodControl = false);

public sealed record MediaDeviceInfo(
    string Id,
    string Name,
    string Manufacturer,
    string Model,
    MediaDeviceKind Kind,
    string? RootPath = null,
    ulong? TotalBytes = null,
    ulong? FreeBytes = null,
    AppleDeviceHardwareInfo? Hardware = null,
    string? IconRelativePath = null,
    string? SystemIconPath = null);

internal static class DeviceStorageText
{
    public static string Summarise(ulong? totalBytes, ulong? freeBytes)
    {
        if (totalBytes is null or 0) return string.Empty;
        var total = OfBytes(totalBytes.Value);
        if (freeBytes is null) return total;
        return $"{OfBytes(freeBytes.Value)} free of {total}";
    }

    public static string OfBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : $"{value.ToString("0.##", CultureInfo.CurrentCulture)} {units[unit]}";
    }
}
