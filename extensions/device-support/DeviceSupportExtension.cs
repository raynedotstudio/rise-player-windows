using System;
using System.Linq;
using System.Text.Json;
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
    private DispatcherQueue? uiQueue;

    public void Initialize(IExtensionHost host)
    {
        uiQueue = DispatcherQueue.GetForCurrentThread();
        bridge = new DeviceHostBridge(host);
        service = new MediaDeviceService();
        devicesViewModel = new DevicesViewModel(service, bridge, uiQueue);
        devicesViewModel.AppleDeviceRequested += (_, device) => OpenAppleDeviceDetails(device);

        service.BeforeEjectAsync = rootPath => bridge.ClosePathsUnderRootAsync(rootPath);
        service.DeviceRemoved += (_, removed) => _ = bridge.ClosePathsUnderRootAsync(removed.RootPath);
        service.DevicesChanged += (_, _) => bridge.Raise("devices.changed");
        service.Start();

        host.Handle("devices.list", _ =>
        {
            var items = service.GetDevices().Select(d =>
            {
                var (glyph, iconPath) = MediaDeviceItemViewModel.ResolveGlyphAndIconPath(d, bridge);
                return new
                {
                    id = d.Id,
                    name = d.Name,
                    glyph,
                    iconPath,
                    isAppleDevice = d.Kind == MediaDeviceKind.AppleDevice,
                    rootPath = d.RootPath,
                };
            }).ToArray();
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(items));
        });

        host.Handle("devices.openPage", _ => OnUiAsync(() =>
        {
            devicesPage ??= new DevicesPage(devicesViewModel, empty =>
                bridge.Raise(empty ? "devices.empty" : "devices.nonEmpty"));
            bridge.AttachView(PageSlot, devicesPage);
        }));

        host.Handle("devices.openDevice", payload => OnUiAsync(async () =>
        {
            if (payload is not { ValueKind: JsonValueKind.Object } obj ||
                !obj.TryGetProperty("id", out var idEl) ||
                idEl.GetString() is not { Length: > 0 } id)
                return;

            var info = service.GetDevice(id);
            if (info is null) return;
            var vm = new MediaDeviceItemViewModel(info, bridge);
            await devicesViewModel.OpenDeviceCommand.ExecuteAsync(vm);
        }));

        host.Handle("devices.eject", async payload =>
        {
            if (payload is not { ValueKind: JsonValueKind.Object } obj ||
                !obj.TryGetProperty("id", out var idEl) ||
                idEl.GetString() is not { Length: > 0 } id)
                return JsonSerializer.SerializeToElement(false);

            var info = service.GetDevice(id);
            var ok = await service.EjectDeviceAsync(id, info?.RootPath);
            if (ok)
                await bridge.ShowNoticeAsync(ResourceStrings.Get("Devices_SafeToDisconnect"), "\uF847");
            return JsonSerializer.SerializeToElement(ok);
        });

        host.Handle("devices.dispose", _ =>
        {
            service.Dispose();
            return Task.FromResult<JsonElement?>(null);
        });
    }

    private void OpenAppleDeviceDetails(MediaDeviceItemViewModel device)
    {
        if (service is null || bridge is null) return;
        if (service.GetDevice(device.Id) is null)
        {
            bridge.Raise("devices.navigateBack");
            return;
        }

        var detailsVm = new AppleDeviceDetailsViewModel(service, bridge, device);
        detailsVm.Ejected += (_, _) => bridge.Raise("devices.navigateBack");
        detailsVm.Disconnected += (_, _) => bridge.Raise("devices.navigateBack");
        var page = new AppleDeviceDetailsPage(detailsVm);
        bridge.AttachView(DetailsSlot, page);
        bridge.Raise("devices.navigateDetails");
    }

    private Task<JsonElement?> OnUiAsync(Action action)
    {
        if (uiQueue is null || uiQueue.HasThreadAccess)
        {
            action();
            return Task.FromResult<JsonElement?>(null);
        }

        var tcs = new TaskCompletionSource<JsonElement?>();
        uiQueue.TryEnqueue(() =>
        {
            try { action(); tcs.SetResult(null); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    private Task<JsonElement?> OnUiAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource<JsonElement?>();
        var run = async () =>
        {
            try { await action(); tcs.SetResult(null); }
            catch (Exception ex) { tcs.SetException(ex); }
        };
        if (uiQueue is null || uiQueue.HasThreadAccess) _ = run();
        else uiQueue.TryEnqueue(() => _ = run());
        return tcs.Task;
    }
}
