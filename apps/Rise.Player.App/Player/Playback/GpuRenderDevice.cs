using SharpGen.Runtime;
using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Rise.App.Player;

// The Direct3D 11 device that mpv renders video into and that the video swap chain presents from.
internal sealed class GpuRenderDevice : IDisposable
{
    private GpuRenderDevice(ID3D11Device device, ID3D11DeviceContext context)
    {
        Device = device;
        Context = context;
    }

    internal ID3D11Device Device { get; }
    internal ID3D11DeviceContext Context { get; }

    // Hardware first, then the WARP software rasteriser, so machines without a usable GPU still get the GPU path.
    internal static GpuRenderDevice? TryCreate()
    {
        foreach (var driver in new[] { DriverType.Hardware, DriverType.Warp })
        {
            try
            {
                ID3D11Device? device;
                ID3D11DeviceContext? context;
                var result = D3D11.D3D11CreateDevice(null, driver, DeviceCreationFlags.BgraSupport, null!,
                    out device, out context);
                if (result.Success && device is not null && context is not null)
                {
                    using (var multithread = device.QueryInterface<ID3D11Multithread>())
                        multithread.SetMultithreadProtected(true);
                    RenderDiagnostics.Write($"d3d11 device created driver={driver}");
                    return new GpuRenderDevice(device, context);
                }
                RenderDiagnostics.Write($"d3d11 device failed driver={driver} hr=0x{result.Code:X8}");
                device?.Dispose();
                context?.Dispose();
            }
            catch (Exception ex) when (ex is COMException or SharpGenException)
            {
                RenderDiagnostics.Write($"d3d11 device exception driver={driver}: {ex.Message}");
            }
        }
        return null;
    }

    public void Dispose()
    {
        // What was let go of is only freed once the device has been told to finish with it.
        Context.ClearState();
        Context.Flush();
        using (var graphics = Device.QueryInterfaceOrNull<IDXGIDevice3>()) graphics?.Trim();
        Context.Dispose();
        Device.Dispose();
    }
}
