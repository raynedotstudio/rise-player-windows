using Microsoft.UI.Xaml.Controls;
using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Rise.App.Player;

// A flip-model swap chain on the shared device, shown through a SwapChainPanel. mpv renders straight into its back buffer.
internal sealed class GpuPresentSurface : IDisposable
{
    private readonly object gate = new();
    // A reference of its own, as the renderer lets go of its device before this hears of it.
    private readonly ID3D11Device device;
    private readonly SwapChainPanel panel;
    private IDXGISwapChain1? swapChain;
    private int width;
    private int height;
    private bool recreated;

    internal GpuPresentSurface(GpuRenderDevice device, SwapChainPanel panel)
    {
        Owner = device;
        this.device = device.Device.QueryInterface<ID3D11Device>();
        this.panel = panel;
    }

    /// <summary>The renderer's device this was made with.</summary>
    internal GpuRenderDevice Owner { get; }

    internal void Resize(int newWidth, int newHeight)
    {
        lock (gate)
        {
            if (swapChain is not null && newWidth == width && newHeight == height) return;
            width = newWidth;
            height = newHeight;
            DetachPanel();
            swapChain?.Dispose();
            swapChain = CreateSwapChain();
            SetPanelSwapChain(swapChain.NativePointer);
            recreated = true;
        }
    }

    // Renders one frame into the back buffer and presents it. The callback gets the buffer and whether it must redraw even without a new frame.
    internal bool TryPresent(Func<IntPtr, bool, bool> render)
    {
        lock (gate)
        {
            if (swapChain is null) return false;
            var force = recreated;
            recreated = false;
            using var backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0);
            if (!render(backBuffer.NativePointer, force)) return false;
            swapChain.Present(0, PresentFlags.None);
            return true;
        }
    }

    private IDXGISwapChain1 CreateSwapChain()
    {
        using var dxgiDevice = device.QueryInterface<IDXGIDevice1>();
        dxgiDevice.GetAdapter(out var adapter);
        using (adapter)
        using (var factory = adapter.GetParent<IDXGIFactory2>())
        {
            var description = new SwapChainDescription1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                SwapEffect = SwapEffect.FlipSequential,
                Scaling = Scaling.Stretch,
                AlphaMode = AlphaMode.Ignore
            };
            var chain = factory.CreateSwapChainForComposition(device, description);
            dxgiDevice.MaximumFrameLatency = 1;
            return chain;
        }
    }

    private void DetachPanel()
    {
        try { SetPanelSwapChain(IntPtr.Zero); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private void SetPanelSwapChain(IntPtr chain)
    {
        var native = WinRT.CastExtensions.As<ISwapChainPanelNative>(panel);
        Marshal.ThrowExceptionForHR(native.SetSwapChain(chain));
    }

    public void Dispose()
    {
        lock (gate)
        {
            DetachPanel();
            swapChain?.Dispose();
            swapChain = null;
            device.Dispose();
        }
    }
}

[ComImport, Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISwapChainPanelNative
{
    [PreserveSig]
    int SetSwapChain(IntPtr swapChain);
}
