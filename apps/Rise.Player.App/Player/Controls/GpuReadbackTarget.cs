using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Rise.App.Player;

// An offscreen render target and a CPU-readable copy, for the visualisers that draw on video frames in software.
internal sealed class GpuReadbackTarget : IDisposable
{
    private readonly ID3D11DeviceContext context;
    private readonly ID3D11Texture2D target;
    private readonly ID3D11Texture2D staging;

    internal GpuReadbackTarget(GpuRenderDevice device, int width, int height)
    {
        Owner = device;
        Width = width;
        Height = height;
        context = device.Context;
        target = device.Device.CreateTexture2D(Describe(width, height, ResourceUsage.Default, BindFlags.RenderTarget, CpuAccessFlags.None));
        staging = device.Device.CreateTexture2D(Describe(width, height, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read));
    }

    /// <summary>The renderer's device this was made with.</summary>
    internal GpuRenderDevice Owner { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal IntPtr Texture => target.NativePointer;

    // Copies the last rendered frame into destination as BGRA rows of destinationStride bytes.
    internal void CopyTo(byte[] destination, int destinationStride)
    {
        context.CopyResource(staging, target);
        context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped);
        try
        {
            var rowBytes = Width * 4;
            for (var row = 0; row < Height; row++)
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, row * (int)mapped.RowPitch), destination, row * destinationStride, rowBytes);
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    private static Texture2DDescription Describe(int width, int height, ResourceUsage usage, BindFlags bind, CpuAccessFlags access) => new()
    {
        Width = (uint)width,
        Height = (uint)height,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0),
        Usage = usage,
        BindFlags = bind,
        CPUAccessFlags = access
    };

    public void Dispose()
    {
        staging.Dispose();
        target.Dispose();
    }
}
