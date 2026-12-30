using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>Finds the devices nearby that can be cast to, until it is disposed.</summary>
internal sealed partial class CastingDevices : IDisposable
{
    private readonly Action<uint, CastDevicesSeen>? seen;
    private uint look;
    private bool isDisposed;

    /// <param name="changed">Called on <paramref name="dispatcher"/> when any of what this gives has changed.</param>
    internal CastingDevices(DispatcherQueue dispatcher, Action changed)
    {
        // It can be told of before its number is known, so the number is compared later, on this thread.
        seen = (number, devices) => dispatcher.TryEnqueue(() =>
        {
            if (isDisposed || number != look) return;
            Found = devices.Devices.Select(device => (device.Id, device.Name)).ToList();
            IsLooking = devices.IsLooking;
            changed();
        });
        RiseDesktop.DevicesSeen += seen;
        try
        {
            look = RiseDesktop.LookForDevices();
            IsLooking = true;
        }
        catch (Exception ex)
        {
            AppLog.Append("streaming.log", $"Casting devices could not be looked for: {ex.Message}");
            IsUnavailable = true;
        }
    }

    internal IReadOnlyList<(string Id, string Name)> Found { get; private set; } = [];

    internal bool IsLooking { get; private set; }

    internal bool IsUnavailable { get; }

    /// <summary>The device that is cast to.</summary>
    internal static string? ActiveId { get; private set; }

    /// <summary>Only files and plain web addresses can be given to another device.</summary>
    internal static bool CanCast(string? path) => path is not null && RiseDesktop.CanCast(path);

    internal static async Task CastAsync(string id, string name, string path)
    {
        ActiveId = null;
        var problem = await Task.Run(() => RiseDesktop.Cast(id, path));
        if (problem?.Detail is { } detail) AppLog.Append("streaming.log", $"A device did not take what was cast: {detail}");
        if (problem is not null)
            throw new InvalidOperationException(problem.Kind == CastProblemKind.Gone
                ? Strings.Get("Cast_Device_Unavailable.Text")
                : Strings.Format("Devices_Failed.Text", name));
        ActiveId = id;
    }

    internal static async Task DisconnectAsync()
    {
        ActiveId = null;
        if (await Task.Run(RiseDesktop.StopCasting) is { } problem)
            AppLog.Append("streaming.log", $"A casting device did not disconnect: {problem}");
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        RiseDesktop.DevicesSeen -= seen;
        if (!IsUnavailable) RiseDesktop.StopLooking(look);
    }
}
