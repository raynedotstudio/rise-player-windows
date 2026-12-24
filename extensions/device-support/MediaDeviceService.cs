using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;
using Windows.Storage;

namespace Rise.DeviceSupport;

internal interface IMediaDeviceService : IDisposable
{
    event EventHandler? DevicesChanged;
    event EventHandler<MediaDeviceInfo>? DeviceRemoved;
    Func<string, Task>? BeforeEjectAsync { get; set; }
    IReadOnlyList<MediaDeviceInfo> GetDevices();
    MediaDeviceInfo? GetDevice(string id);
    AppleDeviceLibrarySnapshot? TryGetCachedSnapshot(string deviceId);
    void CacheSnapshot(string deviceId, AppleDeviceLibrarySnapshot snapshot);
    Task<bool> RenameDeviceAsync(string deviceId, string newName, CancellationToken cancellationToken = default);
    void Start();
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task<bool> EjectDeviceAsync(string deviceId, string? rootPath, CancellationToken cancellationToken = default);
}

internal sealed class MediaDeviceService(DeviceHostBridge bridge) : IMediaDeviceService
{
    private const string WpdDeviceFirmwareVersionProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 3";
    private const string WpdDeviceModelProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 8";
    private const string WpdDeviceSerialNumberProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 9";
    private const string WpdDeviceFriendlyNameProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 12";
    private const string WpdDeviceTypeProperty = "{EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C} 2";
    private static readonly string[] CapacityProperties = ["System.Capacity", "System.FreeSpace"];

    private static readonly string[] RequestedProperties =
    [
        "System.ItemNameDisplay",
        "System.Devices.DeviceManufacturer",
        "System.Devices.ModelName",
        "System.Devices.ModelNumber",
        "System.Devices.HardwareIds",
        "System.Devices.CompatibleIds",
        WpdDeviceFirmwareVersionProperty,
        WpdDeviceModelProperty,
        WpdDeviceSerialNumberProperty,
        WpdDeviceFriendlyNameProperty,
        WpdDeviceTypeProperty,
    ];

    private readonly DeviceCore core = bridge.Core;
    private readonly ConcurrentDictionary<string, MediaDeviceInfo> devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AppleDeviceLibrarySnapshot> snapshotCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object watcherGate = new();
    // Devices the watcher has reported and not removed. Reading a device takes seconds, so it can be unplugged before
    // its details are stored. Guarded by watcherGate.
    private readonly HashSet<string> connectedIds = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? watcher;
    private CancellationTokenSource? lifetimeCts;
    private volatile bool enumerationCompleted;
    private bool disposed;

    public event EventHandler? DevicesChanged;
    public event EventHandler<MediaDeviceInfo>? DeviceRemoved;
    public Func<string, Task>? BeforeEjectAsync { get; set; }

    public IReadOnlyList<MediaDeviceInfo> GetDevices() =>
        devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public MediaDeviceInfo? GetDevice(string id) =>
        devices.TryGetValue(id, out var info) ? info : null;

    public AppleDeviceLibrarySnapshot? TryGetCachedSnapshot(string deviceId) =>
        snapshotCache.TryGetValue(deviceId, out var snapshot) ? snapshot : null;

    public void CacheSnapshot(string deviceId, AppleDeviceLibrarySnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(deviceId))
            snapshotCache[deviceId] = snapshot;
    }

    public async Task<bool> RenameDeviceAsync(string deviceId, string newName, CancellationToken cancellationToken = default)
    {
        var trimmed = newName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || !devices.TryGetValue(deviceId, out var info))
            return false;

        bool ok;
        try
        {
            if (!string.IsNullOrWhiteSpace(info.RootPath))
                ok = await core.RenameIpodAsync(info.RootPath, trimmed).ConfigureAwait(false);
            else if (info.Kind == MediaDeviceKind.AppleDevice)
                ok = await core.RenameIosAsync(info.Hardware?.Udid, trimmed).ConfigureAwait(false);
            else
                return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"The device could not be renamed: {ex.Message}");
            return false;
        }

        if (!ok) return false;

        // Updated only if still there: a device unplugged during the rename must not be put back.
        if (devices.TryGetValue(deviceId, out var current))
            devices.TryUpdate(deviceId, current with { Name = trimmed }, current);
        if (snapshotCache.TryGetValue(deviceId, out var cached))
            snapshotCache[deviceId] = cached with { DeviceName = trimmed };
        DevicesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Start()
    {
        lock (watcherGate)
        {
            if (disposed || watcher is not null) return;
            StartWatcherLocked();
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        lock (watcherGate)
        {
            if (disposed) return Task.CompletedTask;
            StopWatcherLocked();
            devices.Clear();
            snapshotCache.Clear();
            StartWatcherLocked();
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public async Task<bool> EjectDeviceAsync(string deviceId, string? rootPath, CancellationToken cancellationToken = default)
    {
        var effectiveRoot = rootPath ?? (devices.TryGetValue(deviceId, out var existing) ? existing.RootPath : null);
        if (!string.IsNullOrWhiteSpace(effectiveRoot) && BeforeEjectAsync is not null)
        {
            try { await BeforeEjectAsync(effectiveRoot).ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Closing the device's files is the player's side of it. If that fails Windows decides whether to eject.
                Debug.WriteLine($"Could not close files before eject: {ex}");
            }
        }

        var ejected = await core.EjectAsync(deviceId, effectiveRoot).ConfigureAwait(false);
        if (ejected)
        {
            devices.TryRemove(deviceId, out _);
            snapshotCache.TryRemove(deviceId, out _);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        return ejected;
    }

    public void Dispose()
    {
        lock (watcherGate)
        {
            if (disposed) return;
            disposed = true;
            StopWatcherLocked();
            devices.Clear();
            snapshotCache.Clear();
        }
    }

    private void StartWatcherLocked()
    {
        enumerationCompleted = false;
        lifetimeCts = new CancellationTokenSource();

        var next = DeviceInformation.CreateWatcher(StorageDevice.GetDeviceSelector(), RequestedProperties);
        next.Added += OnDeviceAdded;
        next.Updated += OnDeviceUpdated;
        next.Removed += OnDeviceRemoved;
        next.EnumerationCompleted += OnEnumerationCompleted;
        next.Start();
        watcher = next;
    }

    private void StopWatcherLocked()
    {
        lifetimeCts?.Cancel();
        lifetimeCts?.Dispose();
        lifetimeCts = null;
        connectedIds.Clear();

        if (watcher is null) return;
        watcher.Added -= OnDeviceAdded;
        watcher.Updated -= OnDeviceUpdated;
        watcher.Removed -= OnDeviceRemoved;
        watcher.EnumerationCompleted -= OnEnumerationCompleted;
        if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            watcher.Stop();
        watcher = null;
    }

    private void OnDeviceAdded(DeviceWatcher sender, DeviceInformation info)
    {
        if (TryBeginProcessing(info.Id, out var token))
            _ = ObserveAsync(ProcessDeviceAsync(info, token), info.Id);
    }

    private void OnDeviceUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        if (TryBeginProcessing(update.Id, out var token))
            _ = ObserveAsync(RefreshSingleAsync(update.Id, token), update.Id);
    }

    // Watcher events can arrive after the watcher was stopped, when there is no longer a token to run under.
    private bool TryBeginProcessing(string id, out CancellationToken token)
    {
        lock (watcherGate)
        {
            token = lifetimeCts?.Token ?? CancellationToken.None;
            if (lifetimeCts is null) return false;
            connectedIds.Add(id);
            return true;
        }
    }

    // Nothing awaits a watcher event's work, so its failure is logged here rather than lost.
    private static async Task ObserveAsync(Task processing, string id)
    {
        try { await processing.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* A refresh or shutdown replaced this read. */ }
        catch (Exception ex) { Debug.WriteLine($"Device {id} could not be read: {ex}"); }
    }

    private void OnDeviceRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        snapshotCache.TryRemove(update.Id, out _);
        MediaDeviceInfo? removed;
        lock (watcherGate)
        {
            connectedIds.Remove(update.Id);
            devices.TryRemove(update.Id, out removed);
        }
        if (removed is null) return;

        DeviceRemoved?.Invoke(this, removed);
        if (enumerationCompleted)
            DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    // Stores a device that has been read, unless it was unplugged or the list was refreshed meanwhile.
    private bool TryStoreDevice(MediaDeviceInfo info, CancellationToken cancellationToken)
    {
        lock (watcherGate)
        {
            if (cancellationToken.IsCancellationRequested || !connectedIds.Contains(info.Id)) return false;
            devices[info.Id] = info;
            return true;
        }
    }

    private void OnEnumerationCompleted(DeviceWatcher sender, object args)
    {
        enumerationCompleted = true;
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshSingleAsync(string id, CancellationToken cancellationToken)
    {
        if (devices.ContainsKey(id)) return;
        var info = await DeviceInformation.CreateFromIdAsync(id, RequestedProperties).AsTask(cancellationToken).ConfigureAwait(false);
        await ProcessDeviceAsync(info, cancellationToken).ConfigureAwait(false);
    }

    private async Task ProcessDeviceAsync(DeviceInformation info, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;

        var probe = BuildProbe(info);
        var isUsbStor = probe.IsMassStorage || probe.Id.Contains("USBSTOR", StringComparison.OrdinalIgnoreCase);

        var kind = await core.ClassifyAsync(probe).ConfigureAwait(false);
        if (kind is null && !isUsbStor)
        {
            if (devices.TryRemove(info.Id, out _) && enumerationCompleted)
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        StorageFolder? rootFolder = null;
        string? rootPath = null;
        var hasIpodControl = false;

        try
        {
            rootFolder = await Task.Run(() => StorageDevice.FromId(info.Id), cancellationToken).ConfigureAwait(false);
            rootPath = string.IsNullOrWhiteSpace(rootFolder.Path) ? null : rootFolder.Path;
            if (isUsbStor && rootPath is not null)
                hasIpodControl = Directory.Exists(Path.Combine(rootPath, "iPod_Control"));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            // Locked phones and drives still mounting refuse. The device can be listed from its properties alone.
            Debug.WriteLine($"Storage of {info.Id} could not be opened: {ex.Message}");
        }

        if (hasIpodControl)
        {
            probe = probe with { HasIpodControl = true };
            kind = await core.ClassifyAsync(probe).ConfigureAwait(false);
        }

        if (kind is null)
        {
            if (devices.TryRemove(info.Id, out _) && enumerationCompleted)
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        // An iPhone or iPad shares this much with any computer. What it says itself, further down, is more exact.
        var (totalBytes, freeBytes) = await ReadStorageCapacityAsync(rootFolder, rootPath, cancellationToken).ConfigureAwait(false);

        AppleDeviceHardwareInfo? hardware = null;
        var resolvedName = FirstNonEmpty(
            GetString(info.Properties, WpdDeviceFriendlyNameProperty),
            probe.Name,
            probe.Model,
            "Media Device");

        string? systemIcon = null;
        if (kind == MediaDeviceKind.AppleDevice)
        {
            var description = await core.DescribeAsync(new AppleDeviceFound(
                info.Id,
                rootPath,
                resolvedName,
                probe.Model,
                ModelNumber: FirstNonEmpty(GetString(info.Properties, "System.Devices.ModelNumber"), GetString(info.Properties, WpdDeviceModelProperty)),
                Firmware: GetString(info.Properties, WpdDeviceFirmwareVersionProperty),
                Serial: GetString(info.Properties, WpdDeviceSerialNumberProperty),
                HardwareIds: probe.HardwareIds)).ConfigureAwait(false);
            resolvedName = description.Name;
            hardware = description.Hardware;
            if (description is { TotalBytes: { } total, FreeBytes: { } free })
                (totalBytes, freeBytes) = ((ulong)total, (ulong)free);
        }
        else
        {
            try { systemIcon = await bridge.FindSystemIconAsync(kind.Value).ConfigureAwait(false); }
            catch (Exception ex)
            {
                // The card falls back to a glyph.
                Debug.WriteLine($"Device icon could not be cached: {ex.Message}");
            }
        }

        var stored = TryStoreDevice(new MediaDeviceInfo(
            Id: info.Id,
            Name: resolvedName,
            Manufacturer: probe.Manufacturer,
            Model: probe.Model,
            Kind: kind.Value,
            RootPath: rootPath,
            TotalBytes: totalBytes,
            FreeBytes: freeBytes,
            Hardware: hardware,
            IconRelativePath: hardware?.IconPath,
            SystemIconPath: systemIcon), cancellationToken);

        if (stored && enumerationCompleted)
            DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static MediaDeviceProbe BuildProbe(DeviceInformation info)
    {
        var props = info.Properties;
        return new MediaDeviceProbe(
            Id: info.Id,
            Name: FirstNonEmpty(GetString(props, "System.ItemNameDisplay"), info.Name),
            Manufacturer: GetString(props, "System.Devices.DeviceManufacturer"),
            Model: GetString(props, "System.Devices.ModelName"),
            HardwareIds: GetStringArray(props, "System.Devices.HardwareIds"),
            CompatibleIds: GetStringArray(props, "System.Devices.CompatibleIds"),
            WpdDeviceType: GetUInt32(props, WpdDeviceTypeProperty),
            IsMassStorage: info.Id.Contains("USBSTOR", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(ulong? Total, ulong? Free)> ReadStorageCapacityAsync(
        StorageFolder? rootFolder,
        string? rootPath,
        CancellationToken cancellationToken)
    {
        if (rootPath is not null)
        {
            try
            {
                var drive = new DriveInfo(rootPath);
                if (drive.IsReady && drive.TotalSize > 0)
                    return ((ulong)drive.TotalSize, (ulong)drive.AvailableFreeSpace);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Not every root path is a drive (ArgumentException). The storage folder is asked instead.
                Debug.WriteLine($"Drive capacity could not be read: {ex.Message}");
            }
        }

        if (rootFolder is null) return (null, null);

        try
        {
            var direct = await ReadFolderCapacityAsync(rootFolder, cancellationToken).ConfigureAwait(false);
            if (direct.Total is > 0) return direct;

            var subFolders = await rootFolder.GetFoldersAsync().AsTask(cancellationToken).ConfigureAwait(false);
            ulong total = 0;
            ulong free = 0;
            var any = false;
            foreach (var sub in subFolders)
            {
                var cap = await ReadFolderCapacityAsync(sub, cancellationToken).ConfigureAwait(false);
                if (cap.Total is > 0)
                {
                    total += cap.Total.Value;
                    free += cap.Free ?? 0;
                    any = true;
                }
            }
            return any ? (total, free) : (null, null);
        }
        catch (Exception ex)
        {
            // Kept broad: portable device drivers fail with any HRESULT. Without a capacity the storage text is left out.
            Debug.WriteLine($"Folder capacity could not be read: {ex.Message}");
            return (null, null);
        }
    }

    private static async Task<(ulong? Total, ulong? Free)> ReadFolderCapacityAsync(StorageFolder folder, CancellationToken cancellationToken)
    {
        var props = await folder.Properties.RetrievePropertiesAsync(CapacityProperties).AsTask(cancellationToken).ConfigureAwait(false);
        var total = props.TryGetValue("System.Capacity", out var t) && t is ulong tv ? tv : (ulong?)null;
        var free = props.TryGetValue("System.FreeSpace", out var f) && f is ulong fv ? fv : (ulong?)null;
        return (total, free);
    }

    private static string GetString(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var val) && val is string s ? s.Trim() : string.Empty;

    private static string[] GetStringArray(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var val) && val is string[] arr ? arr : [];

    private static uint? GetUInt32(IReadOnlyDictionary<string, object> props, string key)
    {
        if (!props.TryGetValue(key, out var val) || val is null) return null;
        return val switch { uint u => u, int i when i >= 0 => (uint)i, _ => null };
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
}
