using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;

namespace Rise.App.Player;

public sealed partial class AlbumArtView : UserControl
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, MaxWidth = 640, MaxHeight = 640 };
    private readonly Image video = new() { Stretch = Stretch.UniformToFill, MaxWidth = 640, MaxHeight = 640, Visibility = Visibility.Collapsed };
    private readonly StackPanel placeholder = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    // Same fallback glyph as the library album cards.
    private const string AlbumArtGlyph = "\uE8D6";
    private readonly OnScreenWatcher onScreen;
    private int request;
    private ICoverVideo? animatedCover;
    // A stream that drops out is opened again a few times, with a growing pause, before the still cover returns.
    private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8) };
    private int failures;
    private byte[]? lastArtworkData;
    // The media bar and the compact card show the cover at about 100 pixels.
    private const int CompactDecodeSize = 120;
    // The most the now playing page gives its cover (see MusicNowPlayingLayout).
    private static int FullDecodeSize => (int)(320 * Math.Max(1, Look.Current.PlayingCoverScale));

    /// <summary>The largest a cover is shown at, in physical pixels.</summary>
    internal static int LargestShownPixels() => (int)Math.Ceiling(FullDecodeSize * DisplayMetrics.SystemScale());

    public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(
        nameof(Artwork), typeof(byte[]), typeof(AlbumArtView), new PropertyMetadata(null, OnArtworkChanged));

    public byte[]? Artwork
    {
        get => (byte[]?)GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public static readonly DependencyProperty CoverAddressProperty = DependencyProperty.Register(
        nameof(CoverAddress), typeof(Uri), typeof(AlbumArtView), new PropertyMetadata(null, (sender, _) => ((AlbumArtView)sender).LoadAddress()));

    /// <summary>Where the cover is, for when there is no <see cref="Artwork"/>.</summary>
    public Uri? CoverAddress
    {
        get => (Uri?)GetValue(CoverAddressProperty);
        set => SetValue(CoverAddressProperty, value);
    }

    /// <summary>The cover's width over its height; 1 while there is none to measure.</summary>
    internal double Aspect { get; private set; } = 1;

    /// <summary>Whether its cover is there, or it has none to wait for.</summary>
    internal bool HasLoaded => Artwork is not { Length: > 0 } || image.Source is not null;

    internal event EventHandler? AspectChanged;

    private void SetAspect(double aspect)
    {
        if (Aspect == aspect) return;
        Aspect = aspect;
        AspectChanged?.Invoke(this, EventArgs.Empty);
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
    }

    private void ApplyAnimatedArt()
    {
        failures = 0;
        if (AnimatedArt is { } source && onScreen.IsOnScreen) StartAnimatedArt(source);
        else StopAnimatedArt();
    }

    private void ApplyAnimating()
    {
        animatedCover?.SetPlaying(IsAnimating);
    }

    // Plays animated art over the still cover, which stays until the first frame is ready. Paused media keeps the still
    // cover until playback starts; after that, pausing holds the current frame.
    private void StartAnimatedArt(Uri source, bool useSystemPlayer = false)
    {
        StopAnimatedArt();
        // The small size is in logical pixels, so it is doubled for screens that draw at up to 200%.
        ICoverVideo cover = !useSystemPlayer && LoopingCover.CanPlay(source)
            ? new LoopingCover(source)
            : new AnimatedCover(source, Compact ? CompactDecodeSize * 2 : LargestShownPixels());
        cover.Shown += () =>
        {
            if (cover != animatedCover) return;
            video.Source = cover.Picture;
            ShowVideo(true);
        };
        cover.Failed += error =>
        {
            if (cover != animatedCover) return;
            if (cover is LoopingCover)
            {
                AppLog.Append("render.log", $"Animated art needs the system's player: {error}");
                StartAnimatedArt(source, useSystemPlayer: true);
                return;
            }
            _ = RetryAnimatedArtAsync(source, error);
        };
        animatedCover = cover;
        if (IsAnimating) cover.SetPlaying(true);
    }

    private void ShowVideo(bool isShown)
    {
        video.Visibility = isShown.ToVisibility();
        image.Visibility = (!isShown).ToVisibility();
    }

    // The still cover shows while waiting; the art comes back if the same source is still wanted and still on screen.
    private async System.Threading.Tasks.Task RetryAnimatedArtAsync(Uri source, string error)
    {
        AppLog.Append("render.log", $"Animated art failed ({error}); attempt {failures + 1} of {RetryDelays.Length}.");
        StopAnimatedArt();
        if (failures >= RetryDelays.Length) return;
        await System.Threading.Tasks.Task.Delay(RetryDelays[failures++]);
        if (onScreen.IsOnScreen && AnimatedArt == source && animatedCover is null) StartAnimatedArt(source);
    }

    // Stops and releases any animated video so it does not keep decoding in the background.
    private void StopAnimatedArt()
    {
        ShowVideo(false);
        video.Source = null;
        animatedCover?.Dispose();
        animatedCover = null;
    }

    private static void OnArtworkChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((AlbumArtView)sender).LoadArtwork((byte[]?)args.NewValue);

    private void LoadAddress()
    {
        if (Artwork is { Length: > 0 }) return;
        var picture = CoverAddress is { } address ? LibraryHubController.ToBitmap(address, Compact ? CompactDecodeSize : FullDecodeSize) : null;
        image.Source = picture;
        placeholder.Visibility = (picture is null).ToVisibility();
        if (picture is null || picture.PixelWidth > 0) return;
        LibraryHubController.WhenFailed(picture, this, static (view, failed) =>
        {
            if (ReferenceEquals(view.image.Source, failed)) view.placeholder.Visibility = Visibility.Visible;
        });
    }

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
        if (data == null || data.Length == 0)
        {
            SetAspect(1);
            LoadAddress();
            return;
        }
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
                DecodePixelWidth = Compact ? CompactDecodeSize : FullDecodeSize,
                DecodePixelType = DecodePixelType.Logical,
            };
            await bitmap.SetSourceAsync(stream);
            if (version != request) return;
            image.Source = bitmap;
            SetAspect(bitmap.PixelHeight > 0 ? (double)bitmap.PixelWidth / bitmap.PixelHeight : 1);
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
