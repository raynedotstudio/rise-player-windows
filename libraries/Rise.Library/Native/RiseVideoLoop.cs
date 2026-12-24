using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>
/// A short silent video read one frame at a time, round and round. It takes a third of the memory of the system's full
/// media player. Calls may come from any thread, one at a time.
/// </summary>
public sealed unsafe class RiseVideoLoop : IDisposable
{
    private readonly Lock gate = new();
    private nint handle;

    /// <summary>Opens the MP4 file in <paramref name="file"/>. Throws when it cannot be decoded here.</summary>
    public RiseVideoLoop(ReadOnlySpan<byte> file)
    {
        fixed (byte* data = file)
        {
            Check(RiseNative.rise_video_loop_open(data, (nuint)file.Length, out var width, out var height, out handle));
            Width = (int)width;
            Height = (int)height;
        }
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>
    /// Decodes the next frame into <paramref name="pixels"/> as tightly packed opaque BGRA, and gives when it is due
    /// from the start of the video. After the last frame comes the first again.
    /// </summary>
    public TimeSpan Next(Span<byte> pixels)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            fixed (byte* data = pixels)
            {
                Check(RiseNative.rise_video_loop_next(handle, data, (nuint)pixels.Length, out var timeMs));
                return TimeSpan.FromMilliseconds(timeMs);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            RiseNative.rise_video_loop_close(handle);
            handle = 0;
        }
        GC.SuppressFinalize(this);
    }

    ~RiseVideoLoop() => RiseNative.rise_video_loop_close(handle);
}
