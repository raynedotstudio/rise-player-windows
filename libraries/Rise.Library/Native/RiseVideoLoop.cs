using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>
/// A short silent video that plays round and round as a picture, on a thread of its own. It takes a third of the memory of
/// a full media player. Calls may come from any thread, except from what it calls.
/// </summary>
public sealed unsafe class RiseVideoLoop : IDisposable
{
    private readonly Lock gate = new();
    private GCHandle listener;
    private nint handle;

    /// <summary>
    /// Opens the MP4 file in <paramref name="file"/>, or if that is empty what is at <paramref name="address"/>. It is held
    /// until <see cref="Play"/>. Takes a moment, and throws when it cannot be decoded.
    /// </summary>
    /// <param name="most">How many pixels the longer side of a large video is made to have.</param>
    /// <param name="happened">
    /// Told null when there is a picture to <see cref="Take"/>, and otherwise why it plays no more. Comes on its own thread,
    /// and must not wait or throw.
    /// </param>
    public RiseVideoLoop(ReadOnlySpan<byte> file, string address, int most, Action<string?> happened)
    {
        listener = GCHandle.Alloc(happened);
        try
        {
            fixed (byte* data = file)
            {
                Check(RiseNative.rise_video_loop_open(data, (nuint)file.Length, address, (uint)most, &OnHappened,
                    GCHandle.ToIntPtr(listener), out var width, out var height, out handle));
                Width = (int)width;
                Height = (int)height;
            }
        }
        catch
        {
            listener.Free();
            throw;
        }
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Says where libmpv is, which plays what the system's own decoder cannot.</summary>
    public static void UsePlayer(string library) =>
        RiseCall.Invoke("mpv.useLibrary", new RiseArguments().Add("path", library), [], RisePlayerJson.Default.String);

    /// <summary>Plays, or holds the picture it is at.</summary>
    public void Play(bool isPlaying)
    {
        lock (gate)
        {
            if (handle != 0) Check(RiseNative.rise_video_loop_play(handle, isPlaying));
        }
    }

    /// <summary>Copies the picture to show now into <paramref name="pixels"/> as tightly packed opaque BGRA.</summary>
    /// <returns>False when there is no new one.</returns>
    public bool Take(Span<byte> pixels)
    {
        lock (gate)
        {
            if (handle == 0) return false;
            fixed (byte* data = pixels)
            {
                Check(RiseNative.rise_video_loop_take(handle, data, (nuint)pixels.Length, out var isNew));
                return isNew;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (handle == 0) return;
            // It tells nothing any more once this returns.
            RiseNative.rise_video_loop_close(handle);
            handle = 0;
            listener.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnHappened(nint context, byte* why)
    {
        try
        {
            (GCHandle.FromIntPtr(context).Target as Action<string?>)?.Invoke(Marshal.PtrToStringUTF8((nint)why));
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the video's thread.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
