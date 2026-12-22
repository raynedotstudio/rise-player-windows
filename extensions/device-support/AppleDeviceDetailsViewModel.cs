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
using Windows.Storage;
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
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    private readonly IMediaDeviceService service;
    private readonly DeviceHostBridge bridge;
    private readonly MediaDeviceItemViewModel device;
    private readonly DispatcherQueue? dispatcher;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? firmwareCts;
    private TaskCompletionSource firmwareEnded = new();
    private AppleDeviceHardwareInfo? latestHardware;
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
        DeviceType = FormatSubtitle(device.Hardware, device.Name, device.Model);
        var rel = AppleDeviceParser.ResolveIconRelativePath(
            device.Hardware ?? new AppleDeviceHardwareInfo(DeviceType, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty));
        DeviceIconBitmap = device.IconBitmap ?? (string.IsNullOrEmpty(rel) ? null : bridge.LoadIconBitmap(rel));
    }

    private bool IsPad => DeviceType.Contains("iPad", StringComparison.OrdinalIgnoreCase);

    public string FallbackGlyph => IsPad ? "\uE70A"
        : DeviceType.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || DeviceType.Contains("touch", StringComparison.OrdinalIgnoreCase) ? "\uE8EA"
        : "\uEC4F";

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
    public bool IsIosDevice =>
        DeviceType.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
        DeviceType.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
        DeviceType.Contains("touch", StringComparison.OrdinalIgnoreCase) ||
        (ActiveHardware?.DeviceType is string dt && (
            dt.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
            dt.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
            dt.Contains("touch", StringComparison.OrdinalIgnoreCase)));
    public string CurrentSoftwareVersion => ActiveHardware?.SoftwareVersion ?? string.Empty;
    public string BuildVersion { get; private set; } = string.Empty;
    public bool ShowsBuildNumber { get; private set; }
    public bool HasBuildNumber => BuildVersion.Length > 0;

    // "iOS 27.3", or "iOS 27.3 (24D60)" once the version has been clicked. iPods show their bare firmware version.
    public string SoftwareVersionText
    {
        get
        {
            if (CurrentSoftwareVersion.Length == 0) return string.Empty;
            var platform = !IsIosDevice ? string.Empty : IsPad && ParseMajor(CurrentSoftwareVersion) >= 13 ? "iPadOS " : "iOS ";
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

    private static int ParseMajor(string version) => int.TryParse(version.Split('.')[0], out var major) ? major : 0;
    public string ProductType => ActiveHardware?.ModelNumber ?? string.Empty;

    public string RestoreButtonLabel
    {
        get
        {
            var dt = ActiveHardware?.DeviceType;
            if (string.IsNullOrWhiteSpace(dt))
                dt = DeviceType;
            var shortType = dt.StartsWith("iPod", StringComparison.OrdinalIgnoreCase) ? "iPod"
                : dt.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad"
                : dt.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone"
                : "Device";
            return ResourceStrings.Format("AppleDevice_RestoreFormat", shortType);
        }
    }

    private AppleDeviceHardwareInfo? ActiveHardware => latestHardware ?? device.Hardware;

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
            if (service.TryGetCachedSnapshot(device.Id) is { } cached)
            {
                await ApplySnapshotAsync(cached);
                return;
            }

            IsLoading = true;
            RaiseStateChanged();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeoutCts.CancelAfter(LoadTimeout);
            var snapshot = await AppleDeviceLibraryService.LoadAsync(device.Id, device.Name, device.Model, device.RootPath, device.Hardware, timeoutCts.Token);
            if (cts.IsCancellationRequested) return;
            if (service.GetDevice(device.Id) is null)
            {
                RaiseDisconnected();
                return;
            }

            service.CacheSnapshot(device.Id, snapshot);
            await ApplySnapshotAsync(snapshot);
        }
        catch (OperationCanceledException)
        {
            // Out of time rather than left: show what is already known about the device.
            if (!cts.IsCancellationRequested)
            {
                BuildDetailRows(new AppleDeviceLibrarySnapshot(
                    DeviceName,
                    device.Hardware ?? new AppleDeviceHardwareInfo(DeviceType, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty),
                    Array.Empty<AppleDeviceMediaItem>(),
                    Array.Empty<AppleDeviceMediaItem>(),
                    Array.Empty<AppleDeviceMediaItem>(),
                    Array.Empty<AppleDevicePhotoItem>()));
            }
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

    private async Task ApplySnapshotAsync(AppleDeviceLibrarySnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.DeviceName))
            DeviceName = snapshot.DeviceName;
        latestHardware = snapshot.Hardware;
        BuildVersion = snapshot.BuildVersion;
        DeviceType = FormatSubtitle(snapshot.Hardware, snapshot.DeviceName, device.Model);
        var rel = AppleDeviceParser.ResolveIconRelativePath(snapshot.Hardware);
        DeviceIconBitmap = string.IsNullOrEmpty(rel) ? null : bridge.LoadIconBitmap(rel);
        WallpaperPath = await AppleDeviceWallpapers.CacheDeviceWallpaperAsync(snapshot.WallpaperPng, bridge.DataFolder)
            ?? (IsIosDevice ? AppleDeviceWallpapers.ResolveBundled(CurrentSoftwareVersion, IsPad) : null);

        MusicItems = snapshot.Music;
        MovieItems = snapshot.Movies;
        TvShowItems = snapshot.TvShows;
        PhotoItems = snapshot.Photos;
        // Apps that share files come first, as they are the ones that open; each group stays alphabetical.
        AppItems = (snapshot.Apps ?? Array.Empty<AppleDeviceAppItem>()).OrderByDescending(app => app.SharesFiles).ToList();
        appIconsRequested = false;
        StorageSegments = BuildStorageSegments(snapshot);
        if (snapshot.TotalBytesOverride is > 0 && snapshot.FreeBytesOverride is >= 0)
        {
            StorageText = MediaDeviceClassifier.FormatStorageSummary((ulong)snapshot.TotalBytesOverride.Value, (ulong)snapshot.FreeBytesOverride.Value);
            StorageSummary = ResourceStrings.Format("AppleDevice_StorageAvailableFormat",
                FormatBytes(snapshot.FreeBytesOverride.Value), FormatBytes(snapshot.TotalBytesOverride.Value));
        }
        else
        {
            StorageSummary = StorageText;
        }
        UpdateBattery(snapshot.Battery);
        BuildDetailRows(snapshot);
    }

    // Fetches the apps' icons in the background once the Apps tab is shown. Icons already cached appear at once.
    public Task LoadAppIconsAsync()
    {
        if (appIconsRequested || AppItems.Count == 0) return Task.CompletedTask;
        appIconsRequested = true;

        var cacheFolder = Path.Combine(bridge.DataFolder, "appicons");
        var missing = new List<AppleDeviceAppItem>();
        foreach (var app in AppItems)
        {
            var cached = AppIconPath(cacheFolder, app.BundleId);
            if (File.Exists(cached)) app.IconPath = cached;
            else missing.Add(app);
        }
        if (missing.Count == 0) return Task.CompletedTask;

        var byBundle = missing.GroupBy(app => app.BundleId).ToDictionary(group => group.Key, group => group.First());
        var udid = ActiveHardware?.Udid;
        var token = loadCts?.Token ?? CancellationToken.None;
        return Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(cacheFolder);
                LibimobiledeviceBridge.ReadAppIcons(udid, byBundle.Keys, (bundleId, png) =>
                {
                    var path = AppIconPath(cacheFolder, bundleId);
                    File.WriteAllBytes(path, png);
                    dispatcher?.TryEnqueue(() => byBundle[bundleId].IconPath = path);
                }, token);
            }
            catch (OperationCanceledException) { /* The page was left. The rest are fetched on the next visit. */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Icons are decoration: a full disk leaves the placeholders.
                Debug.WriteLine($"App icons could not be cached: {ex.Message}");
            }
        }, CancellationToken.None);
    }

    private static string AppIconPath(string cacheFolder, string bundleId) =>
        Path.Combine(cacheFolder, string.Concat(bundleId.Split(Path.GetInvalidFileNameChars())) + ".png");

    // A browser for an app's shared Documents folder, as iTunes File Sharing shows it.
    public AppleAppFilesViewModel CreateAppFiles(AppleDeviceAppItem app) => new(ActiveHardware?.Udid, app, bridge);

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

    private void OnServiceDeviceRemoved(object? sender, MediaDeviceInfo removed)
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
            if (item.Category == AppleDeviceMediaCategory.Music)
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

        if (item.StorageFile is not null)
            await LaunchAsync(() => Task.FromResult(item.StorageFile));
    }

    // Opens a file in its default app. A device unplugged meanwhile fails with any HRESULT, and nothing opens.
    private static async Task LaunchAsync(Func<Task<StorageFile>> getFile)
    {
        try
        {
            await Windows.System.Launcher.LaunchFileAsync(await getFile());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Device file could not be opened: {ex.Message}");
        }
    }

    [RelayCommand]
    private static async Task OpenPhotoAsync(AppleDevicePhotoItem? photo)
    {
        if (photo?.StorageFile is { } file)
            await LaunchAsync(() => Task.FromResult(file));
        else if (photo?.FilePath is { } path)
            await LaunchAsync(() => StorageFile.GetFileFromPathAsync(path).AsTask());
    }

    [RelayCommand]
    private Task OpenInExplorerAsync() => DevicesViewModel.OpenDeviceInExplorerAsync(device);

    [RelayCommand]
    private async Task EjectAsync()
    {
        if (await service.EjectDeviceAsync(device.Id, device.RootPath))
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
            return await AppleFirmwareService.CheckForUpdateAsync(ProductType, CurrentSoftwareVersion, ct);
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
            var fileName = Path.GetFileName(new Uri(updateInfo.DownloadUrl).LocalPath);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = $"{ProductType}_{updateInfo.LatestVersion}_{updateInfo.BuildId}.ipsw";
            var destPath = Path.Combine(bridge.DataFolder, "firmware", fileName);

            var progress = CreateFirmwareProgress();
            await AppleFirmwareService.DownloadIpswAsync(updateInfo.DownloadUrl, destPath, progress, ct);
            await RunRestoreCoreAsync(destPath, eraseRestore: false, progress, ct);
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
            await RunRestoreCoreAsync(ipswPath, eraseRestore, CreateFirmwareProgress(), ct);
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

    private async Task RunRestoreCoreAsync(string? ipswPath, bool eraseRestore, IProgress<AppleFirmwareProgress> progress, CancellationToken ct)
    {
        IsRestoreRunning = true;
        var (ok, message) = await AppleFirmwareService.RunRestoreAsync(ActiveHardware?.Udid, ipswPath, eraseRestore, progress, ct);
        await bridge.ShowNoticeAsync(message, ok ? "\uE73E" : "\uE783");
        // Leaving the page cancels the token, and a page that is gone must not be loaded again.
        if (ok && !ct.IsCancellationRequested) _ = LoadAsync();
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
            if (p.Percent is double pct)
            {
                IsFirmwareProgressIndeterminate = false;
                FirmwareProgressPercent = pct;
            }
            else
            {
                IsFirmwareProgressIndeterminate = true;
            }
            FirmwareStatusText = p.Status;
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
    private void BuildDetailRows(AppleDeviceLibrarySnapshot snapshot)
    {
        DetailItems.Clear();
        var hw = snapshot.Hardware;
        if (SoftwareVersionText.Length > 0)
            DetailItems.Add(new AppleDeviceDetailRow(ResourceStrings.Get("AppleDevice_Detail_SoftwareVersion"), SoftwareVersionText, IsSoftwareVersion: true));
        AddDetail("AppleDevice_Detail_DeviceType", hw.DeviceType);
        AddDetail("AppleDevice_Detail_Generation", hw.Generation);
        AddDetail("AppleDevice_Detail_Color", hw.Color);
        AddDetail("AppleDevice_Detail_SerialNumber", hw.SerialNumber);
        AddDetail("AppleDevice_Detail_Location", device.RootPath);
    }

    private void AddDetail(string labelKey, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            DetailItems.Add(new AppleDeviceDetailRow(ResourceStrings.Get(labelKey), value));
    }

    private IReadOnlyList<AppleDeviceStorageSegment> BuildStorageSegments(AppleDeviceLibrarySnapshot snapshot)
    {
        var total = snapshot.TotalBytesOverride is > 0
            ? snapshot.TotalBytesOverride.Value
            : device.TotalBytes is > 0 ? (long)Math.Min(device.TotalBytes.Value, long.MaxValue) : 0L;
        if (total <= 0)
            return Array.Empty<AppleDeviceStorageSegment>();

        var free = snapshot.FreeBytesOverride is >= 0
            ? Math.Clamp(snapshot.FreeBytesOverride.Value, 0, total)
            : device.FreeBytes is ulong fb ? Math.Clamp((long)Math.Min(fb, long.MaxValue), 0, total) : 0L;
        var used = Math.Max(0L, total - free);

        var audio = Math.Clamp(snapshot.AudioBytes, 0, used);
        var video = Math.Clamp(snapshot.VideoBytes, 0, Math.Max(0, used - audio));
        var photos = Math.Clamp(snapshot.PhotoBytes, 0, Math.Max(0, used - audio - video));
        var apps = Math.Clamp(snapshot.AppBytes, 0, Math.Max(0, used - audio - video - photos));
        var books = Math.Clamp(snapshot.BookBytes, 0, Math.Max(0, used - audio - video - photos - apps));
        var docs = Math.Clamp(snapshot.DocumentsBytes, 0, Math.Max(0, used - audio - video - photos - apps - books));
        var other = Math.Max(0L, used - audio - video - photos - apps - books - docs);

        var list = new List<AppleDeviceStorageSegment>(8);
        AddSegment(list, "AppleDevice_Storage_Audio", audio, total, Color.FromArgb(255, 244, 162, 126), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Video", video, total, Color.FromArgb(255, 167, 139, 250), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Photos", photos, total, Color.FromArgb(255, 96, 165, 250), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Apps", apps, total, Color.FromArgb(255, 251, 191, 36), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Books", books, total, Color.FromArgb(255, 251, 113, 133), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Documents", docs, total, Color.FromArgb(255, 45, 212, 191), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Other", other, total, Color.FromArgb(255, 100, 116, 139), isFree: false);
        AddSegment(list, "AppleDevice_Storage_Free", free, total, Colors.Transparent, isFree: true);
        return list;
    }

    private static void AddSegment(List<AppleDeviceStorageSegment> list, string labelKey, long bytes, long total, Color color, bool isFree)
    {
        if (bytes <= 0 || total <= 0) return;
        var pct = bytes * 100.0 / total;
        list.Add(new AppleDeviceStorageSegment(ResourceStrings.Get(labelKey), FormatBytes(bytes), Math.Max(0.1, pct), color, isFree));
    }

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

    private static string FormatSubtitle(AppleDeviceHardwareInfo? hw, string name, string model)
    {
        if (hw is null) return AppleDeviceParser.DetectDeviceType(name, model, null);
        return hw.Generation.StartsWith(hw.DeviceType, StringComparison.OrdinalIgnoreCase)
            ? hw.Generation
            : hw.DeviceType;
    }
}
