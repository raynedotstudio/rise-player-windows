using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;

namespace Rise.App.Player;

public sealed partial class AlbumArtView : UserControl
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, MaxWidth = 640, MaxHeight = 640 };
    private readonly MediaPlayerElement video = new() { AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, MaxWidth = 640, MaxHeight = 640, Visibility = Visibility.Collapsed };
    private readonly StackPanel placeholder = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    // Same fallback glyph as the library album cards.
    private const string AlbumArtGlyph = "\uE8D6";
    private readonly OnScreenWatcher onScreen;
    private int request;
    private bool videoOpened;
    private bool videoHasPlayed;
    // A stream that drops out is opened again a few times, with a growing pause, before the still cover returns.
    private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8) };
    private int failures;
    private byte[]? lastArtworkData;
    // The media bar and the compact card show the cover at about 100 pixels.
    private const int CompactDecodeSize = 120;

    public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(
        nameof(Artwork), typeof(byte[]), typeof(AlbumArtView), new PropertyMetadata(null, OnArtworkChanged));

    public byte[]? Artwork
    {
        get => (byte[]?)GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(
        nameof(Compact), typeof(bool), typeof(AlbumArtView), new PropertyMetadata(false, (sender, args) =>
        {
            var view = (AlbumArtView)sender;
            var compact = (bool)args.NewValue;
            view.placeholder.Children[0].SetValue(FontIcon.FontSizeProperty, compact ? 32d : 96d);
        }));

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    public static readonly DependencyProperty AnimatedArtProperty = DependencyProperty.Register(
        nameof(AnimatedArt), typeof(Uri), typeof(AlbumArtView), new PropertyMetadata(null, (sender, _) => ((AlbumArtView)sender).ApplyAnimatedArt()));

    /// <summary>Animated art (Apple Music motion art) played over the cover; null shows the still cover.</summary>
    public Uri? AnimatedArt
    {
        get => (Uri?)GetValue(AnimatedArtProperty);
        set => SetValue(AnimatedArtProperty, value);
    }

    public static readonly DependencyProperty IsAnimatingProperty = DependencyProperty.Register(
        nameof(IsAnimating), typeof(bool), typeof(AlbumArtView), new PropertyMetadata(true, (sender, _) => ((AlbumArtView)sender).ApplyAnimating()));

    /// <summary>True while the media plays; paused media holds the animated art still on its current frame.</summary>
    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    public AlbumArtView()
    {
        AutomationProperties.SetName(image, Strings.Get("Ui_Album_Art_Name.Text"));
        placeholder.Children.Add(new FontIcon { Glyph = AlbumArtGlyph, FontSize = 96, Opacity = 0.6 });
        var grid = new Grid();
        grid.Children.Add(image);
        grid.Children.Add(video);
        grid.Children.Add(placeholder);
        Content = grid;
        // The video decoder is released while the view is off screen and started again when it returns.
        onScreen = new OnScreenWatcher(this, ApplyAnimatedArt);
        video.SizeChanged += (_, _) => UpdateVideoClip();
        RegisterPropertyChangedCallback(CornerRadiusProperty, (_, _) => UpdateVideoClip());
    }

    // Video draws on its own swap chain, which a parent Border's rounded corners do not clip, so it is given a rounded
    // clip of its own, matching CornerRadius.
    private void UpdateVideoClip()
    {
        var visual = ElementCompositionPreview.GetElementVisual(video);
        var radius = (float)CornerRadius.TopLeft;
        if (radius <= 0)
        {
            visual.Clip = null;
            return;
        }
        var compositor = visual.Compositor;
        var geometry = compositor.CreateRoundedRectangleGeometry();
        geometry.Size = new Vector2((float)video.ActualWidth, (float)video.ActualHeight);
        geometry.CornerRadius = new Vector2(radius);
        visual.Clip = compositor.CreateGeometricClip(geometry);
    }

    private void ApplyAnimatedArt()
    {
        failures = 0;
        if (AnimatedArt is { } source && onScreen.IsOnScreen) StartAnimatedArt(source);
        else StopAnimatedArt();
    }

    private void ApplyAnimating()
    {
        var player = video.MediaPlayer;
        if (player is null) return;
        if (IsAnimating) player.Play();
        else player.Pause();
        ShowVideoWhenReady();
    }

    // The video covers the still once it has a frame to show, which it only has once it has played.
    private void ShowVideoWhenReady()
    {
        var showVideo = videoOpened && (IsAnimating || videoHasPlayed);
        videoHasPlayed |= showVideo;
        image.Visibility = showVideo ? Visibility.Collapsed : Visibility.Visible;
        video.Visibility = showVideo ? Visibility.Visible : Visibility.Collapsed;
    }

    // Plays animated art over the still cover. The still stays underneath until the first frame is ready.
    private void StartAnimatedArt(Uri source)
    {
        StopAnimatedArt();
        var mediaPlayer = new Windows.Media.Playback.MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = false,
        };
        mediaPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (mediaPlayer != video.MediaPlayer) return;
            videoOpened = true;
            ShowVideoWhenReady();
        });
        mediaPlayer.MediaFailed += (failedPlayer, args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (failedPlayer == video.MediaPlayer) _ = RetryAnimatedArtAsync(source, $"{args.Error}: {args.ErrorMessage}");
        });
        // Apple's streams do not always loop by themselves, so the end starts them again.
        mediaPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (mediaPlayer != video.MediaPlayer) return;
            mediaPlayer.PlaybackSession.Position = TimeSpan.Zero;
            if (IsAnimating) mediaPlayer.Play();
        });

        video.SetMediaPlayer(mediaPlayer);
        mediaPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(source);
        // Paused media keeps the still cover until playback starts; after that, pausing holds the current frame.
        if (IsAnimating) mediaPlayer.Play();
    }

    // The still cover shows while waiting; the art comes back if the same source is still wanted and still on screen.
    private async System.Threading.Tasks.Task RetryAnimatedArtAsync(Uri source, string error)
    {
        AppLog.Append("render.log", $"Animated art failed ({error}); attempt {failures + 1} of {RetryDelays.Length}.");
        StopAnimatedArt();
        if (failures >= RetryDelays.Length) return;
        await System.Threading.Tasks.Task.Delay(RetryDelays[failures++]);
        if (onScreen.IsOnScreen && AnimatedArt == source && video.MediaPlayer is null) StartAnimatedArt(source);
    }

    // Stops and releases any animated video so it does not keep decoding in the background.
    private void StopAnimatedArt()
    {
        var player = video.MediaPlayer;
        videoOpened = false;
        videoHasPlayed = false;
        video.Visibility = Visibility.Collapsed;
        image.Visibility = Visibility.Visible;
        if (player is null) return;
        player.Pause();
        video.SetMediaPlayer(null);
        player.Dispose();
    }

    private static void OnArtworkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((AlbumArtView)sender).LoadArtwork((byte[]?)args.NewValue);

    private async void LoadArtwork(byte[]? data)
    {
        if (data != null && lastArtworkData != null &&
            (ReferenceEquals(data, lastArtworkData) || (data.Length == lastArtworkData.Length && data.AsSpan().SequenceEqual(lastArtworkData))))
        {
            return;
        }
        lastArtworkData = data;
        var version = ++request;
        image.Source = null;
        placeholder.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(placeholder, null);
        if (data == null || data.Length == 0) return;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = Compact ? CompactDecodeSize : 640,
                DecodePixelType = Compact ? DecodePixelType.Logical : DecodePixelType.Physical,
            };
            await bitmap.SetSourceAsync(stream);
            if (version != request) return;
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
            HoverAnimation.FadeIn(image);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (version != request) return;
            ToolTipService.SetToolTip(placeholder, Strings.Get("Ui_Album_Art_Failed.Text"));
        }
    }
}
