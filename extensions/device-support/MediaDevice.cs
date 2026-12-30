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
    AppleDeviceKind? About = null,
    string? Picture = null);

/// <summary>What kind of Apple device it is.</summary>
/// <param name="Model">What it is, such as "iPhone 15 Pro".</param>
/// <param name="Family">"iPhone", "iPad" or "iPod". Empty for anything else.</param>
/// <param name="IsIos">An iPhone, iPad or iPod touch, and not an iPod with buttons.</param>
/// <param name="Platform">What its software is called. Empty for an iPod with buttons.</param>
public sealed record AppleDeviceKind(string Model, string Family, bool IsIos, bool IsPad, string Platform);

/// <summary>A device that was unplugged.</summary>
internal sealed record MediaDeviceGone(string Id, string? RootPath);

/// <summary>The devices at one moment.</summary>
/// <param name="Version">Goes up with every change.</param>
/// <param name="Gone">Those that were unplugged since the version that was asked about, but for ones that were ejected.</param>
internal sealed record MediaDevicesNow(ulong Version, IReadOnlyList<MediaDeviceInfo> Devices, IReadOnlyList<MediaDeviceGone> Gone);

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
