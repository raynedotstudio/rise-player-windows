using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;

namespace Rise.App.Player;

// Album page reached by clicking an album in the artist or albums hub. Mirrors the artist page: a parallax hero, then the tracks.
public sealed partial class AlbumDetailsPage : UserControl
{
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly LibraryHubEntry album;
    private LibraryHubEntry[] tracks;
    private IReadOnlyList<MusicTrack> remoteTracks = Array.Empty<MusicTrack>();
    private readonly AudioCdDisc? disc;
    private readonly bool isDisc;
    private readonly bool isRemote;
    private bool ripping;
    private bool ripCompleted;
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;

    internal AlbumDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album, IEnumerable<IndexedMediaItem> libraryItems)
        : this(viewModel, settings, album, BuildLibraryTracks(album, libraryItems))
    {
    }

    internal AlbumDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album,
        IReadOnlyList<LibraryHubEntry> albumTracks, AudioCdDisc? disc = null)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        this.album = album;
        this.disc = disc;
        tracks = albumTracks
            .OrderBy(t => t.TrackNumber)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        isDisc = album.Paths.Count > 0 && MediaSource.IsDisc(album.Paths[0]);
        isRemote = !isDisc && album.Paths.Count > 0 && MediaSource.IsStream(album.Paths[0]);

        TitleText.Text = album.Title;
        SubtitleText.Text = album.Artist;
        StatsText.Text = isRemote && tracks.Length == 0
            ? "Loading tracks..."
            : GetSubtext(album.Year, tracks.Length, TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks)));
        ItemList.ItemsSource = tracks;
        if (isRemote)
        {
            RemoteMediaBadge.Visibility = Visibility.Visible;
            AddToButton.Visibility = Visibility.Collapsed;
            if (album.Card.Cover is not null)
            {
                AlbumArtImage.Source = album.Card.Cover;
                AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
            }
        }
        if (isDisc)
        {
            AddToButton.Visibility = Visibility.Collapsed;
            ShareButton.Visibility = Visibility.Collapsed;
            ArtistButton.IsEnabled = false;
            RipButton.Visibility = Visibility.Visible;
            RipSettingsButton.Visibility = Visibility.Visible;
        }

        ApplyDefaultTextColor();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Hero.SizeChanged += (_, e) => HeroMedia.Height = Math.Max(HeroHeight, e.NewSize.Height) * 2.5;
        PlayButton.Click += OnPlayClick;
        PlayButton.Flyout = BuildPlayMenu();
        ShuffleButton.Click += OnShuffleClick;
        AddToButton.Flyout = BuildAddToMenu();
        ShareButton.Flyout = BuildShareMenu();
        ArtistButton.Click += OnArtistClick;
        ItemList.ItemClick += OnSongClick;
        ItemList.RightTapped += OnSongRightTapped;
    }

    private static LibraryHubEntry[] BuildLibraryTracks(LibraryHubEntry album, IEnumerable<IndexedMediaItem> libraryItems)
    {
        var albumPaths = new HashSet<string>(album.Paths, StringComparer.OrdinalIgnoreCase);
        return LibraryHubEntries.Build(LibraryHubKind.Songs, libraryItems
                .Where(item => !LibraryHubRules.IsVideo(item) && albumPaths.Contains(item.Path)), LibraryHiddenStore.Paths)
            .ToArray();
    }

    public event EventHandler<string>? ArtistOpened;
    public event EventHandler<Windows.UI.Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;
    public event EventHandler? RipSettingsRequested;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged);
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        viewModel.Run(async () =>
        {
            if (isRemote && tracks.Length == 0)
                await LoadRemoteTracksAsync(token);
            await LoadHeroAsync(token);
            await LoadAlbumInfoAsync(token);
        });
    }

    private async Task LoadRemoteTracksAsync(CancellationToken ct)
    {
        if (album.Paths.Count == 0) return;
        var collection = await StreamingService.Instance.ResolveCollectionAsync(album.Paths[0], ct);
        if (ct.IsCancellationRequested || collection.Tracks.Count == 0)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (tracks.Length == 0)
                    StatsText.Text = collection.Error ?? "No tracks available";
            });
            return;
        }

        remoteTracks = collection.Tracks;
        var mapped = collection.Tracks.Select((t, i) => new LibraryHubEntry
        {
            Title = t.Title,
            Artist = string.IsNullOrWhiteSpace(t.Artist) ? album.Artist : t.Artist,
            Album = string.IsNullOrWhiteSpace(t.Album) ? album.Title : t.Album,
            TrackNumber = (uint)(i + 1),
            Duration = t.Duration,
            Paths = new[] { album.Paths[0] },
        }).ToArray();

        DispatcherQueue.TryEnqueue(() =>
        {
            tracks = mapped;
            ItemList.ItemsSource = tracks;
            StatsText.Text = GetSubtext(album.Year, tracks.Length, TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks)));
            if (AlbumArtImage.Source is null &&
                collection.Tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.ArtworkUrl))?.ArtworkUrl is { } trackArt &&
                Uri.TryCreate(trackArt, UriKind.Absolute, out var artUri))
            {
                var bitmap = LibraryHubController.ToBitmap(artUri);
                AlbumArtImage.Source = bitmap;
                AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
                HeroImage.Source = bitmap;
                HeroImage.Visibility = Visibility.Visible;
                FadeInElement(HeroMedia);
            }
        });
    }

    private async Task LoadHeroAsync(CancellationToken ct)
    {
        // Optical discs already carry their cover from the lookup, so they skip the Apple animated art request.
        var appleMusicUrl = isRemote && album.Paths.Count > 0 && AppleMusicLinkParser.IsAppleMusicUrl(album.Paths[0])
            ? album.Paths[0]
            : null;
        var mediaTask = isDisc
            ? Task.FromResult<ArtistHeroMedia?>(null)
            : ArtistCardArtwork.LoadAlbumHeroMediaAsync(album.Title, album.Artist, settings, appleMusicUrl, ct);
        var coverTask = AlbumCardArtwork.LoadAsync(album, settings.CacheAlbumArt);
        await Task.WhenAll(mediaTask, coverTask);

        var media = await mediaTask;
        var cover = await coverTask;
        if (cover is null && isRemote)
        {
            var remoteArt = StreamingSectionViewModel.TryGetArtworkUrl(album, out var cardArt)
                ? cardArt
                : remoteTracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.ArtworkUrl))?.ArtworkUrl;
            if (Uri.TryCreate(remoteArt, UriKind.Absolute, out var remoteUri))
                cover = remoteUri;
        }
        var source = media?.BackgroundColor;
        if (source is null && cover is not null) source = await ArtistArtColor.DominantAsync(cover);

        // The page may have been left while art was loading. Applying now would start video on a detached page.
        if (!IsLoaded) return;

        // The colour is applied before the hero appears, so the image never shows on a bare background.
        if (source is { } color) SetPageBackground(color);
        if (cover is not null)
        {
            var bitmap = LibraryHubController.ToBitmap(cover);
            HeroImage.Source = bitmap;
            HeroImage.Visibility = Visibility.Visible;
            AlbumArtImage.Source = bitmap;
            AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
            FadeInElement(HeroMedia);
        }
        else
        {
            AlbumArtFrame.Visibility = Visibility.Collapsed;
        }
        if (media?.Video is { } video)
        {
            StartAnimatedArt(video, HeroVideo, HeroImage, fadeTarget: HeroMedia, overlay: HeroVideoFade);
            StartAnimatedArt(video, AlbumArtVideo, AlbumArtImage);
        }
    }

    // Loads Apple's album notes into the Info flyout. The button stays hidden when album info is off or Apple has no notes.
    private async Task LoadAlbumInfoAsync(CancellationToken ct)
    {
        if (!settings.AlbumInfo || isDisc) return;

        var appleMusicUrl = isRemote && album.Paths.Count > 0 && AppleMusicLinkParser.IsAppleMusicUrl(album.Paths[0])
            ? album.Paths[0]
            : null;
        var notes = await ArtistCardArtwork.LoadAlbumNotesAsync(album.Title, album.Artist, appleMusicUrl, ct);
        if (notes is null) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            AlbumInfoText.Blocks.Clear();
            AlbumInfoText.Blocks.Add(BioParser.ToParagraph(notes));
            AlbumInfoButton.Visibility = Visibility.Visible;
            CommandBar.InvalidateMeasure();
            CommandBar.UpdateLayout();
        });
    }

    // Without an Apple colour, text follows the app theme so it stays readable in light and dark mode.
    private void ApplyDefaultTextColor()
    {
        if (sourceColor is not null) return;
        if (Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var resource) && resource is SolidColorBrush brush)
            TextBrush.Color = brush.Color;
        else
            TextBrush.Color = ActualTheme == ElementTheme.Light ? Windows.UI.Color.FromArgb(255, 0x1A, 0x1A, 0x1A) : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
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

    private void OnAdaptiveSettingChanged(bool enabled) => ApplyPageColours();

    private void OnPageThemeChanged(FrameworkElement sender, object args)
    {
        if (sourceColor is null) ApplyDefaultTextColor();
        else ApplyPageColours();
    }

    // Fades the page colour in from transparent, and fades the hero into it so the title stays readable over the artwork.
    private void FadeInBackground(Windows.UI.Color color)
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.ColorAnimation
        {
            From = PageTint.Color,
            To = color,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
            EnableDependentAnimation = true,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, PageTint);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Color");
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    // The fade uses the page colour at increasing alpha, so it blends into the grid background.
    private void SetVideoFadeColour(Windows.UI.Color color)
    {
        var alphas = new byte[] { 0, 0x60, 0xC0, 0xFF };
        var stops = HeroVideoFadeBrush.GradientStops;
        for (int i = 0; i < stops.Count && i < alphas.Length; i++)
        {
            stops[i].Color = Windows.UI.Color.FromArgb(alphas[i], color.R, color.G, color.B);
        }
    }

    // Fades a media surface in once its first frame or cover is ready.
    private static void FadeInElement(FrameworkElement target)
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    // Streams Apple Music animated art into a player element. The still image stays underneath until the first frame is ready.
    private void StartAnimatedArt(Uri video, MediaPlayerElement player, Image still, FrameworkElement? fadeTarget = null, FrameworkElement? overlay = null)
    {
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
            player.Visibility = Visibility.Collapsed;
            if (overlay is not null) overlay.Visibility = Visibility.Collapsed;
        });

        player.SetMediaPlayer(mediaPlayer);
        mediaPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(video);
        mediaPlayer.Play();
    }

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        LibraryHubController.PrepareCard(args);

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

        var heroVisible = PageScroll.VerticalOffset < Hero.ActualHeight;
        SetPlayback(HeroVideo, heroVisible);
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
    }

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (!isDisc) ArtistOpened?.Invoke(this, album.Artist);
    }

    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args) => viewModel.Run(() => viewModel.OpenAsync(album.Paths, scanFolder: false));

    private void OnRipSettingsClick(object sender, RoutedEventArgs e) => RipSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnRipClick(object sender, RoutedEventArgs e)
    {
        if (disc is null || ripping) return;
        viewModel.Run(RipAsync);
    }

    private async Task RipAsync()
    {
        if (disc is null || ripping) return;
        var destination = await viewModel.PickFolderPathAsync();
        if (string.IsNullOrWhiteSpace(destination)) return;

        ripping = true;
        ripCompleted = false;
        RipButton.IsEnabled = false;
        RipStatusPanel.Visibility = Visibility.Visible;
        RipProgressBar.Visibility = Visibility.Visible;
        RipProgressBar.Value = 0;
        RipDoneIcon.Visibility = Visibility.Collapsed;
        RipStatusText.Text = Strings.Get("Cd_Ripping_Preparing.Text");
        try
        {
            await viewModel.RipAudioCdAsync(disc, destination, progress =>
                DispatcherQueue.TryEnqueue(() => ApplyRipProgress(progress)));
            ripCompleted = true;
            RipProgressBar.Value = 100;
            RipProgressBar.Visibility = Visibility.Collapsed;
            RipDoneIcon.Visibility = Visibility.Visible;
            RipStatusText.Text = Strings.Get("Cd_Ripped.Text");
        }
        catch
        {
            RipStatusPanel.Visibility = Visibility.Collapsed;
            throw;
        }
        finally
        {
            ripping = false;
            RipButton.IsEnabled = true;
        }
    }

    private void ApplyRipProgress(CdRipProgress progress)
    {
        if (ripCompleted) return;
        RipProgressBar.Value = Math.Clamp(progress.Percent, 0, 100);
        RipStatusText.Text = Strings.Format("Cd_Ripping.Text", progress.TrackNumber, progress.TrackCount, progress.TrackTitle);
    }

    private MenuFlyout BuildPlayMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(album.Paths, playNext: true)));
        return flyout;
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e) => viewModel.Run(() => viewModel.OpenShuffledAsync(album.Paths));

    // The shared Add to submenu, so the album page offers the same queue and playlist choices as the library menus.
    private MenuFlyout BuildAddToMenu()
    {
        var flyout = new MenuFlyout();
        LibraryContextMenu.AddToItems(flyout.Items, album.Title, album.Paths, viewModel);
        return flyout;
    }

    private MenuFlyout BuildShareMenu()
    {
        var flyout = new MenuFlyout();
        LibraryContextMenu.AddShareItems(flyout.Items, album, LibraryHubKind.Albums, viewModel);
        return flyout;
    }

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LibraryHubEntry song) return;
        if (isRemote)
        {
            var trackIndex = Array.IndexOf(tracks, song);
            if (trackIndex >= 0 && trackIndex < remoteTracks.Count)
            {
                var track = remoteTracks[trackIndex];
                viewModel.Run(async () =>
                {
                    var playable = await StreamingService.Instance.ResolvePlayableUrlAsync(track);
                    if (string.IsNullOrWhiteSpace(playable)) return;
                    StreamingService.Instance.Register(playable, new RemoteTrackInfo(track.Title, track.Artist, track.Album, track.ArtworkUrl));
                    await viewModel.OpenAsync(new[] { playable }, scanFolder: false);
                });
                return;
            }
        }
        var paths = tracks.Select(t => t.Paths[0]).ToArray();
        var index = Array.IndexOf(paths, song.Paths[0]);
        viewModel.Run(() => viewModel.SetQueuePathsAsync(paths, Math.Max(index, 0)));
    }

    // Track rows get the song menu. Show artist opens this album's artist, and Show album is left out since this page is that album.
    private void OnSongRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e.OriginalSource, ItemList, e.GetPosition(ItemList), LibraryHubKind.Songs, viewModel,
            showAlbum: null,
            showArtist: isDisc ? null : _ => ArtistOpened?.Invoke(this, album.Artist));

    private static string GetSubtext(uint year, int songsCount, TimeSpan duration)
    {
        var songs = songsCount == 1 ? "1 song" : $"{songsCount} songs";
        var runtime = LibraryHubRules.RuntimeLabel(duration);
        var prefix = year == 0 ? string.Empty : $"{year} \u2022 ";
        return $"{prefix}{songs} \u2022 {runtime}";
    }
}
