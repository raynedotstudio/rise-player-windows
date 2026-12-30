using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Player.Extensions;

namespace Rise.DeviceSupport;

internal sealed class DeviceHostBridge
{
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

    public Task OpenPathsAsync(string[] paths) =>
        host.Request("host.openPaths", DeviceJson.Element(new JsonObject { ["paths"] = DeviceJson.List(paths) }));

    public async Task OpenDeviceInExplorerAsync(MediaDeviceItemViewModel item)
    {
        try { await Core.ShowAsync(item.Id, string.IsNullOrWhiteSpace(item.RootPath) ? null : item.RootPath); }
        catch (Exception ex)
        {
            // A device was unplugged before the click, and no window opens.
            Debug.WriteLine($"Device could not be opened in Explorer: {ex.Message}");
        }
    }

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
    public MediaDeviceItemViewModel(MediaDeviceInfo info)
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
        About = info.About;
        Glyph = GlyphOf(info);
        IconBitmap = info.Picture is { } picture ? new BitmapImage(new Uri(picture)) : null;
    }

    public static string GlyphOf(MediaDeviceInfo info) => info.Kind switch
    {
        MediaDeviceKind.Phone => "\uE8EA",
        MediaDeviceKind.Camera => "\uE722",
        MediaDeviceKind.AudioRecorder => "\uE720",
        MediaDeviceKind.AppleDevice when info.About is { IsPad: true } => "\uE70A",
        MediaDeviceKind.AppleDevice when info.About is { IsIos: true } => "\uE8EA",
        MediaDeviceKind.AppleDevice or MediaDeviceKind.Zune or MediaDeviceKind.MediaPlayer => "\uEC4F",
        _ => "\uE88E",
    };

    public string Id { get; }
    public string Name { get; }
    public string Manufacturer { get; }
    public string Model { get; }
    public string? RootPath { get; }
    public ulong? TotalBytes { get; }
    public ulong? FreeBytes { get; }
    public MediaDeviceKind Kind { get; }
    public AppleDeviceHardwareInfo? Hardware { get; }
    public AppleDeviceKind? About { get; }
    public string KindLabel { get; }
    public string Subtitle { get; }
    public string StorageText { get; }
    public bool HasStorage { get; }
    public double StorageUsedPercent { get; }
    public string Glyph { get; }
    public BitmapImage? IconBitmap { get; }
    public bool HasImage => IconBitmap is not null;
    public Visibility GlyphVisibility => HasImage ? Visibility.Collapsed : Visibility.Visible;

    private static string FormatKindLabel(MediaDeviceInfo info) => info.About?.Model ?? FormatKind(info.Kind);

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
    private void Refresh()
    {
        IsScanning = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        service.Refresh();
    }

    public Task OpenDeviceInExplorerAsync(MediaDeviceItemViewModel item) => bridge.OpenDeviceInExplorerAsync(item);

    [RelayCommand]
    private Task OpenDeviceAsync(MediaDeviceItemViewModel? item)
    {
        if (item is null) return Task.CompletedTask;
        if (item.Kind == MediaDeviceKind.AppleDevice)
        {
            AppleDeviceRequested?.Invoke(this, item);
            return Task.CompletedTask;
        }
        return bridge.OpenDeviceInExplorerAsync(item);
    }

    [RelayCommand]
    private async Task EjectDeviceAsync(MediaDeviceItemViewModel? item)
    {
        if (item is null) return;
        if (await service.EjectDeviceAsync(item.Id))
            await bridge.ShowNoticeAsync(ResourceStrings.Get("Devices_SafeToDisconnect"), "\uF847");
    }

    private void OnServiceDevicesChanged(object? sender, EventArgs e) =>
        dispatcher.TryEnqueue(SyncDevices);

    private void SyncDevices()
    {
        var snapshot = service.GetDevices();
        Devices.Clear();
        foreach (var info in snapshot)
            Devices.Add(new MediaDeviceItemViewModel(info));

        IsScanning = false;
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(DeviceCountText));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
