using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Rise.Player.Extensions;

[assembly: RiseExtension(typeof(Rise.DeviceSupport.DeviceSupportExtension))]

namespace Rise.DeviceSupport;

public sealed class DeviceSupportExtension : IRiseExtension
{
    public const string PageSlot = "devices.page";
    public const string DetailsSlot = "devices.details";

    private MediaDeviceService? service;
    private DeviceHostBridge? bridge;
    private DevicesViewModel? devicesViewModel;
    private DevicesPage? devicesPage;
    private AppleDeviceDetailsPage? detailsPage;
    private DispatcherQueue? uiQueue;

    public void Initialize(IExtensionHost host)
    {
        uiQueue = DispatcherQueue.GetForCurrentThread();
        bridge = new DeviceHostBridge(host);
        service = new MediaDeviceService(bridge);
        devicesViewModel = new DevicesViewModel(service, bridge, uiQueue);
        devicesViewModel.AppleDeviceRequested += (_, device) => _ = OpenAppleDeviceDetailsAsync(device);

        service.BeforeEjectAsync = rootPath => bridge.ClosePathsUnderRootAsync(rootPath);
        service.DeviceRemoved += (_, removed) => _ = bridge.ClosePathsUnderRootAsync(removed.RootPath);
        service.DevicesChanged += (_, _) => bridge.Raise("devices.changed");
        service.Start();

        host.Handle("devices.list", _ =>
        {
            var items = service.GetDevices().Select(JsonNode? (d) =>
            {
                var (glyph, iconPath) = MediaDeviceItemViewModel.ResolveGlyphAndIconPath(d, bridge);
                return new JsonObject
                {
                    ["id"] = d.Id,
                    ["name"] = d.Name,
                    ["glyph"] = glyph,
                    ["iconPath"] = iconPath,
                    ["isAppleDevice"] = d.Kind == MediaDeviceKind.AppleDevice,
                    ["rootPath"] = d.RootPath,
                };
            }).ToArray();
            return Task.FromResult<JsonElement?>(DeviceJson.Element(new JsonArray(items)));
        });

        host.Handle("devices.openPage", _ => OnUiAsync(() =>
        {
            devicesPage ??= new DevicesPage(devicesViewModel, empty =>
                bridge.Raise(empty ? "devices.empty" : "devices.nonEmpty"));
            bridge.AttachView(PageSlot, devicesPage);
        }));

        host.Handle("devices.openDevice", payload => OnUiAsync(async () =>
        {
            if (ReadDeviceId(payload) is not { } id || service.GetDevice(id) is not { } info) return;
            var vm = new MediaDeviceItemViewModel(info, bridge);
            await devicesViewModel.OpenDeviceCommand.ExecuteAsync(vm);
        }));

        // Asked before the device page is replaced or the window closes. Answers false to stay.
        host.Handle("devices.confirmLeave", async _ =>
            DeviceJson.Element(detailsPage is null || await detailsPage.ConfirmLeaveAsync()));

        host.Handle("devices.eject", async payload =>
        {
            if (ReadDeviceId(payload) is not { } id)
                return DeviceJson.Element(false);

            var info = service.GetDevice(id);
            var ok = await service.EjectDeviceAsync(id, info?.RootPath);
            if (ok)
                await bridge.ShowNoticeAsync(ResourceStrings.Get("Devices_SafeToDisconnect"), "\uF847");
            return DeviceJson.Element(ok);
        });

        host.Handle("devices.dispose", _ =>
        {
            service.Dispose();
            return Task.FromResult<JsonElement?>(null);
        });
    }

    private async Task OpenAppleDeviceDetailsAsync(MediaDeviceItemViewModel device)
    {
        if (service is null || bridge is null) return;
        // A device being updated keeps its page, and opening another device's page would close it.
        if (detailsPage?.UpdatingDeviceId is { } updating)
        {
            if (string.Equals(updating, device.Id, StringComparison.OrdinalIgnoreCase))
            {
                bridge.Raise("devices.navigateDetails");
                return;
            }
            if (!await detailsPage.ConfirmLeaveAsync()) return;
        }
        if (service.GetDevice(device.Id) is null)
        {
            bridge.Raise("devices.navigateBack");
            return;
        }

        var detailsVm = new AppleDeviceDetailsViewModel(service, bridge, device);
        detailsVm.Ejected += (_, _) => bridge.Raise("devices.navigateBack");
        detailsVm.Disconnected += (_, _) => bridge.Raise("devices.navigateBack");
        detailsPage = new AppleDeviceDetailsPage(detailsVm);
        bridge.AttachView(DetailsSlot, detailsPage);
        bridge.Raise("devices.navigateDetails");
    }

    private static string? ReadDeviceId(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } request &&
        request.TryGetProperty("id", out var value) &&
        value.GetString() is { Length: > 0 } id
            ? id
            : null;

    private Task<JsonElement?> OnUiAsync(Action action) => OnUiAsync(() =>
    {
        action();
        return Task.CompletedTask;
    });

    private Task<JsonElement?> OnUiAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource<JsonElement?>();
        var run = async () =>
        {
            try { await action(); tcs.SetResult(null); }
            catch (Exception ex) { tcs.SetException(ex); }
        };
        if (uiQueue is null || uiQueue.HasThreadAccess) _ = run();
        // The queue refuses work once the window is closing. The caller must still get an answer.
        else if (!uiQueue.TryEnqueue(() => _ = run())) tcs.SetResult(null);
        return tcs.Task;
    }
}
