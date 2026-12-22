using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Playback;

namespace Rise.App.Player;

/// <summary>
/// Plays a looping, silent video as a picture. A MediaPlayerElement would put the video on a layer of its own, which
/// Windows does not round at the corners while a visualiser, another such layer, plays behind it. A picture is drawn and
/// rounded like any still cover. Frames stay on the graphics card all the way: the player draws into a texture, which is
/// copied into the picture. All members are for the UI thread.
/// </summary>
internal sealed class AnimatedCover : IDisposable
{
    private readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    private readonly MediaPlayer player;
    private readonly int maxSize;
    private Frame? frame;
    private SurfaceImageSource? picture;
    private ISurfaceImageSourceNative? pictureSurface;
    private volatile bool isDisposed;
    private int isDrawing;

    /// <param name="maxSize">The most pixels to draw along the longer side.</param>
    internal AnimatedCover(Uri source, int maxSize)
    {
        this.maxSize = maxSize;
        player = new MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = false,
            IsVideoFrameServerEnabled = true,
        };
        player.CommandManager.IsEnabled = false;
        player.VideoFrameAvailable += OnFrame;
        player.MediaFailed += (_, args) => ui.TryEnqueue(() =>
        {
            if (!isDisposed) Failed?.Invoke($"{args.Error}: {args.ErrorMessage}");
        });
        // Apple's streams do not always loop by themselves, so the end starts them again.
        player.MediaEnded += (_, _) => ui.TryEnqueue(() =>
        {
            if (isDisposed) return;
            player.PlaybackSession.Position = TimeSpan.Zero;
            if (IsPlaying) player.Play();
        });
        player.Source = Windows.Media.Core.MediaSource.CreateFromUri(source);
    }

    /// <summary>What to show; null until <see cref="Shown"/>.</summary>
    internal ImageSource? Picture => picture;

    internal bool IsPlaying { get; private set; }

    /// <summary>The first frame is on the picture, or on a new one after the graphics card was reset.</summary>
    internal event Action? Shown;

    internal event Action<string>? Failed;

    /// <summary>Plays, or holds the current frame.</summary>
    internal void SetPlaying(bool isPlaying)
    {
        IsPlaying = isPlaying;
        if (isPlaying) player.Play();
        else player.Pause();
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        player.VideoFrameAvailable -= OnFrame;
        player.Dispose();
        // A frame still being drawn lets go of these itself when it is done.
        if (Interlocked.Exchange(ref isDrawing, 1) == 0) Release();
    }

    // Comes on a thread of the media player's. A frame that arrives while the last one is still being drawn is left out.
    private void OnFrame(MediaPlayer sender, object args)
    {
        if (Interlocked.Exchange(ref isDrawing, 1) != 0) return;
        var isDrawn = false;
        try
        {
            frame ??= Frame.Create(sender.PlaybackSession, maxSize);
            sender.CopyFrameToVideoSurface(frame.Surface);
            isDrawn = true;
        }
        catch (Exception ex) when (IsLostFrame(ex))
        {
            // The player was closed under the frame, or the graphics card was reset. The next frame starts afresh.
            System.Diagnostics.Debug.WriteLine($"Animated cover frame lost: {ex.Message}");
            DropFrame();
        }
        if (!isDrawn)
        {
            FinishDrawing();
            return;
        }
        if (!ui.TryEnqueue(Show)) FinishDrawing();
    }

    // Only asks the graphics card for a copy, so the UI thread is held for a fraction of a millisecond.
    private void Show()
    {
        try
        {
            if (isDisposed || frame is null) return;
            var isNew = picture is null;
            if (isNew)
            {
                picture = new SurfaceImageSource(frame.Width, frame.Height, isOpaque: true);
                pictureSurface = WinRT.CastExtensions.As<ISurfaceImageSourceNative>(picture);
                using var device = frame.Device.Device.QueryInterface<IDXGIDevice>();
                Marshal.ThrowExceptionForHR(pictureSurface.SetDevice(device.NativePointer));
            }
            frame.CopyTo(pictureSurface!);
            if (isNew) Shown?.Invoke();
        }
        catch (Exception ex) when (IsLostFrame(ex))
        {
            System.Diagnostics.Debug.WriteLine($"Animated cover frame not shown: {ex.Message}");
            DropFrame();
            DropPicture();
        }
        finally
        {
            FinishDrawing();
        }
    }

    private static bool IsLostFrame(Exception ex) =>
        ex is COMException or SharpGenException or ObjectDisposedException or InvalidOperationException or ArgumentException;

    // Whoever clears isDrawing last lets go of everything, as Dispose leaves that to a frame still being drawn.
    private void FinishDrawing()
    {
        Volatile.Write(ref isDrawing, 0);
        if (isDisposed && Interlocked.Exchange(ref isDrawing, 1) == 0) Release();
    }

    private void DropFrame()
    {
        frame?.Dispose();
        frame = null;
    }

    private void DropPicture()
    {
        picture = null;
        pictureSurface = null;
    }

    private void Release()
    {
        DropFrame();
        DropPicture();
    }

    // The texture the media player draws each frame into.
    private sealed class Frame : IDisposable
    {
        private readonly ID3D11Texture2D texture;

        private Frame(GpuRenderDevice device, ID3D11Texture2D texture, IDirect3DSurface surface, int width, int height)
        {
            Device = device;
            this.texture = texture;
            Surface = surface;
            Width = width;
            Height = height;
        }

        internal GpuRenderDevice Device { get; }
        internal IDirect3DSurface Surface { get; }
        internal int Width { get; }
        internal int Height { get; }

        internal static Frame Create(MediaPlaybackSession session, int maxSize)
        {
            double width = Math.Max(1, session.NaturalVideoWidth), height = Math.Max(1, session.NaturalVideoHeight);
            var scale = Math.Min(1, maxSize / Math.Max(width, height));
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            var device = CoverDevice.Rent();
            ID3D11Texture2D? texture = null;
            try
            {
                texture = device.Device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)w,
                    Height = (uint)h,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                    // The media player draws with a device of its own.
                    MiscFlags = ResourceOptionFlags.Shared,
                });
                using var dxgi = texture.QueryInterface<IDXGISurface>();
                Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out var native));
                try
                {
                    return new Frame(device, texture, WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(native), w, h);
                }
                finally
                {
                    Marshal.Release(native);
                }
            }
            catch
            {
                texture?.Dispose();
                CoverDevice.Return();
                throw;
            }
        }

        // The picture is part of a larger surface that WinUI shares out, so where to draw comes with each update.
        internal void CopyTo(ISurfaceImageSourceNative target)
        {
            Marshal.ThrowExceptionForHR(target.BeginDraw(new SurfaceRect { Right = Width, Bottom = Height }, out var native, out var offset));
            try
            {
                using var surface = new IDXGISurface(native);
                using var destination = surface.QueryInterface<ID3D11Texture2D>();
                Device.Context.CopySubresourceRegion(destination, 0, (uint)offset.X, (uint)offset.Y, 0, texture, 0);
            }
            finally
            {
                Marshal.ThrowExceptionForHR(target.EndDraw());
            }
        }

        public void Dispose()
        {
            Surface.Dispose();
            texture.Dispose();
            CoverDevice.Return();
        }
    }

    // One graphics device for every cover on show, as each device takes several megabytes. It goes with the last cover.
    private static class CoverDevice
    {
        private static readonly Lock Gate = new();
        private static GpuRenderDevice? device;
        private static int users;

        internal static GpuRenderDevice Rent()
        {
            lock (Gate)
            {
                // A device that was reset stays unusable. Frames still holding it fail, and rent the new one.
                if (device is not null && device.Device.DeviceRemovedReason.Failure) device = null;
                device ??= GpuRenderDevice.TryCreate() ?? throw new InvalidOperationException("No graphics device for animated covers.");
                users++;
                return device;
            }
        }

        internal static void Return()
        {
            lock (Gate)
            {
                if (--users > 0) return;
                device?.Dispose();
                device = null;
            }
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);
}

[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SurfacePoint
{
    public int X;
    public int Y;
}

[ComImport, Guid("e4cecd6c-f14b-4f46-83c3-8bbda27c6504"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISurfaceImageSourceNative
{
    [PreserveSig]
    int SetDevice(IntPtr dxgiDevice);

    [PreserveSig]
    int BeginDraw(SurfaceRect update, out IntPtr surface, out SurfacePoint offset);

    [PreserveSig]
    int EndDraw();
}
