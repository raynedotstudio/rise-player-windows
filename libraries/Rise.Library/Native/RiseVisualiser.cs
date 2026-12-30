using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>A picture as rows of BGRA from the top down.</summary>
public sealed record RisePicture(int Width, int Height, byte[] Pixels);

/// <summary>
/// A visualiser that follows what the app plays, and draws on a thread of its own. Making one takes a moment, so not on
/// the thread of the page. Calls may come from any thread.
/// </summary>
public sealed class RiseVisualiser : IDisposable
{
    private readonly Lock gate = new();
    private nint handle;

    public RiseVisualiser()
    {
        Check(RiseNative.rise_visual_open(out handle, out var surface));
        Surface = surface;
    }

    /// <summary>The <c>IDXGISwapChain1</c> to show. It has to be off the page before this is disposed of.</summary>
    public nint Surface { get; }

    /// <summary>Changes what it draws. The members are those of <c>Changes</c> in <c>native/rise-visual</c>.</summary>
    public void Change(string changesJson)
    {
        lock (gate)
        {
            if (handle != 0) Check(RiseNative.rise_visual_change(handle, changesJson));
        }
    }

    /// <summary>Tells it how large it is on the page, and how many of the screen's pixels are in one of the page's.</summary>
    public void Resize(double width, double height, double scale)
    {
        lock (gate)
        {
            if (handle != 0) Check(RiseNative.rise_visual_resize(handle, (float)width, (float)height, (float)scale));
        }
    }

    /// <summary>How many frames have been shown.</summary>
    public long Frames
    {
        get
        {
            lock (gate) return (long)RiseNative.rise_visual_frames(handle);
        }
    }

    /// <summary>
    /// Draws what a visualiser looks like, to made-up music and without showing it. Takes a second or so. The members are
    /// those of <c>Subject</c> in <c>native/rise-visual</c>.
    /// </summary>
    public static RisePicture Picture(string subjectJson)
    {
        Check(RiseNative.rise_visual_picture(subjectJson, out var width, out var height, out var pixels));
        return new RisePicture((int)width, (int)height, TakeBytes(pixels));
    }

    public void Dispose()
    {
        lock (gate)
        {
            RiseNative.rise_visual_close(handle);
            handle = 0;
        }
        GC.SuppressFinalize(this);
    }

    ~RiseVisualiser() => RiseNative.rise_visual_close(handle);
}
