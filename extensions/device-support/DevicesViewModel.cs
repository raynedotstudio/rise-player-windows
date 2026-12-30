using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Player.Extensions;
using Windows.Devices.Portable;

namespace Rise.DeviceSupport;

internal sealed class DeviceHostBridge
{
    private const string IconArchiveName = "device-icons.zip";

    // The device pictures ship once, in an archive at the package root beside the arch folders. In a development build
    // it is beside the DLL.
    private static readonly string? IconArchivePath = FindIconArchive();

    // Each picture's file name, with its place in the archive.
    private static readonly Lazy<Dictionary<string, string>> BundledIcons = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (IconArchivePath is null) return map;
        using var archive = ZipFile.OpenRead(IconArchivePath);
        foreach (var entry in archive.Entries)
            if (entry.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                map.TryAdd(entry.Name, entry.FullName);
        return map;
    });

    private static string? FindIconArchive()
    {
        var asmDir = Path.GetDirectoryName(typeof(DeviceHostBridge).Assembly.Location);
        if (string.IsNullOrEmpty(asmDir)) return null;
        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(asmDir, "..", "..", IconArchiveName)),
            Path.Combine(asmDir, IconArchiveName),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private readonly IExtensionHost host;
    private readonly string iconCacheDir;

    public string DataFolder => host.DataFolder;
    public string IconFolder => iconCacheDir;

    public DeviceCore Core { get; }

    public DeviceHostBridge(IExtensionHost host)
    {
        this.host = host;
        Core = new DeviceCore(host);
        iconCacheDir = Path.Combine(host.DataFolder, "icons");
        Directory.CreateDirectory(iconCacheDir);
    }

    public string ResolveIconPath(string? relativePath)
    {
        var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(relativePath) ? "iPodGeneric.png" : relativePath);
        if (!BundledIcons.Value.TryGetValue(fileName, out var entryName))
        {
            fileName = relativePath?.Contains("iphone", StringComparison.OrdinalIgnoreCase) == true ? "iphone.png"
                : relativePath?.Contains("ipad", StringComparison.OrdinalIgnoreCase) == true ? "ipad.png"
                : relativePath?.Contains("touch", StringComparison.OrdinalIgnoreCase) == true ? "ipod-touch.png"
                : "iPodGeneric.png";
            if (!BundledIcons.Value.TryGetValue(fileName, out entryName))
                return string.Empty;
        }

        var cached = Path.Combine(iconCacheDir, fileName);
        if (!File.Exists(cached))
        {
            // Written aside and moved into place, so an interrupted copy is not taken for the icon from then on.
            var partial = cached + ".part";
            try
            {
                using (var archive = ZipFile.OpenRead(IconArchivePath!))
                    archive.GetEntry(entryName)!.ExtractToFile(partial, overwrite: true);
                File.Move(partial, cached, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The device list is built on the UI thread, so a full disk must cost only the picture.
                Debug.WriteLine($"Device icon could not be cached: {ex.Message}");
                return string.Empty;
            }
        }
        return cached;
    }

    public BitmapImage? LoadIconBitmap(string? relativePath)
    {
        var path = ResolveIconPath(relativePath);
        return string.IsNullOrEmpty(path) ? null : new BitmapImage(new Uri(path));
    }

    public Task OpenPathsAsync(string[] paths) =>
        host.Request("host.openPaths", DeviceJson.Element(new JsonObject { ["paths"] = DeviceJson.List(paths) }));

    public Task QueuePathsAsync(string[] paths, int startIndex) =>
        host.Request("host.queuePaths", DeviceJson.Element(new JsonObject { ["paths"] = DeviceJson.List(paths), ["startIndex"] = startIndex }));

    public Task ShufflePathsAsync(string[] paths) =>
        host.Request("host.shufflePaths", DeviceJson.Element(new JsonObject { ["paths"] = DeviceJson.List(paths) }));

    public Task ClosePathsUnderRootAsync(string? rootPath) =>
        string.IsNullOrWhiteSpace(rootPath)
            ? Task.CompletedTask
            : host.Request("host.closePathsUnderRoot", DeviceJson.Element(new JsonObject { ["rootPath"] = rootPath }));

    public Task ShowNoticeAsync(string message, string glyph) =>
        host.Request("host.showNotice", DeviceJson.Element(new JsonObject { ["message"] = message, ["glyph"] = glyph }));

    // Asks the player to tint the window from an artwork image, as it does for an album page. Returns the page colour
    // to paint behind the hero, or null when the player has none (no colour in the image, or the page was left).
    public async Task<Windows.UI.Color?> ApplyArtworkPageColourAsync(string path)
    {
        var result = await host.Request("host.artworkPageColour", DeviceJson.Element(new JsonObject { ["path"] = path }));
        return result is { ValueKind: JsonValueKind.String } hex ? ParseHexColour(hex.GetString()) : null;
    }

    private static Windows.UI.Color? ParseHexColour(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb)
            ? Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : null;

    public void AttachView(string slot, object view) => host.AttachView(slot, view);

    public void Raise(string name) => host.Raise(name);
}

internal sealed class MediaDeviceItemViewModel
{
    public MediaDeviceItemViewModel(MediaDeviceInfo info, DeviceHostBridge bridge)
    {
        Id = info.Id;
        Name = info.Name;
        Manufacturer = info.Manufacturer;
        Model = info.Model;
        RootPath = info.RootPath;
        Kind = info.Kind;
        Hardware = info.Hardware;
        KindLabel = FormatKindLabel(info);
        Subtitle = string.IsNullOrWhiteSpace(info.Manufacturer) ||
                   info.Name.Contains(info.Manufacturer, StringComparison.OrdinalIgnoreCase)
            ? KindLabel
            : $"{info.Manufacturer} · {KindLabel}";
        StorageText = DeviceStorageText.Summarise(info.TotalBytes, info.FreeBytes);
        TotalBytes = info.TotalBytes;
        FreeBytes = info.FreeBytes;
        HasStorage = StorageText.Length > 0;
        StorageUsedPercent = info.TotalBytes is > 0 && info.FreeBytes is not null && info.FreeBytes <= info.TotalBytes
            ? Math.Clamp(100.0 * (info.TotalBytes.Value - info.FreeBytes.Value) / info.TotalBytes.Value, 0, 100)
            : 0;
        (Glyph, IconPath) = ResolveGlyphAndIconPath(info, bridge);
        IconBitmap = string.IsNullOrEmpty(IconPath) ? null : new BitmapImage(new Uri(IconPath));
    }

    public static (string Glyph, string IconPath) ResolveGlyphAndIconPath(MediaDeviceInfo info, DeviceHostBridge bridge)
    {
        var label = FormatKindLabel(info);

        var glyph = info.Kind switch
        {
            MediaDeviceKind.Phone => "\uE8EA",
            MediaDeviceKind.Camera => "\uE722",
            MediaDeviceKind.AudioRecorder => "\uE720",
            MediaDeviceKind.AppleDevice when label.Contains("iPad", StringComparison.OrdinalIgnoreCase) => "\uE70A",
            MediaDeviceKind.AppleDevice when label.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || label.Contains("touch", StringComparison.OrdinalIgnoreCase) => "\uE8EA",
            MediaDeviceKind.AppleDevice or MediaDeviceKind.Zune or MediaDeviceKind.MediaPlayer => "\uEC4F",
            _ => "\uE88E",
        };
        var iconPath = info.Kind == MediaDeviceKind.AppleDevice && info.Hardware is { IconPath.Length: > 0 } hardware
            ? bridge.ResolveIconPath(hardware.IconPath)
            : info.SystemIconPath ?? string.Empty;
        return (glyph, iconPath);
    }

    public string Id { get; }
    public string Name { get; }
    public string Manufacturer { get; }
    public string Model { get; }
    public string? RootPath { get; }
    public ulong? TotalBytes { get; }
    public ulong? FreeBytes { get; }
    public MediaDeviceKind Kind { get; }
    public AppleDeviceHardwareInfo? Hardware { get; }
    public string KindLabel { get; }
    public string Subtitle { get; }
    public string StorageText { get; }
    public bool HasStorage { get; }
    public double StorageUsedPercent { get; }
    public string Glyph { get; }
    public string IconPath { get; }
    public BitmapImage? IconBitmap { get; }
    public bool HasImage => IconBitmap is not null;
    public Visibility GlyphVisibility => HasImage ? Visibility.Collapsed : Visibility.Visible;

    // An Apple device goes by its generation when that names the product ("iPhone 15 Pro"), and by its type otherwise.
    private static string FormatKindLabel(MediaDeviceInfo info) =>
        info.Kind != MediaDeviceKind.AppleDevice || info.Hardware is not { } hardware ? FormatKind(info.Kind)
        : hardware.Generation.StartsWith(hardware.DeviceType, StringComparison.OrdinalIgnoreCase) ? hardware.Generation
        : hardware.DeviceType;

    private static string FormatKind(MediaDeviceKind kind) => kind switch
    {
        MediaDeviceKind.AppleDevice => ResourceStrings.Get("Devices_Kind_AppleDevice"),
        MediaDeviceKind.Zune => ResourceStrings.Get("Devices_Kind_Zune"),
        MediaDeviceKind.Phone => ResourceStrings.Get("Devices_Kind_Phone"),
        MediaDeviceKind.Camera => ResourceStrings.Get("Devices_Kind_Camera"),
        MediaDeviceKind.AudioRecorder => ResourceStrings.Get("Devices_Kind_AudioRecorder"),
        _ => ResourceStrings.Get("Devices_Kind_MediaPlayer"),
    };
}

internal sealed partial class DevicesViewModel : ObservableObject
{
    private readonly IMediaDeviceService service;
    private readonly DeviceHostBridge bridge;
    private readonly DispatcherQueue dispatcher;

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    public DevicesViewModel(IMediaDeviceService service, DeviceHostBridge bridge, DispatcherQueue dispatcher)
    {
        this.service = service;
        this.bridge = bridge;
        this.dispatcher = dispatcher;
        service.DevicesChanged += OnServiceDevicesChanged;
    }

    public ObservableCollection<MediaDeviceItemViewModel> Devices { get; } = new();

    public bool HasDevices => Devices.Count > 0;
    public bool IsEmpty => Devices.Count == 0;

    public string DeviceCountText => Devices.Count == 1
        ? ResourceStrings.Get("Devices_Count_One")
        : ResourceStrings.Format("Devices_Count_Many", Devices.Count);

    public event EventHandler? StateChanged;
    public event EventHandler<MediaDeviceItemViewModel>? AppleDeviceRequested;

    public void SyncNow() => SyncDevices();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsScanning = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        await service.RefreshAsync();
    }

    [RelayCommand]
    private Task OpenDeviceAsync(MediaDeviceItemViewModel? item)
    {
        if (item is null) return Task.CompletedTask;
        if (item.Kind == MediaDeviceKind.AppleDevice)
        {
            AppleDeviceRequested?.Invoke(this, item);
            return Task.CompletedTask;
        }
        return OpenDeviceInExplorerAsync(item);
    }

    [RelayCommand]
    private async Task EjectDeviceAsync(MediaDeviceItemViewModel? item)
    {
        if (item is null) return;
        if (await service.EjectDeviceAsync(item.Id, item.RootPath))
            await bridge.ShowNoticeAsync(ResourceStrings.Get("Devices_SafeToDisconnect"), "\uF847");
    }

    internal static async Task OpenDeviceInExplorerAsync(MediaDeviceItemViewModel? item)
    {
        if (item is null) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(item.RootPath))
            {
                await Windows.System.Launcher.LaunchFolderPathAsync(item.RootPath);
                return;
            }

            var folder = await Task.Run(() => StorageDevice.FromId(item.Id));
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            // Kept broad: a device unplugged before the click fails with any HRESULT, and no window opens.
            Debug.WriteLine($"Device could not be opened in Explorer: {ex.Message}");
        }
    }

    private void OnServiceDevicesChanged(object? sender, EventArgs e) =>
        dispatcher.TryEnqueue(SyncDevices);

    private void SyncDevices()
    {
        var snapshot = service.GetDevices();
        Devices.Clear();
        foreach (var info in snapshot)
            Devices.Add(new MediaDeviceItemViewModel(info, bridge));

        IsScanning = false;
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(DeviceCountText));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
