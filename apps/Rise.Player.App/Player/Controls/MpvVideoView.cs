using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;

namespace Rise.App.Player;

public partial class MpvVideoView : UserControl, IDisposable
{
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private readonly SwapChainPanel presenter = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherQueueTimer renderTimer;
    private readonly int[] renderSize = new int[2];
    private readonly UIntPtr[] renderStride = new UIntPtr[1];
    private readonly GCHandle renderSizeHandle;
    private readonly GCHandle renderStrideHandle;
    private readonly IntPtr renderFormat;
    private readonly IntPtr noTimingWait;
    private Stream? bitmapStream;
    private readonly MpvNative.RenderParam[] renderParameters;
    private readonly OnScreenWatcher onScreen;
    private MpvPlaybackService? attached;
    // Null until mpv has started.
    private MpvPlaybackService? playback;
    private volatile GpuPresentSurface? presentSurface;
    private bool presentingOnGpu;
    private Thread? gpuRenderThread;
    private DispatcherQueue? uiDispatcher;
    private volatile bool gpuRenderRunning;
    private volatile bool gpuPresentActive;
    private byte[] nativeFrame = Array.Empty<byte>();
    private byte[] bitmapFrame = Array.Empty<byte>();
    private GCHandle frameHandle;
    private int width;
    private int height;
    private int stride;
    private bool disposed;
    private WriteableBitmap? bitmap;

    internal long PresentedFrames { get; private set; }
    private long gpuFrames;
    /// <summary>Counts the pictures shown, whichever way they are drawn.</summary>
    internal long ShownFrames => PresentedFrames + Interlocked.Read(ref gpuFrames);
    internal double RenderMilliseconds { get; private set; }

    public static readonly DependencyProperty FitModeProperty = DependencyProperty.Register(
        nameof(FitMode), typeof(VideoFitMode), typeof(MpvVideoView), new PropertyMetadata(VideoFitMode.Fit,
            (sender, args) => ((MpvVideoView)sender).UpdateStretch()));

    public VideoFitMode FitMode
    {
        get => (VideoFitMode)GetValue(FitModeProperty);
        set => SetValue(FitModeProperty, value);
    }

    private void UpdateStretch()
    {
        image.Stretch = Stretch.Fill;
        UpdateImageLayout();
        playback?.ApplyVideoFit(FitMode);
    }

    private void UpdateImageLayout()
    {
        var (targetWidth, targetHeight) = VideoLayout.GetSize(ActualWidth, ActualHeight,
            bitmap?.PixelWidth ?? ActualWidth, bitmap?.PixelHeight ?? ActualHeight, FitMode);
        image.Width = targetWidth;
        image.Height = targetHeight;
        Canvas.SetLeft(image, (ActualWidth - targetWidth) / 2);
        Canvas.SetTop(image, (ActualHeight - targetHeight) / 2);
    }

    public MpvVideoView()
    {
        var viewport = new Canvas();
        viewport.Children.Add(presenter);
        viewport.Children.Add(image);
        Content = viewport;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        SizeChanged += (_, _) =>
        {
            UpdateImageLayout();
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, ActualWidth, ActualHeight) };
            presenter.Width = ActualWidth;
            presenter.Height = ActualHeight;
            UpdatePresentSurface();
        };
        presenter.CompositionScaleChanged += (_, _) => UpdatePresentSurface();
        renderSizeHandle = GCHandle.Alloc(renderSize, GCHandleType.Pinned);
        renderStrideHandle = GCHandle.Alloc(renderStride, GCHandleType.Pinned);
        renderFormat = Marshal.StringToCoTaskMemUTF8("bgr0");
        noTimingWait = Marshal.AllocHGlobal(sizeof(int));
        Marshal.WriteInt32(noTimingWait, 0);
        renderParameters = new[]
        {
            new MpvNative.RenderParam(17, renderSizeHandle.AddrOfPinnedObject()),
            new MpvNative.RenderParam(18, renderFormat),
            new MpvNative.RenderParam(19, renderStrideHandle.AddrOfPinnedObject()),
            new MpvNative.RenderParam(20, IntPtr.Zero),
            new MpvNative.RenderParam(12, noTimingWait),
            new MpvNative.RenderParam(0, IntPtr.Zero)
        };
        renderTimer = DispatcherQueue.CreateTimer();
        renderTimer.Interval = TimeSpan.FromMilliseconds(33);
        renderTimer.Tick += RenderFrame;
        onScreen = new OnScreenWatcher(this, UpdateRenderTimer);
    }

    public void Attach(MpvPlaybackService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        ObjectDisposedException.ThrowIf(disposed, this);
        attached = service;
        service.RendererCreated += OnRendererCreated;
        service.RendererReleased += OnRendererReleased;
        if (service.HasRenderer) StartRendering(service);
    }

    private void OnRendererCreated(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => StartRendering((MpvPlaybackService)sender!));

    private void OnRendererReleased(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(StopRendering);

    private void StopRendering()
    {
        if (playback is null) return;
        SetPresenting(false);
        renderTimer.Stop();
        gpuRenderRunning = false;
        playback.WakeRenderer();
        gpuRenderThread?.Join();
        gpuRenderThread = null;
        playback = null;
        presentSurface?.Dispose();
        presentSurface = null;
        image.Source = null;
        bitmapStream?.Dispose();
        bitmapStream = null;
        bitmap = null;
        if (frameHandle.IsAllocated) frameHandle.Free();
        nativeFrame = bitmapFrame = [];
        width = height = 0;
    }

    private void StartRendering(MpvPlaybackService service)
    {
        // It may have gone again since this was asked for.
        if (disposed || playback != null || service.IsDisposed || !service.HasRenderer) return;
        playback = service;
        renderTimer.Interval = TimeSpan.FromMilliseconds(service.RendersOnGpu ? 16 : 33);
        UpdatePresentSurface();
        service.ApplyVideoFit(FitMode);
        StartGpuRenderThread();
        UpdateRenderTimer();
    }

    private void StartGpuRenderThread()
    {
        if (gpuRenderThread != null || playback is null) return;
        uiDispatcher = DispatcherQueue;
        gpuRenderRunning = true;
        gpuRenderThread = new Thread(GpuRenderLoop) { IsBackground = true, Name = "Rise video render" };
        gpuRenderThread.Start();
    }

    private volatile bool isShown;

    // Runs only mpv_render_* calls and presentation. Keeping every other libmpv call on the UI thread means
    // the render thread never waits on a thread that is waiting for it, which is the deadlock mpv's render API warns about.
    private void GpuRenderLoop()
    {
        while (gpuRenderRunning)
        {
            var service = playback;
            var surface = presentSurface;
            // Nobody sees the picture. mpv waits a fifth of a second for each one that is not taken, and every skip, seek
            // and question to it with that.
            if (!isShown && service is { IsDisposed: false })
            {
                service.SkipFrame();
                service.WaitForFrame();
                continue;
            }
            if (!gpuPresentActive || service == null || service.IsDisposed || surface == null)
            {
                Thread.Sleep(50);
                continue;
            }
            try
            {
                surface.TryPresent((texture, force) =>
                {
                    var isDrawn = service.RenderToTexture(surface.Owner, texture, force);
                    if (isDrawn) Interlocked.Increment(ref gpuFrames);
                    return isDrawn;
                });
            }
            catch (Exception ex)
            {
                gpuPresentActive = false;
                uiDispatcher?.TryEnqueue(() => service.ReportVideoRendererFailure(ex));
            }
            service.WaitForFrame();
        }
    }

    private void UpdatePresentSurface()
    {
        if (playback is not { RendersOnGpu: true, GpuDevice: { } device }) return;
        var scale = presenter.CompositionScaleX;
        if (ActualWidth <= 0 || ActualHeight <= 0 || scale <= 0 || presenter.CompositionScaleY <= 0) return;
        if (presentSurface is { } old && old.Owner != device)
        {
            presentSurface = null;
            old.Dispose();
        }
        presentSurface ??= new GpuPresentSurface(device, presenter);
        RenderDiagnostics.Write($"present surface target {ActualWidth}x{ActualHeight} scale={scale}");
        presentSurface.Resize((int)Math.Max(1, Math.Round(ActualWidth * scale)),
            (int)Math.Max(1, Math.Round(ActualHeight * presenter.CompositionScaleY)));
        playback.WakeRenderer();
    }

    private void UpdateRenderTimer()
    {
        isShown = onScreen.IsOnScreen;
        gpuPresentActive = presentingOnGpu && isShown;
        if (disposed || playback == null || playback.IsDisposed || !onScreen.IsOnScreen)
            renderTimer.Stop();
        else if (!renderTimer.IsRunning)
            renderTimer.Start();
    }

    private void RenderFrame(DispatcherQueueTimer sender, object args)
    {
        var service = playback;
        if (disposed || service == null || service.IsDisposed || !onScreen.IsOnScreen)
        {
            UpdateRenderTimer();
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            service.GetRenderSize(out var renderWidth, out var renderHeight);
            if (renderWidth <= 0 || renderHeight <= 0) return;
            if (service.RendersOnGpu)
            {
                if (presentSurface == null) UpdatePresentSurface();
                SetPresenting(true);
                return;
            }

            SetPresenting(false);
            if (renderWidth != width || renderHeight != height) ConfigureFrame(renderWidth, renderHeight);
            renderParameters[3] = new MpvNative.RenderParam(20, frameHandle.AddrOfPinnedObject());
            if (!service.Render(renderParameters)) return;
            if (!Rise.Library.Native.RiseImaging.TryCopyBgraOpaque(nativeFrame, stride, bitmapFrame, width, height)) return;

            if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            {
                bitmapStream?.Dispose();
                bitmap = new WriteableBitmap(width, height);
                bitmapStream = bitmap.PixelBuffer.AsStream();
                image.Source = bitmap;
                UpdateImageLayout();
            }
            bitmapStream!.Position = 0;
            bitmapStream.Write(bitmapFrame);
            bitmap.Invalidate();
            PresentedFrames++;
        }
        catch (Exception ex)
        {
            renderTimer.Stop();
            service.ReportVideoRendererFailure(ex);
        }
        finally
        {
            RenderMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
    }

    private void SetPresenting(bool onGpu)
    {
        if (presentingOnGpu == onGpu) return;
        presentingOnGpu = onGpu;
        gpuPresentActive = onGpu && onScreen.IsOnScreen;
        // A video is drawn on a thread of its own, and this only looks whether that still is so.
        renderTimer.Interval = TimeSpan.FromMilliseconds(onGpu ? 1000 : playback?.RendersOnGpu == true ? 16 : 33);
        presenter.Visibility = onGpu ? Visibility.Visible : Visibility.Collapsed;
        image.Visibility = onGpu ? Visibility.Collapsed : Visibility.Visible;
    }

    internal bool CaptionNeedsLightForeground(double captionWidth, double captionHeight, bool overlayVisible, double? left = null)
    {
        // Video on the GPU is not read back, so the caption is treated as sitting on dark footage.
        if (presentingOnGpu || bitmap == null || bitmapFrame.Length != width * height * 4 || image.Width <= 0 || image.Height <= 0) return true;
        var tint = overlayVisible ? 127d / 255 : 1;
        var region = new Rise.Library.Native.CaptionRegion(
            CaptionLeft: left ?? ActualWidth - captionWidth,
            CaptionWidth: captionWidth,
            CaptionHeight: captionHeight,
            ImageLeft: Canvas.GetLeft(image),
            ImageTop: Canvas.GetTop(image),
            ImageWidth: image.Width,
            ImageHeight: image.Height,
            Tint: tint);
        return Rise.Library.Native.RiseImaging.CaptionNeedsLightForeground(bitmapFrame, width, height, region);
    }

    private void ConfigureFrame(int newWidth, int newHeight)
    {
        if (frameHandle.IsAllocated) frameHandle.Free();
        width = newWidth;
        height = newHeight;
        stride = checked((width * 4 + 63) & ~63);
        nativeFrame = new byte[checked(stride * height)];
        bitmapFrame = new byte[checked(width * height * 4)];
        frameHandle = GCHandle.Alloc(nativeFrame, GCHandleType.Pinned);
        renderSize[0] = width;
        renderSize[1] = height;
        renderStride[0] = (UIntPtr)(uint)stride;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        GC.SuppressFinalize(this);
        renderTimer.Stop();
        onScreen.Dispose();
        if (attached != null)
        {
            attached.RendererCreated -= OnRendererCreated;
            attached.RendererReleased -= OnRendererReleased;
        }
        attached = null;
        playback = null;
        gpuRenderRunning = false;
        gpuPresentActive = false;
        gpuRenderThread?.Join();
        gpuRenderThread = null;
        presentSurface?.Dispose();
        presentSurface = null;
        if (frameHandle.IsAllocated) frameHandle.Free();
        renderSizeHandle.Free();
        renderStrideHandle.Free();
        Marshal.FreeCoTaskMem(renderFormat);
        Marshal.FreeHGlobal(noTimingWait);
        bitmapStream?.Dispose();
        bitmapStream = null;
        nativeFrame = Array.Empty<byte>();
        bitmapFrame = Array.Empty<byte>();
        image.Source = null;
        bitmap = null;
    }
}
