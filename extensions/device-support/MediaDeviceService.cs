using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
    private readonly DeviceCore core = bridge.Core;
    private readonly ConcurrentDictionary<string, MediaDeviceInfo> devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AppleDeviceLibrarySnapshot> snapshotCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    // Ejected here, but still in the lists the core sent before it knew. Guarded by gate.
    private readonly HashSet<string> ejectedIds = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? lifetime;
    // The number the core knows the running watch by.
    private uint? watch;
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

        if (snapshotCache.TryGetValue(deviceId, out var cached))
            snapshotCache[deviceId] = cached with { DeviceName = trimmed };
        // The new name comes back with the next list.
        if (watch is { } number)
            await core.RenameWatchedAsync(number, deviceId, trimmed).ConfigureAwait(false);
        return true;
    }

    public void Start()
    {
        lock (gate)
        {
            if (disposed || lifetime is not null) return;
            StartLocked();
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (disposed) return Task.CompletedTask;
            StopLocked();
            StartLocked();
        }

        // The list is empty until the devices are found again.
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
        if (!ejected) return false;

        lock (gate)
        {
            if (devices.TryRemove(deviceId, out _)) ejectedIds.Add(deviceId);
        }
        snapshotCache.TryRemove(deviceId, out _);
        DevicesChanged?.Invoke(this, EventArgs.Empty);
        if (watch is { } number)
            await core.EjectWatchedAsync(number, deviceId).ConfigureAwait(false);
        return true;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            StopLocked();
        }
    }

    private void StartLocked()
    {
        lifetime = new CancellationTokenSource();
        _ = WatchAsync(lifetime.Token);
    }

    private void StopLocked()
    {
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime = null;
        watch = null;
        devices.Clear();
        snapshotCache.Clear();
        ejectedIds.Clear();
    }

    // Takes over each new list of devices until it is stopped.
    private async Task WatchAsync(CancellationToken stopping)
    {
        try
        {
            var number = await core.StartWatchAsync(bridge.IconFolder).ConfigureAwait(false);
            await using var stop = stopping.Register(() => _ = core.StopWatchAsync(number)).ConfigureAwait(false);
            lock (gate)
            {
                if (stopping.IsCancellationRequested) return;
                watch = number;
            }

            ulong version = 0;
            while (await core.WaitForDevicesAsync(number, version).ConfigureAwait(false) is { } now)
            {
                // It also answers after a while without a change.
                if (now.Version == version) continue;
                version = now.Version;
                Apply(now.Devices, stopping);
            }
        }
        catch (Exception ex)
        {
            // Nothing awaits this. The page must still stop showing that it looks for devices.
            Debug.WriteLine($"Devices could not be watched: {ex}");
            if (!stopping.IsCancellationRequested) DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(IReadOnlyList<MediaDeviceInfo> found, CancellationToken stopping)
    {
        var removed = new List<MediaDeviceInfo>();
        lock (gate)
        {
            // A refresh or shutdown has replaced this list.
            if (stopping.IsCancellationRequested) return;

            var ids = found.Select(device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ejectedIds.IntersectWith(ids);
            foreach (var id in devices.Keys.Where(id => !ids.Contains(id)))
            {
                if (devices.TryRemove(id, out var gone)) removed.Add(gone);
                snapshotCache.TryRemove(id, out _);
            }
            foreach (var device in found.Where(device => !ejectedIds.Contains(device.Id)))
                devices[device.Id] = device;
        }

        foreach (var device in removed)
            DeviceRemoved?.Invoke(this, device);
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }
}
