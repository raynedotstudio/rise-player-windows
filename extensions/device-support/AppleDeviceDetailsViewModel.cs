using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace Rise.DeviceSupport;

// A row of the General tab. The software version row toggles its build number when clicked, as in iOS Settings.
internal sealed record AppleDeviceDetailRow(string Label, string Value, bool IsSoftwareVersion = false);

// A slice of the storage bar and its legend entry.
internal sealed record AppleDeviceStorageSegment(
    string Label,
    string SizeText,
    double Weight,
    Color FillColor,
    bool IsFree)
{
    public string Tooltip => $"{Label}\n{SizeText}";
}

internal sealed partial class AppleDeviceDetailsViewModel : ObservableObject, IDisposable
{
    // A device reads one file after another, so asking for all pictures at once would only hold up threads.
    private readonly SemaphoreSlim pictureTurns = new(2);
    private readonly IMediaDeviceService service;
    private readonly DeviceHostBridge bridge;
    private readonly MediaDeviceItemViewModel device;
    private readonly DispatcherQueue? dispatcher;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? firmwareCts;
    private TaskCompletionSource firmwareEnded = new();
    private bool appIconsRequested;
    // Set once the page has been left, so a device that is ejected and then reported unplugged navigates back once.
    private bool hasLeft;

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial string DeviceName { get; set; }

    [ObservableProperty]
    public partial string DeviceType { get; set; }

    [ObservableProperty]
    public partial BitmapImage? DeviceIconBitmap { get; set; }

    // The device's own wallpaper, or a bundled one for its iOS version when it cannot be read. Null for iPods.
    [ObservableProperty]
    public partial string? WallpaperPath { get; set; }

    [ObservableProperty]
    public partial bool IsFirmwareBusy { get; set; }

    /// <summary>True once the device itself is being updated or restored, rather than its firmware downloaded.</summary>
    public bool IsRestoreRunning { get; private set; }

    /// <summary>The device this page shows.</summary>
    public string DeviceId => device.Id;

    [ObservableProperty]
    public partial bool IsFirmwareProgressIndeterminate { get; set; } = true;

    [ObservableProperty]
    public partial double FirmwareProgressPercent { get; set; }

    [ObservableProperty]
    public partial string FirmwareStatusText { get; set; } = string.Empty;

    public AppleDeviceDetailsViewModel(IMediaDeviceService service, DeviceHostBridge bridge, MediaDeviceItemViewModel device)
    {
        this.service = service;
        this.bridge = bridge;
        this.device = device;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        DeviceName = device.Name;
        StorageText = device.StorageText;
        DeviceType = device.About?.Model ?? (string.IsNullOrWhiteSpace(device.Model) ? device.Name : device.Model);
        DeviceIconBitmap = device.IconBitmap;
    }

    public string FallbackGlyph => device.Glyph;

    public IReadOnlyList<AppleDeviceMediaItem> MusicItems { get; private set; } = Array.Empty<AppleDeviceMediaItem>();
    public IReadOnlyList<AppleDeviceMediaItem> MovieItems { get; private set; } = Array.Empty<AppleDeviceMediaItem>();
    public IReadOnlyList<AppleDeviceMediaItem> TvShowItems { get; private set; } = Array.Empty<AppleDeviceMediaItem>();
    public IReadOnlyList<AppleDevicePhotoItem> PhotoItems { get; private set; } = Array.Empty<AppleDevicePhotoItem>();
    public IReadOnlyList<AppleDeviceAppItem> AppItems { get; private set; } = Array.Empty<AppleDeviceAppItem>();
    public ObservableCollection<AppleDeviceDetailRow> DetailItems { get; } = new();
    public IReadOnlyList<AppleDeviceStorageSegment> StorageSegments { get; private set; } = Array.Empty<AppleDeviceStorageSegment>();
    public bool HasStorage => StorageSegments.Count > 0 || device.HasStorage;
    public string StorageText { get; private set; }
    // "122.39 GB available of 254.89 GB", at the precision iTunes and Finder show.
    public string StorageSummary { get; private set; } = string.Empty;
    public string BatteryText { get; private set; } = string.Empty;
    public string BatteryGlyph { get; private set; } = "\uEBB5";
    public bool HasBattery => BatteryText.Length > 0;

    public bool HasMusic => MusicItems.Count > 0;
    public bool IsIosDevice => device.About?.IsIos ?? false;
    public string CurrentSoftwareVersion => device.Hardware?.SoftwareVersion ?? string.Empty;
    public string BuildVersion { get; private set; } = string.Empty;
    public bool ShowsBuildNumber { get; private set; }
    public bool HasBuildNumber => BuildVersion.Length > 0;

    // "iOS 27.3", or "iOS 27.3 (24D60)" once the version has been clicked. iPods show their bare firmware version.
    public string SoftwareVersionText
    {
        get
        {
            if (CurrentSoftwareVersion.Length == 0) return string.Empty;
            var platform = device.About is { Platform.Length: > 0 } about ? about.Platform + " " : string.Empty;
            var build = ShowsBuildNumber && HasBuildNumber ? $" ({BuildVersion})" : string.Empty;
            return $"{platform}{CurrentSoftwareVersion}{build}";
        }
    }

    public void ToggleBuildNumber()
    {
        if (!HasBuildNumber) return;
        ShowsBuildNumber = !ShowsBuildNumber;
        var index = DetailItems.ToList().FindIndex(row => row.IsSoftwareVersion);
        if (index >= 0)
            DetailItems[index] = DetailItems[index] with { Value = SoftwareVersionText };
        RaiseStateChanged();
    }

    public string ProductType => device.Hardware?.ModelNumber ?? string.Empty;

    public string RestoreButtonLabel =>
        ResourceStrings.Format("AppleDevice_RestoreFormat", device.About is { Family.Length: > 0 } about ? about.Family : "Device");

    public event EventHandler? StateChanged;
    public event EventHandler? Ejected;
    public event EventHandler? Disconnected;

    // Runs each time the page is shown. Dispose undoes it each time the page is left.
    public async Task LoadAsync()
    {
        hasLeft = false;
        service.DeviceRemoved -= OnServiceDeviceRemoved;
        service.DeviceRemoved += OnServiceDeviceRemoved;

        if (service.GetDevice(device.Id) is null)
        {
            IsLoading = false;
            RaiseStateChanged();
            RaiseDisconnected();
            return;
        }

        CancelLoad();
        // Held locally: a later load or Dispose replaces the field while this one is still running.
        var cts = loadCts = new CancellationTokenSource();
        try
        {
            IsLoading = true;
            RaiseStateChanged();
            var details = await service.ReadDetailsAsync(device.Id);
            if (cts.IsCancellationRequested) return;
            if (details is null)
            {
                RaiseDisconnected();
                return;
            }

            Show(details);
        }
        catch (Exception ex)
        {
            // Kept broad: a device unplugged mid-load fails anywhere, and the page then shows its empty states.
            Debug.WriteLine($"Device details could not be loaded: {ex}");
        }
        finally
        {
            // A load that was replaced must not end the loading state of the one that replaced it.
            if (!cts.IsCancellationRequested)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(HasMusic));
                RaiseStateChanged();
            }
        }
    }

    private void CancelLoad()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    private void Show(AppleDeviceDetails details)
    {
        if (!string.IsNullOrWhiteSpace(details.Name))
            DeviceName = details.Name;
        BuildVersion = details.Build;
        WallpaperPath = details.Wallpaper;

        MusicItems = MediaOf(details.Music);
        MovieItems = MediaOf(details.Movies);
        TvShowItems = MediaOf(details.TvShows);
        PhotoItems = details.Photos.Select(photo => new AppleDevicePhotoItem(photo.Title, photo.Path, FileOf(photo))).ToList();
        AppItems = details.Apps.Select(app => new AppleDeviceAppItem(app.Name, app.BundleId, app.Version, app.SharesFiles)).ToList();
        appIconsRequested = false;
        StorageSegments = details.Storage.Select(SegmentOf).ToList();
        if (details.Space is { } space)
        {
            StorageText = DeviceStorageText.Summarise((ulong)space.Total, (ulong)space.Free);
            StorageSummary = ResourceStrings.Format("AppleDevice_StorageAvailableFormat", FormatBytes(space.Free), FormatBytes(space.Total));
        }
        else
        {
            StorageSummary = StorageText;
        }
        UpdateBattery(details.Battery);
        BuildDetailRows();
    }

    private List<AppleDeviceMediaItem> MediaOf(IReadOnlyList<AppleDeviceItem> items) => items.Select(item =>
        new AppleDeviceMediaItem(item.Title, item.Subtitle, AppleDeviceMediaItem.TextOf(TimeSpan.FromMilliseconds(item.DurationMs)), item.Path, FileOf(item))).ToList();

    private AppleDeviceFile? FileOf(AppleDeviceItem item) =>
        item.Id is { } id ? new(device.Id, device.Hardware?.Udid ?? string.Empty, id, item.Name) : null;

    // Fetches the apps' icons a few at a time once the Apps tab is shown. Those kept from before need no device.
    public async Task LoadAppIconsAsync()
    {
        const int atOnce = 12;
        if (appIconsRequested || AppItems.Count == 0) return;
        appIconsRequested = true;

        var folder = Path.Combine(bridge.DataFolder, "appicons");
        var udid = device.Hardware?.Udid;
        var token = loadCts?.Token ?? CancellationToken.None;
        try
        {
            foreach (var apps in AppItems.Chunk(atOnce))
            {
                var icons = await bridge.Core.ReadAppIconsAsync(udid, apps.Select(app => app.BundleId), folder);
                // The page was left. The rest are fetched on the next visit.
                if (token.IsCancellationRequested) return;
                foreach (var app in apps)
                    if (icons.TryGetValue(app.BundleId, out var icon)) app.IconPath = icon;
            }
        }
        catch (Exception ex)
        {
            // Icons are decoration: a full disk leaves the placeholders.
            Debug.WriteLine($"App icons could not be read: {ex.Message}");
        }
    }

    // A browser for an app's shared Documents folder, as iTunes File Sharing shows it.
    public AppleAppFilesViewModel CreateAppFiles(AppleDeviceAppItem app) => new(device.Hardware?.Udid, app, bridge);

    // Tints the window from the wallpaper and returns the colour for the page behind it.
    public Task<Color?> ApplyWallpaperPageColourAsync() =>
        WallpaperPath is { } path ? bridge.ApplyArtworkPageColourAsync(path) : Task.FromResult<Color?>(null);

    public async Task<bool> RenameDeviceAsync(string newName)
    {
        var trimmed = newName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || string.Equals(trimmed, DeviceName, StringComparison.Ordinal))
            return false;

        var ok = await service.RenameDeviceAsync(device.Id, trimmed);
        if (ok)
        {
            DeviceName = trimmed;
            RaiseStateChanged();
            await bridge.ShowNoticeAsync(ResourceStrings.Format("AppleDevice_RenamedFormat", trimmed), "\uE8AC");
            return true;
        }

        await bridge.ShowNoticeAsync(ResourceStrings.Get("AppleDevice_RenameFailed"), "\uE783");
        return false;
    }

    private void OnServiceDeviceRemoved(object? sender, MediaDeviceGone removed)
    {
        if (!string.Equals(removed.Id, device.Id, StringComparison.OrdinalIgnoreCase)) return;
        RunOnUi(() =>
        {
            // An update or restore restarts the device into recovery mode, which looks like it was unplugged. Leaving
            // the page then would stop the restore half-way.
            if (!IsFirmwareBusy) LeaveOnce(Disconnected);
        });
    }

    private void RaiseDisconnected() => RunOnUi(() => LeaveOnce(Disconnected));

    // On the UI thread only, which is what guards hasLeft.
    private void LeaveOnce(EventHandler? reason)
    {
        if (hasLeft) return;
        hasLeft = true;
        reason?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseStateChanged() => RunOnUi(() => StateChanged?.Invoke(this, EventArgs.Empty));

    private void RunOnUi(Action action)
    {
        if (dispatcher is null || dispatcher.HasThreadAccess) action();
        else dispatcher.TryEnqueue(() => action());
    }

    private string[] MusicPaths() =>
        MusicItems.Select(item => item.FilePath).OfType<string>().Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();

    [RelayCommand]
    private async Task PlayAllMusicAsync()
    {
        var paths = MusicPaths();
        if (paths.Length > 0) await bridge.QueuePathsAsync(paths, 0);
    }

    [RelayCommand]
    private async Task ShuffleMusicAsync()
    {
        var paths = MusicPaths();
        if (paths.Length > 0) await bridge.ShufflePathsAsync(paths);
    }

    [RelayCommand]
    private async Task OpenMediaItemAsync(AppleDeviceMediaItem? item)
    {
        if (item is null) return;
        if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            if (MusicItems.Contains(item))
            {
                var paths = MusicPaths();
                var index = Array.IndexOf(paths, item.FilePath);
                if (index >= 0)
                {
                    await bridge.QueuePathsAsync(paths, index);
                    return;
                }
            }

            await bridge.OpenPathsAsync([item.FilePath]);
            return;
        }

        if (item.DeviceFile is { } file)
            await LaunchAsync(() => bridge.Core.OpenFileAsync(file));
    }

    // Opens a file in its default app. A device unplugged meanwhile fails in many ways, and nothing opens.
    private static async Task LaunchAsync(Func<Task> open)
    {
        try
        {
            await open();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Device file could not be opened: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenPhotoAsync(AppleDevicePhotoItem? photo)
    {
        if (photo?.DeviceFile is { } file)
            await LaunchAsync(() => bridge.Core.OpenFileAsync(file));
        else if (photo?.FilePath is { } path)
            await LaunchAsync(() => bridge.Core.OpenFileAsync(path));
    }

    /// <summary>A picture of a photo that is only on the device. Null when it cannot be read, or is no longer wanted.</summary>
    internal async Task<byte[]?> ReadPictureAsync(AppleDeviceFile file, Func<bool> isWanted)
    {
        await pictureTurns.WaitAsync();
        try { return isWanted() ? await bridge.Core.ReadPictureAsync(file) : null; }
        finally { pictureTurns.Release(); }
    }

    [RelayCommand]
    private Task OpenInExplorerAsync() => bridge.OpenDeviceInExplorerAsync(device);

    [RelayCommand]
    private async Task EjectAsync()
    {
        if (await service.EjectDeviceAsync(device.Id))
        {
            await bridge.ShowNoticeAsync(ResourceStrings.Get("Devices_SafeToDisconnect"), "\uF847");
            LeaveOnce(Ejected);
        }
    }

    public async Task<AppleFirmwareUpdateInfo?> CheckForUpdatesAsync()
    {
        if (IsFirmwareBusy) return null;
        var ct = BeginFirmwareOperation("Checking for software updates...", indeterminate: true);
        try
        {
            var update = await bridge.Core.FindFirmwareAsync(ProductType, CurrentSoftwareVersion).WaitAsync(ct);
            if (update is null)
                await bridge.ShowNoticeAsync("Update check failed: no software was found for this device.", "\uE783");
            return update;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            await bridge.ShowNoticeAsync($"Update check failed: {ex.Message}", "\uE783");
            return null;
        }
        finally
        {
            EndFirmwareOperation();
        }
    }

    public async Task DownloadAndUpdateAsync(AppleFirmwareUpdateInfo updateInfo)
    {
        if (IsFirmwareBusy) return;
        var ct = BeginFirmwareOperation($"Preparing download for {updateInfo.LatestVersion}...", indeterminate: false);
        try
        {
            var update = new AppleFirmwareDownload(updateInfo.DownloadUrl, Path.Combine(bridge.DataFolder, "firmware"),
                ProductType, updateInfo.LatestVersion, updateInfo.BuildId);
            await RunFirmwareCoreAsync(null, eraseRestore: false, update, ct);
        }
        catch (OperationCanceledException)
        {
            await bridge.ShowNoticeAsync("Firmware update cancelled.", "\uE711");
        }
        catch (Exception ex)
        {
            await bridge.ShowNoticeAsync($"Firmware update failed: {ex.Message}", "\uE783");
        }
        finally
        {
            EndFirmwareOperation();
        }
    }

    public async Task RunFirmwareAsync(string? ipswPath, bool eraseRestore)
    {
        if (IsFirmwareBusy) return;
        var label = eraseRestore ? "Restoring device..." : "Updating device...";
        var ct = BeginFirmwareOperation(label, indeterminate: true);
        try
        {
            await RunFirmwareCoreAsync(ipswPath, eraseRestore, null, ct);
        }
        catch (OperationCanceledException)
        {
            await bridge.ShowNoticeAsync(eraseRestore ? "Device restore cancelled." : "Device update cancelled.", "\uE711");
        }
        catch (Exception ex)
        {
            await bridge.ShowNoticeAsync(ex.Message, "\uE783");
        }
        finally
        {
            EndFirmwareOperation();
        }
    }

    [RelayCommand]
    private void CancelFirmwareOperation()
    {
        firmwareCts?.Cancel();
    }

    /// <summary>Stops the firmware download or restore that is running, and waits until it has let go of the device.</summary>
    public async Task StopFirmwareAsync()
    {
        CancelFirmwareOperation();
        await firmwareEnded.Task;
    }

    private async Task RunFirmwareCoreAsync(string? ipswPath, bool eraseRestore, AppleFirmwareDownload? update, CancellationToken ct)
    {
        IsRestoreRunning = update is null;
        await bridge.Core.RunFirmwareAsync(device.Hardware?.Udid, eraseRestore, ipswPath, update, CreateFirmwareProgress(), ct);
        await bridge.ShowNoticeAsync(eraseRestore ? "Device restore completed." : "Device update completed.", "\uE73E");
        // Leaving the page cancels the token, and a page that is gone must not be loaded again.
        if (!ct.IsCancellationRequested) _ = LoadAsync();
    }

    private CancellationToken BeginFirmwareOperation(string status, bool indeterminate)
    {
        firmwareCts?.Cancel();
        firmwareCts?.Dispose();
        firmwareCts = new CancellationTokenSource();
        firmwareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsFirmwareBusy = true;
        IsFirmwareProgressIndeterminate = indeterminate;
        FirmwareProgressPercent = 0;
        FirmwareStatusText = status;
        RaiseStateChanged();
        return firmwareCts.Token;
    }

    private void EndFirmwareOperation()
    {
        IsFirmwareBusy = false;
        IsRestoreRunning = false;
        firmwareEnded.TrySetResult();
        IsFirmwareProgressIndeterminate = true;
        FirmwareProgressPercent = 0;
        FirmwareStatusText = string.Empty;
        RaiseStateChanged();
    }

    private IProgress<AppleFirmwareProgress> CreateFirmwareProgress() =>
        new Progress<AppleFirmwareProgress>(p =>
        {
            // One that was on its way when the work ended.
            if (!IsFirmwareBusy) return;
            IsRestoreRunning = p.Step == AppleFirmwareStep.Restoring;
            if (p.Percent is double pct)
            {
                IsFirmwareProgressIndeterminate = false;
                FirmwareProgressPercent = pct;
            }
            else
            {
                IsFirmwareProgressIndeterminate = true;
            }
            if (p.Status.Length > 0) FirmwareStatusText = p.Status;
            RaiseStateChanged();
        });

    public void Dispose()
    {
        hasLeft = true;
        service.DeviceRemoved -= OnServiceDeviceRemoved;
        CancelLoad();
        firmwareCts?.Cancel();
        firmwareCts?.Dispose();
        firmwareCts = null;
    }

    private void UpdateBattery(AppleIosBatteryInfo? battery)
    {
        if (battery is null)
        {
            BatteryText = string.Empty;
            return;
        }

        var state = battery.IsCharging ? ResourceStrings.Get("AppleDevice_Battery_Charging")
            : battery.ExternalConnected ? ResourceStrings.Get("AppleDevice_Battery_PluggedIn")
            : string.Empty;
        BatteryText = string.IsNullOrEmpty(state) ? $"{battery.LevelPercent}%" : $"{battery.LevelPercent}% · {state}";
        BatteryGlyph = battery.IsCharging || battery.ExternalConnected ? "\uEBB5" : battery.LevelPercent switch
        {
            >= 90 => "\uEBA7",
            >= 70 => "\uEBA5",
            >= 50 => "\uEBA3",
            >= 30 => "\uEBA1",
            >= 10 => "\uEB9F",
            _ => "\uEB9D",
        };
    }

    // Storage and battery have their own places on the page, so the rows describe the device itself.
    private void BuildDetailRows()
    {
        DetailItems.Clear();
        var hw = device.Hardware;
        if (SoftwareVersionText.Length > 0)
            DetailItems.Add(new AppleDeviceDetailRow(ResourceStrings.Get("AppleDevice_Detail_SoftwareVersion"), SoftwareVersionText, IsSoftwareVersion: true));
        AddDetail("AppleDevice_Detail_DeviceType", hw?.DeviceType);
        AddDetail("AppleDevice_Detail_Generation", hw?.Generation);
        AddDetail("AppleDevice_Detail_Color", hw?.Color);
        AddDetail("AppleDevice_Detail_SerialNumber", hw?.SerialNumber);
        AddDetail("AppleDevice_Detail_Location", device.RootPath);
    }

    private void AddDetail(string labelKey, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            DetailItems.Add(new AppleDeviceDetailRow(ResourceStrings.Get(labelKey), value));
    }

    private static AppleDeviceStorageSegment SegmentOf(AppleDevicePart part) => new(
        ResourceStrings.Get("AppleDevice_Storage_" + part.Kind), FormatBytes(part.Bytes), part.Percent, part.Kind switch
        {
            AppleDevicePartKind.Audio => Color.FromArgb(255, 244, 162, 126),
            AppleDevicePartKind.Video => Color.FromArgb(255, 167, 139, 250),
            AppleDevicePartKind.Photos => Color.FromArgb(255, 96, 165, 250),
            AppleDevicePartKind.Apps => Color.FromArgb(255, 251, 191, 36),
            AppleDevicePartKind.Books => Color.FromArgb(255, 251, 113, 133),
            AppleDevicePartKind.Documents => Color.FromArgb(255, 45, 212, 191),
            AppleDevicePartKind.Other => Color.FromArgb(255, 100, 116, 139),
            _ => Colors.Transparent,
        }, part.Kind == AppleDevicePartKind.Free);

    private static string FormatBytes(long bytes)
    {
        const double kb = 1000.0;
        const double mb = kb * 1000.0;
        const double gb = mb * 1000.0;
        if (bytes >= gb) return $"{bytes / gb:F2} GB";
        if (bytes >= mb) return $"{bytes / mb:F1} MB";
        if (bytes >= kb) return $"{bytes / kb:F0} KB";
        return $"{bytes} B";
    }
}
