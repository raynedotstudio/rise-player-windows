using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>
/// Where the video of a player is seen. It draws by itself (<c>rise-player-core/rise-mpv/src/screen.rs</c>); the page only says how
/// large it is, and whether anybody can see it. A player can have one at a time, and it goes before the player does.
/// Calls may come from any thread.
/// </summary>
public sealed unsafe class RiseScreen : IDisposable
{
    private readonly Lock gate = new();
    private GCHandle listener;
    private nint handle;
    private long frames;

    /// <param name="failed">Told why the video cannot be drawn, on a thread of the pool.</param>
    public RiseScreen(RisePlayer player, Action<string> failed)
    {
        listener = GCHandle.Alloc(failed);
        try
        {
            Check(RiseNative.rise_screen_open(player.Handle, &OnFailed, GCHandle.ToIntPtr(listener), out var isOnCard, out handle));
            IsOnCard = isOnCard;
        }
        catch
        {
            listener.Free();
            throw;
        }
    }

    /// <summary>Whether <see cref="Fit"/> gives a surface to show. Otherwise <see cref="Read"/> gives the pictures.</summary>
    public bool IsOnCard { get; }

    /// <summary>
    /// Says how much of the page it takes up, in the pixels of the screen. Gives the <c>IDXGISwapChain1</c> to show from now
    /// on, which has to be released; 0 when there is none.
    /// </summary>
    public nint Fit(int width, int height)
    {
        lock (gate)
        {
            if (handle == 0) return 0;
            Check(RiseNative.rise_screen_fit(handle, (uint)Math.Max(1, width), (uint)Math.Max(1, height), out var surface));
            return surface;
        }
    }

    /// <summary>Says whether anybody can see it. Nobody can until this is called.</summary>
    public void Show(bool isShown)
    {
        lock (gate)
        {
            if (handle != 0) Check(RiseNative.rise_screen_show(handle, isShown));
        }
    }

    /// <summary>Has the picture drawn again though the video has no new one, as when its view has turned.</summary>
    public void Redraw()
    {
        lock (gate)
        {
            if (handle != 0) Check(RiseNative.rise_screen_redraw(handle));
        }
    }

    /// <summary>Draws the picture into <paramref name="pixels"/> as tightly packed opaque BGRA of this size.</summary>
    /// <returns>False when it is the one from before.</returns>
    public bool Read(Span<byte> pixels, int width, int height)
    {
        lock (gate)
        {
            if (handle == 0) return false;
            fixed (byte* data = pixels)
            {
                Check(RiseNative.rise_screen_read(handle, data, (nuint)pixels.Length, (uint)width, (uint)height, out var isNew));
                return isNew;
            }
        }
    }

    /// <summary>How many pictures have been drawn. Stays when it is closed.</summary>
    public long Frames
    {
        get
        {
            lock (gate) return handle == 0 ? frames : (long)RiseNative.rise_screen_frames(handle);
        }
    }

    /// <summary>Closes it, and with it the video that is open.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (handle == 0) return;
            frames = (long)RiseNative.rise_screen_frames(handle);
            RiseNative.rise_screen_close(handle);
            handle = 0;
            listener.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFailed(nint context, byte* why)
    {
        try
        {
            // Not from here: closing it waits for this thread.
            var text = Marshal.PtrToStringUTF8((nint)why) ?? "";
            if (GCHandle.FromIntPtr(context).Target is Action<string> failed) Task.Run(() => failed(text));
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the screen's thread.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
