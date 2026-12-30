using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace Rise.DeviceSupport;

/// <summary>A file on a device that is no drive.</summary>
/// <param name="Id">What the device knows it by.</param>
internal sealed record AppleDeviceFile(string DeviceId, string Udid, string Id, string Name);

// An item has either a path or a device file.
internal sealed record AppleDeviceMediaItem(
    string Title,
    string Subtitle,
    string DurationText,
    string? FilePath,
    AppleDeviceFile? DeviceFile)
{
    internal static string TextOf(TimeSpan duration) =>
        duration.TotalSeconds < 1 ? string.Empty
        : duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss")
        : duration.ToString(@"m\:ss");
}

internal sealed record AppleDevicePhotoItem(
    string Name,
    string? FilePath,
    AppleDeviceFile? DeviceFile);

// An installed app. Its icon is fetched after the list is shown, so the row is told when it arrives.
internal sealed partial class AppleDeviceAppItem(string name, string bundleId, string version, bool sharesFiles) : ObservableObject
{
    public string Name { get; } = name;
    public string BundleId { get; } = bundleId;
    public string Version { get; } = version;
    // Whether the app shares its Documents folder with computers (iTunes File Sharing).
    public bool SharesFiles { get; } = sharesFiles;
    public Visibility FilesChevronVisibility => SharesFiles ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    public partial string? IconPath { get; set; }
}
