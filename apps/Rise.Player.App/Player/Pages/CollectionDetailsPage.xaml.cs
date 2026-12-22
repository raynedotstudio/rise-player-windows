using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>
/// The page for a collection of songs: an album (library, streaming or audio CD) or a playlist (saved, or a streaming
/// service's). Both get the same parallax hero (cover, title, actions over a tinted, faded background) and song list.
/// What differs lives in the Album and Playlist parts of this class:
/// <list type="bullet">
/// <item>An album links to its artist, offers Info, ripping (CDs) and more albums by the artist; its songs share its cover.</item>
/// <item>A playlist shows its description, a grid of its items' covers behind the hero, and each item's own cover.</item>
/// </list>
/// </summary>
public sealed partial class CollectionDetailsPage : UserControl
{
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly bool isPlaylist;
    // Loads the collection's songs and artwork; a saved playlist reloads on every visit so edits made elsewhere show.
    private Func<CancellationToken, Task> loadContent = _ => Task.CompletedTask;
    private bool reloadOnEveryVisit;
    private bool loadedOnce;
    // Set when a load has run to its end. One that leaving the page cancelled has not, and starts again on the way back.
    private bool loadFinished;
    private LibraryHubEntry[] tracks = [];
    // A streaming collection's songs, index for index with tracks; empty for files.
    private IReadOnlyList<MusicTrack> remoteTracks = [];
    // What Play queues before the songs are known: the collection's files, or its streaming link.
    private IReadOnlyList<string> playPaths = [];
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;

    private CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, string title, bool isPlaylist)
    {
        // Made before the page's XAML is, which binds to it.
        MusicVideos = new MusicVideosViewModel(viewModel);
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        this.isPlaylist = isPlaylist;

        TitleText.Text = title;
        TracksHeading.Text = Strings.Get(isPlaylist ? "PlaylistDetails_Items.Text" : "Hub_Tracks.Text");
        ItemList.ItemTemplate = (DataTemplate)Resources[isPlaylist ? "PlaylistSongRowTemplate" : "AlbumSongRowTemplate"];
        ArtistButton.Visibility = isPlaylist ? Visibility.Collapsed : Visibility.Visible;

        ApplyDefaultTextColor();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Hero.SizeChanged += (_, e) =>
        {
            HeroMedia.Height = Math.Max(HeroHeight, e.NewSize.Height) * 2.5;
            LayoutHeroCollage();
        };
        PlayButton.Click += OnPlayClick;
        ShuffleButton.Click += OnShuffleClick;
        ItemList.ItemClick += OnSongClick;
        AlbumArtImage.ImageOpened += async (_, _) =>
        {
            var sampled = AlbumArtImage.Source is BitmapImage { UriSource: { } uri }
                ? await ArtistArtColor.VibrantAccentAsync(uri)
                : await ArtistArtColor.SampleVibrantAccentAsync(AlbumArtImage);
            if (sampled is { } color && IsLoaded)
                SetPageBackground(color);
        };
    }

    /// <summary>The album shown, for the cover animation back to the page it was opened from; null for a playlist.</summary>
    internal LibraryHubEntry? Album { get; private set; }

    internal UIElement AlbumArtElement => AlbumArtFrame;

    /// <summary>The album's Music videos section; it stays empty, and so hidden, for a playlist.</summary>
    internal MusicVideosViewModel MusicVideos { get; }

    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    // Raised by the artist link and the menus' Show album and Show artist items, with the item whose album or artist
    // is wanted: a song row, or the album shown.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;
    public event EventHandler<Windows.UI.Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;
    public event EventHandler? RipSettingsRequested;

    internal void PlayContentSlideIn(double offset)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(260));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        foreach (var element in new FrameworkElement[] { HeroInfoPanel, TracksSection, MusicVideosSection, MoreAlbumsSection })
        {
            element.Opacity = 0;
            var transform = new TranslateTransform { X = offset };
            element.RenderTransform = transform;

            var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(fade, element);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);

            var slide = new DoubleAnimation { From = offset, To = 0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(slide, transform);
            Storyboard.SetTargetProperty(slide, "X");
            sb.Children.Add(slide);
        }
        sb.Begin();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!loadedOnce)
        {
            LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged);
            ApplyDefaultTextColor();
            LibraryHubController.StartAlbumArt(AlbumArtFrame);
        }
        else if (!reloadOnEveryVisit && !LoadWasCutShort)
        {
            return;
        }
        loadedOnce = true;
        Reload();
    }

    // Leaving the page cancels its load, and what had not arrived by then (music videos, more albums) would never
    // show on the way back. A load still running on the page is left to finish.
    private bool LoadWasCutShort => !loadFinished && loadCts is { IsCancellationRequested: true };

    // Starts loading the collection again, cancelling a load still in progress.
    private void Reload()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        loadFinished = false;
        viewModel.Run(async () =>
        {
            await loadContent(token);
            if (!token.IsCancellationRequested) loadFinished = true;
        });
    }

    private void ShowTracks(LibraryHubEntry[] entries)
    {
        tracks = entries;
        // The play button on each row starts the song the same way a click on the row does.
        foreach (var track in tracks) track.PlayCommand = new RelayCommand(() => PlaySong(track));
        ItemList.ItemsSource = tracks;
        EmptyView.IsOpen = isPlaylist && tracks.Length == 0;
        StatsText.Text = Stats();
    }

    private string Stats()
    {
        var runtime = LibraryHubRules.RuntimeLabel(TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks)));
        if (isPlaylist)
        {
            var count = tracks.Length.ToString(System.Globalization.CultureInfo.CurrentCulture);
            var items = Strings.Format(tracks.Length == 1 ? "PlaylistDetails_ItemCount_One.Text" : "PlaylistDetails_ItemCount_Many.Text", count);
            return $"{items} \u2022 {runtime}";
        }
        var songs = tracks.Length == 1 ? "1 song" : $"{tracks.Length} songs";
        var year = Album is { Year: > 0 } album ? $"{album.Year} \u2022 " : string.Empty;
        return $"{year}{songs} \u2022 {runtime}";
    }

    // Streaming songs play from the service, in this page's order; files are queued as files.
    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (remoteTracks.Count > 0) viewModel.Run(() => viewModel.OpenRemoteTracksAsync(remoteTracks, 0));
        else if (playPaths.Count > 0) viewModel.Run(() => viewModel.OpenAsync(playPaths, scanFolder: false));
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (remoteTracks.Count > 0)
            viewModel.Run(() => viewModel.OpenRemoteTracksAsync(remoteTracks.OrderBy(_ => Random.Shared.Next()).ToArray(), 0));
        else if (playPaths.Count > 0)
            viewModel.Run(() => viewModel.OpenShuffledAsync(playPaths));
    }

    // A streamed song's own link (its Spotify page, or its Apple Music page in the album's or playlist's storefront),
    // so its menu acts on that song alone. Songs without one get no path, and so no menu; clicking still plays them.
    private static IReadOnlyList<string> SongPaths(MusicTrack track, string collectionUrl)
    {
        if (SpotifyLinkParser.IsSpotifyUrl(collectionUrl) && SpotifyTrackUri.IsTrackId(track.SpotifyId))
            return new[] { SpotifyTrackUri.WebUrl(track.SpotifyId) };
        if (track.AppleMusicId is not { } songId || !AppleMusicTrackUri.IsSongId(songId)) return Array.Empty<string>();
        var storefront = AppleMusicLink.TryParse(collectionUrl, out var link) ? link.Storefront : AppleMusicLink.DefaultStorefront;
        return new[] { AppleMusicLink.SongUrl(songId, storefront) };
    }

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry song) PlaySong(song);
    }

    // Plays the song within the collection, so the songs after it follow.
    private void PlaySong(LibraryHubEntry song)
    {
        var index = Math.Max(0, Array.IndexOf(tracks, song));
        if (remoteTracks.Count == tracks.Length && index < remoteTracks.Count)
        {
            viewModel.Run(() => viewModel.OpenRemoteTracksAsync(remoteTracks, index));
            return;
        }
        var paths = tracks.Select(t => t.Paths[0]).ToArray();
        viewModel.Run(() => viewModel.SetQueuePathsAsync(paths, index));
    }

    private void ShowCoverImage(Uri cover)
    {
        var bitmap = LibraryHubController.ToBitmap(cover);
        AlbumArtImage.Source = bitmap;
        AlbumArtImage.Visibility = Visibility.Visible;
        AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void ShowHeroImage(Uri cover)
    {
        HeroImage.Source = LibraryHubController.ToBitmap(cover);
        HeroImage.Visibility = Visibility.Visible;
        StopHeroCollageAnimation();
        HeroCollage.Visibility = Visibility.Collapsed;
        FadeInElement(HeroMedia);
    }

    // Without an Apple colour, text follows the app theme so it stays readable in light and dark mode.
    private void ApplyDefaultTextColor()
    {
        if (sourceColor is not null) return;
        TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
    }

    // The source colour is Apple's background, or the cover's dominant colour when Apple has none.
    private void SetPageBackground(Windows.UI.Color source)
    {
        sourceColor = source;
        ApplyPageColours();
    }

    // Light theme gets a light tint with black text; dark theme gets a deep shade with white text.
    private void ApplyPageColours()
    {
        if (sourceColor is not { } source) return;
        var (background, text) = ArtistArtColor.ForTheme(source, ActualTheme == ElementTheme.Light);
        // Adaptive theme shows Apple's own colour across the page and window, so the generated variant is not used.
        var pageColour = settings.AdaptiveAppTheme ? source : background;
        FadeInBackground(pageColour);
        HeroFadeBottom.Color = pageColour;
        SetVideoFadeColour(pageColour);
        TextBrush.Color = text;
        TintRequested?.Invoke(this, pageColour);
        AppThemeRequested?.Invoke(this, ArtistArtColor.IsLight(source) ? ElementTheme.Light : ElementTheme.Dark);
    }

    internal void RestoreWindowThemeAndTint()
    {
        if (sourceColor is not null) ApplyPageColours();
        else ApplyDefaultTextColor();
    }

    private void OnAdaptiveSettingChanged(bool enabled) => ApplyPageColours();

    private void OnPageThemeChanged(FrameworkElement sender, object args)
    {
        if (sourceColor is null) ApplyDefaultTextColor();
        else ApplyPageColours();
    }

    // Fades the page colour in from transparent, and fades the hero into it so the title stays readable over the artwork.
    private void FadeInBackground(Windows.UI.Color color)
    {
        var animation = new ColorAnimation
        {
            From = PageTint.Color,
            To = color,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, PageTint);
        Storyboard.SetTargetProperty(animation, "Color");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    // The fade uses the page colour at increasing alpha, so it blends into the grid background.
    private void SetVideoFadeColour(Windows.UI.Color color)
    {
        var alphas = new byte[] { 0, 0x60, 0xC0, 0xFF };
        var stops = HeroVideoFadeBrush.GradientStops;
        for (int i = 0; i < stops.Count && i < alphas.Length; i++)
            stops[i].Color = Windows.UI.Color.FromArgb(alphas[i], color.R, color.G, color.B);
    }

    // Fades a media surface in once its first frame or cover is ready.
    private static void FadeInElement(FrameworkElement target)
    {
        var animation = new DoubleAnimation
        {
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    // Streams Apple Music animated art into a player element. The still picture stays underneath until the first frame is ready.
    private void StartAnimatedArt(Uri video, MediaPlayerElement player, UIElement still, FrameworkElement? fadeTarget = null, FrameworkElement? overlay = null)
    {
        ReleaseAnimatedArt(player);
        var mediaPlayer = new Windows.Media.Playback.MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = false,
        };
        mediaPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            still.Visibility = Visibility.Collapsed;
            player.Visibility = Visibility.Visible;
            if (overlay is not null) overlay.Visibility = Visibility.Visible;
            if (fadeTarget is not null) FadeInElement(fadeTarget);
        });
        mediaPlayer.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            still.Visibility = Visibility.Visible;
            player.Visibility = Visibility.Collapsed;
            if (overlay is not null) overlay.Visibility = Visibility.Collapsed;
        });

        player.SetMediaPlayer(mediaPlayer);
        mediaPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(video);
        mediaPlayer.Play();
    }

    // Stops streaming when the page is left so the video does not keep decoding in the background.
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        loadCts?.Cancel();
        ReleaseAnimatedArt(HeroVideo);
        HeroVideoFade.Visibility = Visibility.Collapsed;
        ReleaseAnimatedArt(AlbumArtVideo);
    }

    private static void ReleaseAnimatedArt(MediaPlayerElement element)
    {
        var player = element.MediaPlayer;
        if (player is null) return;
        player.Pause();
        element.SetMediaPlayer(null);
        player.Dispose();
    }

    // Pauses the header video while the hero is off screen, so decoding does not compete with scrolling.
    private void OnPageScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        HeroImageOffset.Y = -PageScroll.VerticalOffset * (1 - ParallaxFactor);
        SetPlayback(HeroVideo, PageScroll.VerticalOffset < Hero.ActualHeight);
    }

    private static void SetPlayback(MediaPlayerElement element, bool playing)
    {
        var player = element.MediaPlayer;
        if (player is null) return;
        var isPlaying = player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
        if (playing && !isPlaying) player.Play();
        else if (!playing && isPlaying) player.Pause();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var contentWidth = Math.Max(0, e.NewSize.Width - 112);
        var art = ResponsiveLayout.DetailArtworkSize(contentWidth);
        if (Math.Abs(AlbumArtFrame.Width - art) > 0.5)
        {
            AlbumArtFrame.Width = art;
            AlbumArtFrame.Height = art;
        }
        HeroMedia.Height = Math.Max(HeroHeight, Hero.ActualHeight) * 2.5;
        HeroMedia.Width = e.NewSize.Width;
        LayoutHeroCollage();
    }

    private static MenuFlyoutItem MenuItem(string text, string? glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);
}
