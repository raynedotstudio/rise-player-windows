using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Windows.UI;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

internal enum HubPlayerAction
{
    Settings,
    Lyrics,
    Queue,
    Video,
}

internal sealed partial class HubMediaBar : UserControl
{

    private readonly IPlayerSettings settings;
    private int trackVersion;

    public HubMediaBar(PlayerViewModel viewModel, IPlayerSettings settings, PlayerMenus menus)
    {
        ViewModel = viewModel;
        this.settings = settings;
        InitializeComponent();
        Transport.Menus = menus;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        CoverView.AspectChanged += (_, _) => UpdateCardShape();
        ActualThemeChanged += (_, _) => RefreshArtworkTint();
        var hadTint = (Look.Current.BarTint, Look.Current.VideoTint, Look.Current.Tone);
        Look.Current.PropertyChanged += (_, _) =>
        {
            var hasTint = (Look.Current.BarTint, Look.Current.VideoTint, Look.Current.Tone);
            if (hadTint == hasTint) return;
            hadTint = hasTint;
            RefreshArtworkTint();
        };
        Transport.SettingsRequested += OnTransportSettingsRequested;
        Transport.LyricsRequested += OnTransportLyricsRequested;
        Transport.QueueRequested += OnTransportQueueRequested;
    }

    public event EventHandler? NowPlayingRequested;

    public event EventHandler<HubPlayerAction>? PlayerActionRequested;

    // Raised by the playing item's Show album and Show artist menu items, with that item.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    public PlayerViewModel ViewModel { get; }

    internal Windows.Foundation.Rect? CoverPlace => ArtworkCard.ActualWidth == 0 ? null
        : ArtworkCard.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, ArtworkCard.ActualWidth, ArtworkCard.ActualHeight));

    internal void Suspend() => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

    internal void Resume()
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        RefreshArtworkTint();
        UpdateCardShape();
    }

    private void OnNowPlayingClick(object sender, RoutedEventArgs e) => NowPlayingRequested?.Invoke(this, EventArgs.Empty);

    private void OnArtworkPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => ArtworkHoverOverlay.Opacity = 1;

    private void OnArtworkPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => ArtworkHoverOverlay.Opacity = 0;

    private void OnArtworkPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => ArtworkHoverOverlay.Opacity = 0.75;

    private void OnArtworkPointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => ArtworkHoverOverlay.Opacity = 1;

    // The playing item gets the menu its row in the library or a streaming list has, with what its media allows.
    private void OnNowPlayingRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (ViewModel.NowPlayingEntry() is not { } entry) return;
        var anchor = (UIElement)sender;
        LibraryContextMenu.ShowEntry(entry, anchor, e.GetPosition(anchor), entry.IsVideo ? LibraryHubKind.Videos : LibraryHubKind.Songs,
            ViewModel, MediaActions.All,
            showAlbum: item => ShowAlbumRequested?.Invoke(this, item),
            showArtist: item => ShowArtistRequested?.Invoke(this, item));
        e.Handled = true;
    }

    internal void SetSettingsChecked(bool isChecked) => Transport.SetSettingsChecked(isChecked);

    // The hub opens these in its sidebar.
    private void OnTransportSettingsRequested(object? sender, EventArgs e) => PlayerActionRequested?.Invoke(this, HubPlayerAction.Settings);

    private void OnTransportLyricsRequested(object? sender, EventArgs e) => PlayerActionRequested?.Invoke(this, HubPlayerAction.Lyrics);

    private void OnTransportQueueRequested(object? sender, EventArgs e) => PlayerActionRequested?.Invoke(this, HubPlayerAction.Queue);

    // The picture of what is opening can be made out behind the ring.
    internal static double ArtOpacity(bool isBusy) => isBusy ? 0.6 : 1.0;

    // A video shows its thumbnail.
    internal static Visibility PictureVisibility(MediaProperties? shown) =>
        (shown is { IsVideo: true } or { AlbumArt.Length: > 0 }).ToVisibility();

    // Slides the bar up from the bottom edge while fading it in.
    internal void PlayEnterAnimation(int beginMs = 0, bool forceReset = false)
    {
        if (forceReset || BarSurface.Opacity < 0.05)
        {
            BarOffset.Y = 140;
            BarSurface.Opacity = 0;
        }
        AnimateBar(to: 0, opacityTo: 1, durationMs: 320, beginMs: beginMs, easeOut: true);
    }

    // Slides the bar back down and fades it out, then runs onCompleted so the host can collapse.
    internal void PlayExitAnimation(Action onCompleted) =>
        AnimateBar(to: 140, opacityTo: 0, durationMs: 180, beginMs: 0, easeOut: true, onCompleted);

    private Storyboard? barStoryboard;

    private void AnimateBar(double to, double opacityTo, int durationMs, int beginMs = 0, bool easeOut = true, Action? onCompleted = null)
    {
        barStoryboard?.Stop();
        var duration = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var easing = new CubicEase { EasingMode = easeOut ? EasingMode.EaseOut : EasingMode.EaseIn };
        var beginTime = beginMs > 0 ? TimeSpan.FromMilliseconds(beginMs) : (TimeSpan?)null;
        var offset = new DoubleAnimation { From = BarOffset.Y, To = to, Duration = duration, EasingFunction = easing, BeginTime = beginTime, EnableDependentAnimation = true };
        var fade = new DoubleAnimation { From = BarSurface.Opacity, To = opacityTo, Duration = duration, EasingFunction = easing, BeginTime = beginTime, EnableDependentAnimation = true };
        Storyboard.SetTarget(offset, BarOffset);
        Storyboard.SetTargetProperty(offset, "Y");
        Storyboard.SetTarget(fade, BarSurface);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(offset);
        storyboard.Children.Add(fade);
        barStoryboard = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (barStoryboard != storyboard) return;
            barStoryboard = null;
            onCompleted?.Invoke();
        };
        storyboard.Play();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.VideoAspect)) UpdateCardShape();
        if (e.PropertyName != nameof(PlayerViewModel.Properties)) return;
        RefreshArtworkTint();
        UpdateCardShape();
    }

    private void OnBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width != e.PreviousSize.Width) UpdateCardShape();
    }

    private void OnVideoThumbnailOpened(object sender, RoutedEventArgs e) => UpdateCardShape();

    private double cardWidth;
    private Storyboard? cardStoryboard;

    // The picture's card takes the shape of the video or cover it shows. The size the decoder reports is the shape on
    // screen, rotation included; the thumbnail stands in until it is known.
    private void UpdateCardShape()
    {
        var aspect = ViewModel.Properties?.IsVideo != true ? CoverView.Aspect
            : ViewModel.VideoAspect > 0 ? ViewModel.VideoAspect
            : VideoThumbnailImage.Source is BitmapImage { PixelHeight: > 0 } thumbnail ? (double)thumbnail.PixelWidth / thumbnail.PixelHeight
            : 0;
        var width = MediaCardShape.Width(ArtworkCard.Height, aspect, BarSurface.ActualWidth);
        if (Math.Abs(width - cardWidth) < 0.5) return;
        var from = ArtworkCard.ActualWidth;
        cardWidth = width;
        cardStoryboard?.Stop();
        ArtworkCard.Width = width;
        // Nothing to grow from before the bar is first laid out.
        if (from <= 0) return;

        var animation = new DoubleAnimation
        {
            From = from,
            To = width,
            Duration = new Duration(TimeSpan.FromMilliseconds(260)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            // The title and controls beside the card move with it, so its layout has to change on each frame.
            EnableDependentAnimation = true,
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(animation, ArtworkCard);
        Storyboard.SetTargetProperty(animation, "Width");
        cardStoryboard = new Storyboard();
        cardStoryboard.Children.Add(animation);
        cardStoryboard.Play();
    }

    private void RefreshArtworkTint()
    {
        var version = ++trackVersion;
        _ = UpdateTrackArtworkAsync(ViewModel.Properties, version);
    }

    // Video has no embedded art, so the bar shows the video library thumbnail. The tint is sampled from whichever image is shown.
    private async Task UpdateTrackArtworkAsync(MediaProperties? properties, int version)
    {
        var (rawColor, uri) = await ArtistArtColor.ExtractMediaAccentAsync(
            properties,
            settings.CacheVideoThumbnails,
            settings.CacheAlbumArt);

        if (version != trackVersion) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (version != trackVersion) return;
            var tint = ArtistArtColor.BackgroundTint((properties?.IsVideo == true ? Look.Current.VideoTint : Look.Current.BarTint) ? rawColor : null, ActualTheme == ElementTheme.Light);
            VideoThumbnailImage.Source = uri is null || properties?.IsVideo != true ? null : new BitmapImage(uri) { DecodePixelWidth = 264, DecodePixelType = DecodePixelType.Logical };
            FadeTint(tint);
        });
    }

    // Fades the acrylic tint to the new colour, like the album page does, rather than snapping.
    private void FadeTint(Color to)
    {
        var animation = new ColorAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, TintBrush);
        Storyboard.SetTargetProperty(animation, "TintColor");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Play();
    }
}
