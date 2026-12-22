using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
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

internal sealed class MediaDeviceService : IMediaDeviceService
{
    private const string WpdDeviceFirmwareVersionProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 4";
    private const string WpdDeviceModelProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 8";
    private const string WpdDeviceSerialNumberProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 9";
    private const string WpdDeviceFriendlyNameProperty = "{26D4979A-E643-4626-9E2B-736DC0C92FDC} 12";
    private const string WpdDeviceTypeProperty = "{EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C} 2";
    private const string DeviceInstanceIdProperty = "System.Devices.DeviceInstanceId";
    private static readonly string[] CapacityProperties = ["System.Capacity", "System.FreeSpace"];

    private static readonly string[] RequestedProperties =
    [
        "System.ItemNameDisplay",
        "System.Devices.DeviceManufacturer",
        "System.Devices.ModelName",
        "System.Devices.ModelNumber",
        "System.Devices.HardwareIds",
        "System.Devices.CompatibleIds",
        DeviceInstanceIdProperty,
        WpdDeviceFirmwareVersionProperty,
        WpdDeviceModelProperty,
        WpdDeviceSerialNumberProperty,
        WpdDeviceFriendlyNameProperty,
        WpdDeviceTypeProperty,
    ];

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
        if (!string.IsNullOrWhiteSpace(info.RootPath))
            ok = await Task.Run(() => AppleDeviceLibraryService.RenameMassStorageDevice(info.RootPath, trimmed), cancellationToken).ConfigureAwait(false);
        else if (info.Kind == MediaDeviceKind.AppleDevice)
            ok = await Task.Run(() => LibimobiledeviceBridge.RenameDevice(info.Hardware?.Udid, trimmed), cancellationToken).ConfigureAwait(false);
        else
            return false;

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

        var ejected = await Task.Run(() => TryEjectCore(deviceId, effectiveRoot), cancellationToken).ConfigureAwait(false);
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

        if (!MediaDeviceClassifier.IsMediaDevice(probe) && !isUsbStor)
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
            probe = probe with { HasIpodControl = true };

        if (!MediaDeviceClassifier.IsMediaDevice(probe))
        {
            if (devices.TryRemove(info.Id, out _) && enumerationCompleted)
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var kind = MediaDeviceClassifier.Classify(probe);
        var (totalBytes, freeBytes) = (!isUsbStor && kind == MediaDeviceKind.AppleDevice)
            ? ((ulong?)null, (ulong?)null)
            : await ReadStorageCapacityAsync(rootFolder, rootPath, cancellationToken).ConfigureAwait(false);

        AppleDeviceHardwareInfo? hardware = null;
        string? iconRelativePath = null;
        var resolvedName = FirstNonEmpty(
            GetString(info.Properties, WpdDeviceFriendlyNameProperty),
            probe.Name,
            probe.Model,
            "Media Device");

        if (kind == MediaDeviceKind.AppleDevice)
        {
            var wpdMeta = rootPath is null ? WpdPropertyReader.TryRead(info.Id) : null;
            var (usbPid, usbSerialOrUdid) = QueryParentUsbPidAndSerial(info.Id);
            var lockdown = rootPath is null ? await AppleLockdownClient.TryQueryByUdidAsync(usbSerialOrUdid).ConfigureAwait(false) : null;

            if (!string.IsNullOrWhiteSpace(lockdown?.DeviceName))
                resolvedName = lockdown.DeviceName;
            else if (!string.IsNullOrWhiteSpace(wpdMeta?.FriendlyName))
                resolvedName = wpdMeta.FriendlyName;

            if (rootPath is not null)
                resolvedName = ReadAppleDeviceName(rootPath, resolvedName, probe.Model);

            var sysInfo = rootPath is not null ? AppleDeviceLibraryService.SafeReadAllText(Path.Combine(rootPath, "iPod_Control", "Device", "SysInfo")) : null;
            var sysInfoExtended = rootPath is not null ? AppleDeviceLibraryService.SafeReadAllText(Path.Combine(rootPath, "iPod_Control", "Device", "SysInfoExtended")) : null;
            var (diskSerial, firmwareRev) = rootPath is not null
                ? QueryStorageDescriptor(rootPath)
                : ((string?)null, (string?)null);

            var wpdFirmware = FirstNonEmpty(
                lockdown?.ProductVersion,
                wpdMeta?.FirmwareVersion,
                GetString(info.Properties, WpdDeviceFirmwareVersionProperty),
                ExtractHardwareRevision(probe.HardwareIds));
            var wpdSerial = FirstNonEmpty(wpdMeta?.SerialNumber, lockdown?.SerialNumber, GetString(info.Properties, WpdDeviceSerialNumberProperty));
            var wpdModel = FirstNonEmpty(
                lockdown?.ProductType,
                wpdMeta?.Model,
                GetString(info.Properties, "System.Devices.ModelNumber"),
                GetString(info.Properties, WpdDeviceModelProperty),
                lockdown?.ModelNumber);

            hardware = AppleDeviceParser.ParseHardwareInfo(
                sysInfo,
                sysInfoExtended,
                resolvedName,
                FirstNonEmpty(lockdown?.DeviceClass, wpdMeta?.Model, probe.Model),
                usbPid,
                FirstNonEmpty(diskSerial, wpdSerial),
                firmwareRev,
                wpdFirmware,
                wpdModel,
                FirstNonEmpty(lockdown?.UniqueDeviceId, usbSerialOrUdid),
                FirstNonEmpty(lockdown?.DeviceEnclosureColor, lockdown?.DeviceColor),
                lockdown?.HardwareModel);
            iconRelativePath = AppleDeviceParser.ResolveIconRelativePath(hardware);

            if (rootPath is null)
            {
                var (iosTotal, iosFree) = await Task.Run(() => LibimobiledeviceBridge.TryQueryDiskCapacity(hardware.Udid), cancellationToken).ConfigureAwait(false);
                if (iosTotal is > 0)
                    totalBytes = iosTotal;
                if (iosFree is not null)
                    freeBytes = iosFree;
            }
        }

        var stored = TryStoreDevice(new MediaDeviceInfo(
            Id: info.Id,
            Name: resolvedName,
            Manufacturer: probe.Manufacturer,
            Model: probe.Model,
            Kind: kind,
            RootPath: rootPath,
            TotalBytes: totalBytes,
            FreeBytes: freeBytes,
            Hardware: hardware,
            IconRelativePath: iconRelativePath), cancellationToken);

        if (stored && enumerationCompleted)
            DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string ReadAppleDeviceName(string rootPath, string fallbackName, string fallbackModel)
    {
        try
        {
            var deviceInfoPath = Path.Combine(rootPath, "iPod_Control", "iTunes", "DeviceInfo");
            if (File.Exists(deviceInfoPath))
            {
                var name = AppleDeviceParser.ParseDeviceInfoName(File.ReadAllBytes(deviceInfoPath));
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }

            var dbPath = Path.Combine(rootPath, "iPod_Control", "iTunes", "iTunesDB");
            if (File.Exists(dbPath))
            {
                var name = AppleDeviceParser.ParseMasterPlaylistName(File.ReadAllBytes(dbPath));
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }

            var drive = new DriveInfo(rootPath);
            if (drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel))
                return drive.VolumeLabel;
        }
        catch (Exception ex)
        {
            // Kept broad: a damaged iTunesDB fails inside the parser, and an unplugged iPod fails as a file error.
            Debug.WriteLine($"iPod name could not be read: {ex.Message}");
        }

        return FirstNonEmpty(fallbackName, fallbackModel, "Apple Device");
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

    internal static (string? UsbPid, string? SerialNumber, string? FirmwareRevision) QueryUsbStorageIdentity(string deviceId, string? rootPath)
    {
        var (pid, usbSerial) = QueryParentUsbPidAndSerial(deviceId);
        var (diskSerial, revision) = QueryStorageDescriptor(rootPath);
        return (pid, FirstNonEmpty(diskSerial, usbSerial), revision);
    }

    // Waits on the lookup, so callers run on a worker thread.
    private static string? ReadDeviceInstanceId(string deviceId)
    {
        var info = DeviceInformation.CreateFromIdAsync(deviceId, new[] { DeviceInstanceIdProperty }).AsTask().GetAwaiter().GetResult();
        return info.Properties.TryGetValue(DeviceInstanceIdProperty, out var value) && value is string instanceId && !string.IsNullOrWhiteSpace(instanceId)
            ? instanceId
            : null;
    }

    private static (string? Pid, string? Serial) QueryParentUsbPidAndSerial(string deviceId)
    {
        try
        {
            if (ReadDeviceInstanceId(deviceId) is not { } instanceId || CM_Locate_DevNodeW(out var current, instanceId, 0) != 0)
                return (null, null);

            var buffer = new char[512];
            for (var depth = 0; depth < 6; depth++)
            {
                if (CM_Get_Device_IDW(current, buffer, buffer.Length, 0) == 0)
                {
                    var len = Array.IndexOf(buffer, '\0');
                    var id = len >= 0 ? new string(buffer, 0, len) : new string(buffer);
                    var pidMarker = id.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
                    var isInterface = id.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
                    if (pidMarker >= 0 && pidMarker + 8 <= id.Length && !isInterface)
                    {
                        var pid = id.Substring(pidMarker + 4, 4);
                        var slash = id.IndexOf('\\', pidMarker + 8);
                        string? serial = null;
                        if (slash > 0 && slash + 1 < id.Length)
                        {
                            var tail = id[(slash + 1)..];
                            var amp = tail.IndexOf('&');
                            serial = amp > 0 ? tail[..amp] : tail;
                        }
                        return (pid, serial);
                    }
                }

                if (CM_Get_Parent(out var parent, current, 0) != 0) break;
                current = parent;
            }
        }
        catch (Exception ex)
        {
            // Kept broad: the lookup fails with any HRESULT once the device is gone. Other identifiers are used instead.
            Debug.WriteLine($"USB identity could not be read: {ex.Message}");
        }
        return (null, null);
    }

    private static unsafe (string? Serial, string? Revision) QueryStorageDescriptor(string? rootPath)
    {
        using var volume = OpenVolume(rootPath, access: 0);
        if (volume is null) return (null, null);

        var query = stackalloc byte[12];
        var outBuf = stackalloc byte[512];
        if (!DeviceIoControl(volume, IoctlStorageQueryProperty, (IntPtr)query, 12, (IntPtr)outBuf, 512, out var bytesReturned, IntPtr.Zero) || bytesReturned < 28)
            return (null, null);

        var revOffset = *(uint*)(outBuf + 20);
        var serialOffset = *(uint*)(outBuf + 24);
        return (ReadAsciiAt(outBuf, bytesReturned, serialOffset), ReadAsciiAt(outBuf, bytesReturned, revOffset));
    }

    private static unsafe string? ReadAsciiAt(byte* buf, uint totalBytes, uint offset)
    {
        if (offset == 0 || offset >= totalBytes) return null;
        var len = 0;
        while (offset + len < totalBytes && buf[offset + len] != 0) len++;
        if (len == 0) return null;
        var s = System.Text.Encoding.ASCII.GetString(buf + offset, len).Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static bool TryEjectCore(string deviceId, string? rootPath)
    {
        try
        {
            if (ReadDeviceInstanceId(deviceId) is { } instanceId && CM_Locate_DevNodeW(out var devInst, instanceId, 0) == 0)
            {
                if (CM_Get_Parent(out var parentInst, devInst, 0) == 0 &&
                    CM_Request_Device_EjectW(parentInst, out _, IntPtr.Zero, 0, 0) == 0)
                    return true;

                if (CM_Request_Device_EjectW(devInst, out _, IntPtr.Zero, 0, 0) == 0)
                    return true;
            }
        }
        catch (Exception ex)
        {
            // Kept broad: the lookup fails with any HRESULT. A drive can still be ejected through its volume below.
            Debug.WriteLine($"Device eject request failed: {ex.Message}");
        }

        using var volume = OpenVolume(rootPath, GenericReadWrite);
        if (volume is null) return false;

        DeviceIoControl(volume, FsctlLockVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        DeviceIoControl(volume, FsctlDismountVolume, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        return DeviceIoControl(volume, IoctlStorageEjectMedia, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    // The raw volume behind a drive root such as "E:\", or null when the path is not one or it cannot be opened.
    private static SafeFileHandle? OpenVolume(string? rootPath, uint access)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return null;
        var driveLetter = rootPath.TrimEnd('\\');
        if (driveLetter.Length != 2 || driveLetter[1] != ':') return null;

        var handle = CreateFileW(@"\\.\" + driveLetter, access, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        return null;
    }

    private const uint GenericReadWrite = 0xC0000000;
    private const uint FileShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint IoctlStorageEjectMedia = 0x002D4808;
    private const uint FsctlLockVolume = 0x00090018;
    private const uint FsctlDismountVolume = 0x00090020;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint dnDevInst, char[] buffer, int bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Request_Device_EjectW(uint dnDevInst, out int pVetoType, IntPtr pszVetoName, int ulNameLength, uint ulFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    private static string GetString(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var val) && val is string s ? s.Trim() : string.Empty;

    private static string[] GetStringArray(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var val) && val is string[] arr ? arr : [];

    private static uint? GetUInt32(IReadOnlyDictionary<string, object> props, string key)
    {
        if (!props.TryGetValue(key, out var val) || val is null) return null;
        return val switch { uint u => u, int i when i >= 0 => (uint)i, _ => null };
    }

    private static string ExtractHardwareRevision(IReadOnlyList<string> hardwareIds)
    {
        foreach (var id in hardwareIds)
        {
            var idx = id.IndexOf("REV_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0 || idx + 8 > id.Length) continue;
            var raw = id.Substring(idx + 4, 4);
            if (int.TryParse(raw[..2], out var major) && int.TryParse(raw[2..], out var minor))
                return $"{major}.{minor}";
        }
        return string.Empty;
    }

    private static string FirstNonEmpty(params string?[] values) => AppleDeviceParser.FirstNonEmpty(values);
}
