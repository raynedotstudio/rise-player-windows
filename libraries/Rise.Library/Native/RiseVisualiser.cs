using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Draws visualisations, one frame at a time. Calls may come from any thread.</summary>
public sealed unsafe class RiseVisualiser : IDisposable
{
    private readonly Lock gate = new();
    private nint handle;

    public RiseVisualiser() => Check(RiseNative.rise_visualiser_open(out handle));

    /// <summary>Changes how it draws. The members are those of <c>Changes</c> in <c>native/rise-core/src/visualiser</c>.</summary>
    public void Change(string changesJson)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            Check(RiseNative.rise_visualiser_change(handle, changesJson));
        }
    }

    /// <summary>
    /// Draws the next frame of an effect into <paramref name="output"/>, from a BGRA picture of the frequencies whose
    /// rows take <paramref name="stride"/> bytes. Gives how many bytes were drawn, 0 when there was nothing to draw.
    /// </summary>
    public int Draw(string effect, ReadOnlySpan<byte> frequencies, int width, int height, int stride, Span<byte> output)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            fixed (byte* from = frequencies)
            fixed (byte* to = output)
            {
                Check(RiseNative.rise_visualiser_draw(
                    handle, effect, from, (nuint)frequencies.Length, checked((nuint)width), checked((nuint)height), checked((nuint)stride),
                    to, (nuint)output.Length, out var drawn));
                return (int)drawn;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            RiseNative.rise_visualiser_close(handle);
            handle = 0;
        }
        GC.SuppressFinalize(this);
    }

    ~RiseVisualiser() => RiseNative.rise_visualiser_close(handle);
}
