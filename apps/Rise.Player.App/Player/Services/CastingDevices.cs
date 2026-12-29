using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Windows.Devices.Enumeration;
using Windows.Media.Casting;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Rise.App.Player.Services;

/// <summary>Finds the devices nearby that Windows can cast to, until it is disposed.</summary>
internal sealed partial class CastingDevices : IDisposable
{
    private static CastingConnection? connection;
    private static MediaPlayer? player;

    private readonly List<(string Id, string Name)> found = [];
    private readonly DeviceWatcher? watcher;
    private bool isDisposed;

    /// <param name="changed">Called on <paramref name="dispatcher"/> when any of what this gives has changed.</param>
    internal CastingDevices(DispatcherQueue dispatcher, Action changed)
    {
        void Tell(Action update) => dispatcher.TryEnqueue(() =>
        {
            if (isDisposed) return;
            update();
            changed();
        });
        try
        {
            watcher = DeviceInformation.CreateWatcher(CastingDevice.GetDeviceSelector(CastingPlaybackTypes.Audio | CastingPlaybackTypes.Video));
            watcher.Added += (_, device) => Tell(() =>
            {
                if (!found.Exists(known => known.Id == device.Id)) found.Add((device.Id, device.Name));
            });
            // Without this the watcher does not say when one has gone.
            watcher.Updated += (_, _) => { };
            watcher.Removed += (_, device) => Tell(() => found.RemoveAll(known => known.Id == device.Id));
            watcher.EnumerationCompleted += (_, _) => Tell(() => IsLooking = false);
            IsLooking = true;
            watcher.Start();
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Casting devices could not be looked for: {ex.Message}");
            IsLooking = false;
            IsUnavailable = true;
        }
    }

    internal IReadOnlyList<(string Id, string Name)> Found => found;

    internal bool IsLooking { get; private set; }

    internal bool IsUnavailable { get; }

    /// <summary>The device that is cast to.</summary>
    internal static string? ActiveId { get; private set; }

    /// <summary>Only files and plain web addresses can be given to another device.</summary>
    internal static bool CanCast(string? path) =>
        !string.IsNullOrWhiteSpace(path) && (Path.IsPathFullyQualified(path) || Uri.TryCreate(path, UriKind.Absolute, out var url) && url.Scheme is "http" or "https");

    internal static async Task CastAsync(string id, string name, string path)
    {
        await DisconnectAsync();
        try
        {
            var device = await CastingDevice.FromIdAsync(id) ?? throw new InvalidOperationException(Strings.Get("Cast_Device_Unavailable.Text"));
            player = new MediaPlayer { Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path)) };
            connection = device.CreateCastingConnection();
            var result = await connection.RequestStartCastingAsync(player.GetAsCastingSource());
            if (result != CastingConnectionErrorStatus.Succeeded) throw new InvalidOperationException(Strings.Format("Devices_Failed.Text", name));
            ActiveId = id;
        }
        catch
        {
            await DisconnectAsync();
            throw;
        }
    }

    internal static async Task DisconnectAsync()
    {
        var (oldConnection, oldPlayer) = (connection, player);
        (connection, player, ActiveId) = (null, null, null);
        try
        {
            if (oldConnection is not null) await oldConnection.DisconnectAsync();
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"A casting device did not disconnect: {ex.Message}"); }
        oldConnection?.Dispose();
        oldPlayer?.Dispose();
    }

    public void Dispose()
    {
        isDisposed = true;
        try
        {
            if (watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"Looking for casting devices did not stop: {ex.Message}"); }
    }
}
