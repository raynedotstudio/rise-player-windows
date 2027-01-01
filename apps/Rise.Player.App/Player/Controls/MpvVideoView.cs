using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Rise.Library.Native;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// The place of the video on the page. The shared <see cref="RiseScreen"/> draws it: on a surface this shows, or without a
/// graphics card as pictures this asks for.
/// </summary>
public partial class MpvVideoView : UserControl, IDisposable
{
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private readonly SwapChainPanel presenter = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherQueueTimer pictures;
    private readonly OnScreenWatcher onScreen;
    private MpvPlaybackService? attached;
    // Null while no video is open.
    private RiseScreen? screen;
    private long framesBefore;
    private bool disposed;

    // Without a graphics card
    private byte[] frame = [];
    private WriteableBitmap? bitmap;
    private Stream? bitmapStream;

    /// <summary>Counts the pictures shown, whichever way they are drawn.</summary>
    internal long ShownFrames => framesBefore + (screen?.Frames ?? 0);

    public static readonly DependencyProperty FitModeProperty = DependencyProperty.Register(
        nameof(FitMode), typeof(VideoFitMode), typeof(MpvVideoView), new PropertyMetadata(VideoFitMode.Fit,
            (sender, args) => ((MpvVideoView)sender).UpdateStretch()));

    public VideoFitMode FitMode
    {
        get => (VideoFitMode)GetValue(FitModeProperty);
        set => SetValue(FitModeProperty, value);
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
            FitScreen();
        };
        presenter.CompositionScaleChanged += (_, _) => FitScreen();
        pictures = DispatcherQueue.CreateTimer();
        pictures.Interval = TimeSpan.FromMilliseconds(33);
        pictures.OnTick(this, static view => view.ShowPicture());
        onScreen = new OnScreenWatcher(this, UpdateShown);
    }

    public void Attach(MpvPlaybackService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        ObjectDisposedException.ThrowIf(disposed, this);
        attached = service;
        service.ScreenOpened += OnScreenOpened;
        service.ScreenClosed += OnScreenClosed;
        Start(service);
    }

    private void OnScreenOpened(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => Start((MpvPlaybackService)sender!));

    private void OnScreenClosed(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(Stop);

    private void Start(MpvPlaybackService service)
    {
        // It may have gone again since this was asked for.
        if (disposed || screen is not null || service.Screen is not { } opened) return;
        screen = opened;
        presenter.Visibility = opened.IsOnCard.ToVisibility();
        image.Visibility = (!opened.IsOnCard).ToVisibility();
        service.ApplyVideoFit(FitMode);
        FitScreen();
        UpdateShown();
    }

    private void Stop()
    {
        if (screen is not { } closed) return;
        framesBefore += closed.Frames;
        screen = null;
        pictures.Stop();
        presenter.Show(0);
        presenter.Visibility = Visibility.Collapsed;
        image.Source = null;
        bitmapStream?.Dispose();
        bitmapStream = null;
        bitmap = null;
        frame = [];
    }

    private void UpdateShown()
    {
        if (screen is null) return;
        screen.Show(onScreen.IsOnScreen);
        if (onScreen.IsOnScreen && !screen.IsOnCard) pictures.Start();
        else pictures.Stop();
    }

    private void FitScreen()
    {
        if (screen is not { IsOnCard: true }) return;
        var (scaleX, scaleY) = (presenter.CompositionScaleX, presenter.CompositionScaleY);
        if (ActualWidth <= 0 || ActualHeight <= 0 || scaleX <= 0 || scaleY <= 0) return;
        RenderDiagnostics.Write($"present surface target {ActualWidth}x{ActualHeight} scale={scaleX}");
        try
        {
            var surface = screen.Fit((int)Math.Round(ActualWidth * scaleX), (int)Math.Round(ActualHeight * scaleY));
            if (surface == 0) return;
            presenter.Show(surface);
            Marshal.Release(surface);
        }
        catch (RiseCoreException ex) { attached?.ReportVideoFailure(ex.Message); }
    }

    private void UpdateStretch()
    {
        image.Stretch = Stretch.Fill;
        UpdateImageLayout();
        if (screen is not null) attached?.ApplyVideoFit(FitMode);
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

    private void ShowPicture()
    {
        if (screen is null || attached is not { IsDisposed: false } service) return;
        try
        {
            var (width, height) = service.PictureSize;
            var length = width * height * 4;
            if (frame.Length != length) frame = new byte[length];
            if (!screen.Read(frame, width, height)) return;
            if (bitmap is null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            {
                bitmapStream?.Dispose();
                bitmap = new WriteableBitmap(width, height);
                bitmapStream = bitmap.PixelBuffer.AsStream();
                image.Source = bitmap;
                UpdateImageLayout();
            }
            bitmapStream!.Position = 0;
            bitmapStream.Write(frame);
            bitmap.Invalidate();
        }
        catch (RiseCoreException ex)
        {
            pictures.Stop();
            service.ReportVideoFailure(ex.Message);
        }
    }

    internal bool CaptionNeedsLightForeground(double captionWidth, double captionHeight, bool overlayVisible, double? left = null)
    {
        // Video on the graphics card is not read back, so the caption is treated as sitting on dark footage.
        if (bitmap is null || frame.Length != bitmap.PixelWidth * bitmap.PixelHeight * 4 || image.Width <= 0 || image.Height <= 0) return true;
        var tint = overlayVisible ? 127d / 255 : 1;
        var region = new CaptionRegion(
            CaptionLeft: left ?? ActualWidth - captionWidth,
            CaptionWidth: captionWidth,
            CaptionHeight: captionHeight,
            ImageLeft: Canvas.GetLeft(image),
            ImageTop: Canvas.GetTop(image),
            ImageWidth: image.Width,
            ImageHeight: image.Height,
            Tint: tint);
        return RiseImaging.CaptionNeedsLightForeground(frame, bitmap.PixelWidth, bitmap.PixelHeight, region);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        GC.SuppressFinalize(this);
        onScreen.Dispose();
        if (attached is not null)
        {
            attached.ScreenOpened -= OnScreenOpened;
            attached.ScreenClosed -= OnScreenClosed;
        }
        // The service closes it, which may be later.
        screen?.Show(false);
        Stop();
        attached = null;
    }
}
