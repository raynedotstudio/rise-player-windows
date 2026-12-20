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
    private readonly IReadOnlyList<IndexedMediaItem> libraryMusic;
    private readonly bool isDisc;
    private readonly bool isRemote;
    private bool ripping;
    private bool ripCompleted;
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;
    private List<LibraryHubEntry> moreInLibraryAlbums = new();
    private List<LibraryHubEntry> moreRemoteAlbums = new();
    private bool isStreamingSignedIn;
    private bool moreAlbumsReady;

    internal AlbumDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album, IEnumerable<IndexedMediaItem> libraryItems)
        : this(viewModel, settings, album, BuildLibraryTracks(album, libraryItems), disc: null, libraryItems: libraryItems)
    {
    }

    internal AlbumDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album,
        IReadOnlyList<LibraryHubEntry> albumTracks, AudioCdDisc? disc = null, IEnumerable<IndexedMediaItem>? libraryItems = null)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        this.album = album;
        this.disc = disc;
        libraryMusic = libraryItems?.Where(item => !LibraryHubRules.IsVideo(item)).ToArray() ?? Array.Empty<IndexedMediaItem>();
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
        if (album.Card.Cover is not null)
        {
            AlbumArtImage.Source = album.Card.Cover;
            AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        if (isRemote)
        {
            RemoteMediaBadge.Visibility = Visibility.Visible;
            AddToButton.Visibility = Visibility.Collapsed;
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
        AlbumArtImage.ImageOpened += async (_, _) =>
        {
            var sampled = await ArtistArtColor.SampleVibrantAccentAsync(AlbumArtImage);
            if (sampled is { } color && IsLoaded)
                SetPageBackground(color);
        };
    }

    private static LibraryHubEntry[] BuildLibraryTracks(LibraryHubEntry album, IEnumerable<IndexedMediaItem> libraryItems)
    {
        var albumPaths = new HashSet<string>(album.Paths, StringComparer.OrdinalIgnoreCase);
        return LibraryHubEntries.Build(LibraryHubKind.Songs, libraryItems
                .Where(item => !LibraryHubRules.IsVideo(item) && albumPaths.Contains(item.Path)), LibraryHiddenStore.Paths)
            .ToArray();
    }

    internal LibraryHubEntry Album => album;
    internal UIElement AlbumArtElement => AlbumArtFrame;

    internal bool TryStartBackAlbumArt(LibraryHubEntry target) =>
        LibraryHubController.TryStartBackAlbumArt(MoreAlbumsList, target);

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<string>? ArtistOpened;
    public event EventHandler<Windows.UI.Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;
    public event EventHandler? RipSettingsRequested;

    internal void PlayContentSlideIn(double offset)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(260));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var element in new FrameworkElement[] { HeroInfoPanel, TracksSection, MoreAlbumsSection })
        {
            element.Opacity = 0;
            var transform = new TranslateTransform { X = offset };
            element.RenderTransform = transform;

            var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, element);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);

            var slide = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { From = offset, To = 0, Duration = duration, EasingFunction = ease };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slide, transform);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slide, "X");
            sb.Children.Add(slide);
        }
        sb.Begin();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged);
        ApplyDefaultTextColor();
        LibraryHubController.StartAlbumArt(AlbumArtFrame);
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
            await LoadMoreAlbumsAsync(token);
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

    private async Task LoadMoreAlbumsAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(album.Artist)) return;

        var signedIn = StreamingSessionStore.IsSignedIn(StreamingProvider.Spotify)
            || StreamingSessionStore.IsSignedIn(StreamingProvider.AppleMusic);

        var remoteAlbums = signedIn
            ? await ArtistCardArtwork.LoadArtistAlbumsAsync(album.Artist, ct).ConfigureAwait(false)
            : Array.Empty<RemoteArtistAlbum>();
        if (ct.IsCancellationRequested) return;

        var libraryTitles = new HashSet<string>(
            libraryMusic
                .Where(i => string.Equals(i.Artist, album.Artist, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(i.Album))
                .Select(i => i.Album!),
            StringComparer.OrdinalIgnoreCase);
        libraryTitles.Add(album.Title);

        var filteredRemote = remoteAlbums
            .Where(r => !libraryTitles.Contains(r.Title))
            .Take(24)
            .ToArray();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (ct.IsCancellationRequested || !IsLoaded) return;

            isStreamingSignedIn = signedIn;
            moreInLibraryAlbums = LibraryHubEntries.Build(LibraryHubKind.Albums, libraryMusic, LibraryHiddenStore.Paths)
                .Where(entry =>
                    string.Equals(entry.Artist, album.Artist, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(entry.Title, album.Title, StringComparison.OrdinalIgnoreCase))
                .Take(24)
                .ToList();

            foreach (var entry in moreInLibraryAlbums)
            {
                entry.Card.SetSize(LibraryCardSize.Small);
                LibraryHubController.AttachCommands(entry, _ => PlayPaths(entry.Paths), _ => AlbumOpened?.Invoke(this, entry));
            }

            var remoteArtworks = new Dictionary<LibraryHubEntry, Uri>();
            moreRemoteAlbums = new List<LibraryHubEntry>(filteredRemote.Length);
            foreach (var remote in filteredRemote)
            {
                var entry = new LibraryHubEntry
                {
                    Title = remote.Title,
                    Artist = remote.Artist,
                    Year = remote.Year,
                    Paths = new[] { remote.Url },
                };
                entry.Card.SetSize(LibraryCardSize.Small);
                LibraryHubController.AttachCommands(entry, _ => PlayRemoteAlbum(remote.Url), _ => AlbumOpened?.Invoke(this, entry));
                moreRemoteAlbums.Add(entry);
                if (!string.IsNullOrWhiteSpace(remote.ArtworkUrl) && Uri.TryCreate(remote.ArtworkUrl, UriKind.Absolute, out var artUri))
                    remoteArtworks[entry] = artUri;
            }

            var hasInLibrary = moreInLibraryAlbums.Count > 0;
            var hasRemote = isStreamingSignedIn && moreRemoteAlbums.Count > 0;
            moreAlbumsReady = true;
            if (!hasInLibrary && !hasRemote)
            {
                MoreAlbumsSection.Visibility = Visibility.Collapsed;
                return;
            }

            // Only show the segmented control when both sections have albums; otherwise show the non-empty section directly.
            MoreAlbumsSwitch.Visibility = hasInLibrary && hasRemote ? Visibility.Visible : Visibility.Collapsed;
            MoreAlbumsSwitch.SelectedIndex = hasInLibrary ? 0 : 1;

            ApplyMoreAlbumsFilter();
            foreach (var entry in moreInLibraryAlbums)
                viewModel.Run(() => LoadMoreInLibraryAlbumArtAsync(entry, ct));
            foreach (var pair in remoteArtworks)
                LibraryHubController.ApplyCover(pair.Key.Card, pair.Value);
        });
    }

    private void ApplyMoreAlbumsFilter()
    {
        var wantInLibrary = !isStreamingSignedIn || MoreAlbumsSwitch.SelectedIndex == 0;
        var shown = wantInLibrary ? moreInLibraryAlbums : moreRemoteAlbums;
        var hasAnyAlbums = moreInLibraryAlbums.Count > 0 || (isStreamingSignedIn && moreRemoteAlbums.Count > 0);
        MoreAlbumsList.ItemsSource = shown;
        MoreAlbumsSection.Visibility = hasAnyAlbums ? Visibility.Visible : Visibility.Collapsed;
        MoreAlbumsList.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnMoreAlbumsSwitchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (moreAlbumsReady) ApplyMoreAlbumsFilter();
    }

    private void OnMoreAlbumClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry nextAlbum)
        {
            LibraryHubController.PrepareAlbumArt(sender as ListViewBase, nextAlbum);
            AlbumOpened?.Invoke(this, nextAlbum);
        }
    }

    private void OnMoreAlbumRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e.OriginalSource, MoreAlbumsList, e.GetPosition(MoreAlbumsList), LibraryHubKind.Albums, viewModel,
            showAlbum: title =>
            {
                if ((MoreAlbumsList.ItemsSource as IEnumerable<LibraryHubEntry>)?.FirstOrDefault(a => string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase)) is { } entry)
                    AlbumOpened?.Invoke(this, entry);
            },
            showArtist: artistName => ArtistOpened?.Invoke(this, artistName));

    private void PlayPaths(IReadOnlyList<string> paths) =>
        viewModel.Run(() => viewModel.OpenAsync(paths, scanFolder: false));

    private void PlayRemoteAlbum(string url)
    {
        viewModel.Run(async () =>
        {
            var collection = await StreamingService.Instance.ResolveCollectionAsync(url);
            if (collection.Tracks.Count == 0) return;
            var first = collection.Tracks[0];
            var playable = await StreamingService.Instance.ResolvePlayableUrlAsync(first);
            if (string.IsNullOrWhiteSpace(playable)) return;
            StreamingService.Instance.Register(playable, new RemoteTrackInfo(first.Title, first.Artist, first.Album, first.ArtworkUrl));
            await viewModel.OpenAsync(new[] { playable }, scanFolder: false);
        });
    }

    private async Task LoadMoreInLibraryAlbumArtAsync(LibraryHubEntry entry, CancellationToken ct)
    {
        var uri = await AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt);
        if (uri is null || ct.IsCancellationRequested || !IsLoaded) return;
        LibraryHubController.ApplyCover(entry.Card, uri);
    }
}
