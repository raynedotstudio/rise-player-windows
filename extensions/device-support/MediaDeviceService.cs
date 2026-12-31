using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

internal interface IMediaDeviceService : IDisposable
{
    event EventHandler? DevicesChanged;
    event EventHandler<MediaDeviceGone>? DeviceRemoved;
    /// <summary>By name.</summary>
    IReadOnlyList<MediaDeviceInfo> GetDevices();
    MediaDeviceInfo? GetDevice(string id);
    /// <summary>What the page of an Apple device shows. Null when it is gone.</summary>
    Task<AppleDeviceDetails?> ReadDetailsAsync(string deviceId);
    Task<bool> RenameDeviceAsync(string deviceId, string newName);
    void Start();
    void Refresh();
    Task<bool> EjectDeviceAsync(string deviceId);
}

/// <summary>The devices that are plugged in, as <c>rise-player-core/rise-system/src/devices/watch.rs</c> finds them.</summary>
internal sealed class MediaDeviceService(DeviceHostBridge bridge) : IMediaDeviceService
{
    // One look for devices, until the next refresh.
    private sealed class Watch
    {
        public readonly CancellationTokenSource Stopping = new();
        // The number the core knows it by, once it runs.
        public readonly TaskCompletionSource<uint> Number = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile IReadOnlyList<MediaDeviceInfo> Devices = [];
    }

    private readonly DeviceCore core = bridge.Core;
    private readonly object gate = new();
    // Null before the start and after the end.
    private volatile Watch? watch;
    private bool disposed;

    public event EventHandler? DevicesChanged;
    public event EventHandler<MediaDeviceGone>? DeviceRemoved;

    public IReadOnlyList<MediaDeviceInfo> GetDevices() => watch?.Devices ?? [];

    public MediaDeviceInfo? GetDevice(string id) =>
        GetDevices().FirstOrDefault(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase));

    public async Task<AppleDeviceDetails?> ReadDetailsAsync(string deviceId) =>
        watch is { } now ? await core.ReadDetailsAsync(await now.Number.Task.ConfigureAwait(false), deviceId, Path.Combine(bridge.DataFolder, "wallpapers")).ConfigureAwait(false) : null;

    public async Task<bool> RenameDeviceAsync(string deviceId, string newName) =>
        // The new name comes back with the next list.
        watch is { } now && await core.RenameAsync(await now.Number.Task.ConfigureAwait(false), deviceId, newName).ConfigureAwait(false);

    public async Task<bool> EjectDeviceAsync(string deviceId)
    {
        if (watch is not { } now) return false;
        try { await bridge.ClosePathsUnderRootAsync(GetDevice(deviceId)?.RootPath).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // Closing the device's files is the player's side of it. If that fails Windows decides whether to eject.
            Debug.WriteLine($"Could not close files before eject: {ex}");
        }
        return await core.EjectAsync(await now.Number.Task.ConfigureAwait(false), deviceId).ConfigureAwait(false);
    }

    public void Start()
    {
        lock (gate)
        {
            if (!disposed && watch is null) StartLocked();
        }
    }

    public void Refresh()
    {
        lock (gate)
        {
            if (disposed) return;
            watch?.Stopping.Cancel();
            StartLocked();
        }

        // The list is empty until the devices are found again.
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            watch?.Stopping.Cancel();
            watch = null;
        }
    }

    private void StartLocked()
    {
        var started = watch = new Watch();
        _ = FollowAsync(started);
    }

    // Takes over each new list of devices until it is stopped.
    private async Task FollowAsync(Watch own)
    {
        var stopping = own.Stopping.Token;
        try
        {
            var number = await core.StartWatchAsync(bridge.IconFolder).ConfigureAwait(false);
            own.Number.SetResult(number);
            await using var stop = stopping.Register(() => _ = core.StopWatchAsync(number)).ConfigureAwait(false);

            ulong version = 0;
            while (await core.WaitForDevicesAsync(number, version).ConfigureAwait(false) is { } now && !stopping.IsCancellationRequested)
            {
                // It also answers after a while without a change.
                if (now.Version == version) continue;
                version = now.Version;
                own.Devices = now.Devices;
                foreach (var gone in now.Gone)
                    DeviceRemoved?.Invoke(this, gone);
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            // Nothing awaits this. The page must still stop showing that it looks for devices.
            Debug.WriteLine($"Devices could not be watched: {ex}");
            own.Number.TrySetException(ex);
            if (!stopping.IsCancellationRequested) DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
