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
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

// Artist page reached by clicking an artist in the hub. Shows a hero with Play/Shuffle and that artist's albums.
public sealed partial class HubArtistDetailsPage : UserControl
{
    // The hero image moves at a fraction of the scroll speed to give a parallax effect.
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly string artistName;
    private readonly IReadOnlyList<string> artistPaths;
    private readonly IReadOnlyList<LibraryHubEntry> albums;
    private readonly IReadOnlyList<LibraryHubEntry> songs;
    private readonly List<LibraryHubEntry> displayedSongs;
    private readonly List<IndexedMediaItem> libraryMusic;
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;

    // Raised when a related artist is clicked, so the hub can open that artist's page.
    public event EventHandler<string>? ArtistOpened;

    // Raised when an album is clicked, so the hub can open that album's page.
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    // Raised by the song menu's Show album item, with the song the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;

    // Raised with the artist colour pulled from Apple Music, so the hub can tint the window behind the navigation.
    public event EventHandler<Windows.UI.Color>? TintRequested;
    public event EventHandler<ElementTheme>? AppThemeRequested;

    private bool scrollToInfoOnLoad;
    private List<LibraryHubEntry> relatedArtists = new();

    // The artist on the streaming service the page was opened from, when it was opened from one of that service's
    // items: its id tells apart artists who share a name. Null when the page was opened by name alone.
    internal StreamingArtistRef? ServiceArtist { get; }

    internal HubArtistDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, string artistName, IEnumerable<IndexedMediaItem> libraryItems, StreamingArtistRef? serviceArtist = null)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        this.artistName = artistName;
        ServiceArtist = serviceArtist;
        libraryMusic = libraryItems.Where(i => !LibraryHubRules.IsVideo(i)).ToList();

        var tracks = libraryMusic
            .Where(i => string.Equals(i.Artist, artistName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        artistPaths = tracks.Select(t => t.Path).ToList();
        ShareButton.Flyout = BuildShareMenu();

        // Albums come from the same aggregation as the Albums hub, limited to this artist's files.
        albums = LibraryHubEntries.Build(viewModel.HubCatalog, LibraryHubKind.Albums, scope: new HubScope(Artist: artistName))
            .OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        // Commands are set before the cards bind, because the bindings do not refresh when a command is assigned later.
        foreach (var album in albums)
            LibraryHubController.AttachCommands(album, a => PlayPaths(a.Paths), a => AlbumOpened?.Invoke(this, a));
        songs = LibraryHubEntries.Build(viewModel.HubCatalog, LibraryHubKind.Songs, scope: new HubScope(Artist: artistName))
            .OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        ArtistName.Text = artistName;
        AlbumsList.ItemsSource = albums;
        // Songs are grouped by album, in track-number order within each album.
        var albumGroups = songs
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Album) ? "Unknown album" : s.Album, StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new LibraryHubGroup(g.Key, g.OrderBy(s => s.TrackNumber).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)))
            .ToList();
        displayedSongs = albumGroups.SelectMany(g => g).ToList();
        // The play button on each row starts the song the same way a click on the row does.
        foreach (var song in displayedSongs) song.PlayCommand = new RelayCommand(() => PlaySong(song));
        SongsList.ItemsSource = new CollectionViewSource { IsSourceGrouped = true, Source = albumGroups }.View;
        StatsText.Text = LibraryHubRules.StatsText(songs.Count, albums.Count, MainGenre(), TimeSpan.FromTicks(songs.Sum(s => s.Duration.Ticks)));
        // Artists without songs in the library get no discography section, stats or command bar.
        var hasSongs = songs.Count > 0;
        DiscographySection.Visibility = hasSongs ? Visibility.Visible : Visibility.Collapsed;
        StatsText.Visibility = hasSongs ? Visibility.Visible : Visibility.Collapsed;
        CommandBar.Visibility = hasSongs ? Visibility.Visible : Visibility.Collapsed;
        ContentSwitch.SelectionChanged += OnContentSwitchChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Hero.SizeChanged += (_, e) => HeroMedia.Height = Math.Max(HeroHeight, e.NewSize.Height) * 2.5;
    }

    // Stops streaming when the page is left so the video does not keep decoding in the background.
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        loadCts?.Cancel();
        var player = HeroVideo.MediaPlayer;
        if (player is null) return;
        player.Pause();
        HeroVideo.SetMediaPlayer(null);
        player.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged);
        ApplyDefaultTextColor();
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        viewModel.Run(async () =>
        {
            await LoadHeroAsync(token);
            await LoadAlbumCoversAsync();
        });
        viewModel.Run(() => LoadRelatedArtistsAsync(token));
        viewModel.Run(() => LoadArtistInfoAsync(token));
        if (scrollToInfoOnLoad) ScrollToArtistInfo();
    }

    // Loads the Apple biography into the Info flyout. Skipped, and the button hidden, when artist info is off.
    private async Task LoadArtistInfoAsync(CancellationToken ct)
    {
        if (!settings.ArtistInfo)
        {
            HeroInfoButton.Visibility = Visibility.Collapsed;
            return;
        }

        HeroInfoButton.Visibility = Visibility.Visible;
        CommandBar.InvalidateMeasure();
        CommandBar.UpdateLayout();
        var bio = await ArtistCardArtwork.LoadBioAsync(artistName, ct);
        ArtistInfoText.Blocks.Clear();
        ArtistInfoText.Blocks.Add(BioParser.ToParagraph(bio ?? Strings.Get("Hub_Artist_NoBio.Text")));
    }

    // Called before the page is shown, so the info flyout opens once the layout exists.
    public void ScrollToArtistInfoOnLoad() => scrollToInfoOnLoad = true;

    // Opens the artist info flyout from the Info button. Used by the Info button and the right-click menu.
    public void ScrollToArtistInfo()
    {
        if (!HeroInfoButton.IsLoaded || FlyoutBase.GetAttachedFlyout(HeroInfoButton) is null) return;
        FlyoutBase.ShowAttachedFlyout(HeroInfoButton);
    }

    // The genre this artist's files are most often tagged with, or null when none are tagged.
    private string? MainGenre() => libraryMusic
        .Where(i => string.Equals(i.Artist, artistName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(i.Genre))
        .GroupBy(i => i.Genre!, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count())
        .Select(g => g.Key)
        .FirstOrDefault();

    // Same main genre from the library first, then Apple's similar artists. Duplicates and this artist are dropped.
    private async Task LoadRelatedArtistsAsync(CancellationToken ct)
    {
        var names = new List<string>();
        var mainGenre = MainGenre();
        if (mainGenre is not null)
        {
            names.AddRange(libraryMusic
                .Where(i => string.Equals(i.Genre, mainGenre, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(i.Artist))
                .Select(i => i.Artist!)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        // With similar artists off, only artists already in the library are shown and the switch is hidden.
        var similarEnabled = settings.SimilarArtists;
        RelatedSwitch.Visibility = similarEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (similarEnabled) names.AddRange(await ArtistCardArtwork.LoadSimilarArtistsAsync(artistName, ct));

        var libraryPaths = libraryMusic
            .Where(i => !string.IsNullOrWhiteSpace(i.Artist))
            .GroupBy(i => i.Artist!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(i => i.Path).ToList(), StringComparer.OrdinalIgnoreCase);
        var related = names
            .Where(n => !string.Equals(n, artistName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(24)
            .Select(n => CreateRelatedArtist(n, libraryPaths))
            .ToList();
        if (related.Count == 0) return;

        relatedArtists = related;
        ApplyRelatedFilter();
        foreach (var item in related) viewModel.Run(() => LoadRelatedArtistArtAsync(item));
    }

    // Artists in the library can be played. Artists outside it have no library files, so their play button is hidden.
    private LibraryHubEntry CreateRelatedArtist(string name, IReadOnlyDictionary<string, IReadOnlyList<string>> libraryPaths)
    {
        var hasPaths = libraryPaths.TryGetValue(name, out var paths);
        var entry = new LibraryHubEntry { Title = name, Artist = name, Paths = hasPaths ? paths! : Array.Empty<string>() };
        // Related artists sit in a compact shelf, so they always use the small card size.
        entry.Card.SetSize(LibraryCardSize.Small);
        if (hasPaths)
            LibraryHubController.AttachCommands(entry, _ => PlayPaths(paths!), _ => ArtistOpened?.Invoke(this, name));
        else
            entry.Card.PlayButtonVisibility = Visibility.Collapsed;
        return entry;
    }

    private void PlayPaths(IReadOnlyList<string> paths) => viewModel.Run(() => viewModel.OpenAsync(paths, scanFolder: false));

    // Shows related artists that are, or are not, in the library, based on the segmented control.
    private void ApplyRelatedFilter()
    {
        var libraryArtists = new HashSet<string>(
            libraryMusic.Where(i => !string.IsNullOrWhiteSpace(i.Artist)).Select(i => i.Artist!),
            StringComparer.OrdinalIgnoreCase);
        var wantInLibrary = !settings.SimilarArtists || RelatedSwitch.SelectedIndex == 0;
        var shown = relatedArtists
            .Where(a => libraryArtists.Contains(a.Title) == wantInLibrary)
            .ToList();
        RelatedArtistsList.ItemsSource = shown;
        RelatedArtistsSection.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RelatedArtistsList.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // The segmented control raises SelectionChanged while InitializeComponent runs, before the library data is set, so ignore it until the page is ready.
    private void OnRelatedSwitchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (libraryMusic is not null) ApplyRelatedFilter();
    }

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        LibraryHubController.PrepareCard(args);

    // Related artists use the same artist card as the Artists hub, so their photo fills Card.Cover.
    private async Task LoadRelatedArtistArtAsync(LibraryHubEntry artist)
    {
        var uri = await ArtistCardArtwork.LoadAsync(artist.Title, ArtistArtKind.Photo, settings);
        if (uri is null) return;

        LibraryHubController.ApplyCover(artist.Card, uri);
    }

    private void OnRelatedArtistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry artist) ArtistOpened?.Invoke(this, artist.Title);
    }

    // Fades the page colour in from transparent rather than snapping to it.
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

        // The fade uses the page colour at increasing alpha, so it blends into the grid background.
        var alphas = new byte[] { 0, 0x60, 0xC0, 0xFF };
        var stops = HeroVideoFadeBrush.GradientStops;
        for (int i = 0; i < stops.Count && i < alphas.Length; i++)
        {
            stops[i].Color = Windows.UI.Color.FromArgb(alphas[i], color.R, color.G, color.B);
        }
    }

    // Fades the hero media in once its first frame or photo is ready.
    private void FadeInHero()
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(400)),
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, HeroMedia);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private async Task LoadHeroAsync(CancellationToken ct)
    {
        // The photo and the Apple page are fetched together, so the photo shows without waiting for the video lookup.
        var photoTask = ArtistCardArtwork.LoadAsync(artistName, ArtistArtKind.Photo, settings);
        var media = await ArtistCardArtwork.LoadHeroMediaAsync(artistName, settings, ct);
        // A page left while loading must not start video or colour changes on a detached view.
        if (!IsLoaded) return;
        if (media?.BackgroundColor is { } background) SetPageBackground(background);
        viewModel.Run(LoadHeroLogoAsync);

        var photo = await photoTask;
        if (photo is not null && IsLoaded)
        {
            HeroImage.Source = LibraryHubController.ToBitmap(photo);
            HeroImage.Visibility = Visibility.Visible;
            FadeInHero();
            if (media?.BackgroundColor is null)
            {
                var dominant = await ArtistArtColor.DominantAsync(photo);
                if (IsLoaded) SetPageBackground(dominant);
            }
        }

        if (media?.Video is { } video && IsLoaded) StartHeroVideo(video);
    }

    // Streams the header video straight from Apple Music (never cached). Muted and looping, with the photo
    // kept underneath until the first frame is ready so there is no blank hero while it buffers.
    private void StartHeroVideo(Uri video)
    {
        var player = new Windows.Media.Playback.MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = false,
        };
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            HeroImage.Visibility = Visibility.Collapsed;
            HeroVideo.Visibility = Visibility.Visible;
            HeroVideoFade.Visibility = Visibility.Visible;
            FadeInHero();
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (HeroVideo.MediaPlayer == player) HeroVideo.SetMediaPlayer(null);
            HeroVideo.Visibility = Visibility.Collapsed;
            HeroVideoFade.Visibility = Visibility.Collapsed;
        });

        HeroVideo.SetMediaPlayer(player);
        player.Source = Windows.Media.Core.MediaSource.CreateFromUri(video);
        player.Play();
    }

    // Without an Apple text colour, text follows the app theme so it stays readable in light and dark mode.
    private void ApplyDefaultTextColor()
    {
        if (sourceColor is not null) return;
        TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
    }

    // The source colour is Apple's background, or the photo's dominant colour when Apple has none.
    private void SetPageBackground(Windows.UI.Color source)
    {
        sourceColor = source;
        ApplyPageColours();
    }

    // The page shows a light tint with black text in light theme, and a deep shade with white text in dark theme.
    // The hero fades into that background, and the window tint follows it.
    private void ApplyPageColours()
    {
        if (sourceColor is not { } source) return;
        var (background, text) = ArtistArtColor.ForTheme(source, ActualTheme == ElementTheme.Light);
        // Adaptive theme shows Apple's own colour across the page and window, so the generated variant is not used.
        var pageColour = settings.AdaptiveAppTheme ? source : background;
        FadeInBackground(pageColour);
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
        viewModel.Run(LoadHeroLogoAsync);
    }

    // The logo stands in for the name text, so the name is only hidden once a logo has loaded.
    private async Task LoadHeroLogoAsync()
    {
        var logo = await ArtistCardArtwork.LoadAsync(artistName, ArtistArtKind.Logo, settings);
        if (logo is null) return;

        var tinted = await ArtistLogoTint.ForThemeAsync(logo, ActualTheme == ElementTheme.Light);
        ArtistLogo.Source = LibraryHubController.ToBitmap(tinted);
        ArtistLogo.Visibility = Visibility.Visible;
        ArtistNameView.Visibility = Visibility.Collapsed;
    }

    private async Task LoadAlbumCoversAsync()
    {
        var loads = albums.Select(async album =>
        {
            var uri = await AlbumCardArtwork.LoadAsync(album, settings.CacheAlbumArt);
            if (uri is null) return;

            LibraryHubController.ApplyCover(album.Card, uri);
        });
        await Task.WhenAll(loads);
    }

    // The whole hero (photo, video and fade) moves together, so the gradient stays aligned with the artwork.
    // Pauses the header video while the hero is off screen, so decoding does not compete with scrolling.
    private void OnPageScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        HeroImageOffset.Y = -PageScroll.VerticalOffset * (1 - ParallaxFactor);

        var player = HeroVideo.MediaPlayer;
        if (player is null) return;
        var heroVisible = PageScroll.VerticalOffset < Hero.ActualHeight;
        if (heroVisible && player.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing) player.Play();
        else if (!heroVisible && player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        HeroMedia.Height = Math.Max(HeroHeight, Hero.ActualHeight) * 2.5;
        HeroMedia.Width = e.NewSize.Width;
    }

    private void OnInfoClick(object sender, RoutedEventArgs e) => ScrollToArtistInfo();

    private void OnSongRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, SongsList, LibraryHubKind.Songs, viewModel,
            showAlbum: song => ShowAlbumRequested?.Invoke(this, song),
            showArtist: null);

    private void OnAlbumRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        ShowMenu(e, LibraryHubKind.Albums, AlbumsList);

    private void OnRelatedArtistRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (LibraryContextMenu.FindEntry(e.OriginalSource) is not { Paths.Count: > 0 }) return;
        LibraryContextMenu.Show(e, RelatedArtistsList, LibraryHubKind.Artists, viewModel,
            showAlbum: null,
            showArtist: artist => ArtistOpened?.Invoke(this, artist.Title));
    }

    private void ShowMenu(RightTappedRoutedEventArgs e, LibraryHubKind kind, UIElement anchor) =>
        LibraryContextMenu.Show(e, anchor, kind, viewModel,
            showAlbum: null,
            showArtist: null);

    private MenuFlyout BuildShareMenu()
    {
        var flyout = new MenuFlyout();
        var entry = new LibraryHubEntry { Title = artistName, Artist = artistName, Paths = artistPaths };
        LibraryContextMenu.AddShareItems(flyout.Items, entry, LibraryHubKind.Artists, viewModel);
        return flyout;
    }

    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args) => PlayPaths(artistPaths);

    private void OnShuffleClick(object sender, RoutedEventArgs e) => viewModel.Run(() => viewModel.OpenShuffledAsync(artistPaths.ToArray()));

    private void OnPlayNextClick(object sender, RoutedEventArgs e) => viewModel.EnqueuePaths(artistPaths.ToArray(), playNext: true);

    private void OnAddToQueueClick(object sender, RoutedEventArgs e) => viewModel.EnqueuePaths(artistPaths.ToArray(), playNext: false);

    internal bool TryStartBackAlbumArt(LibraryHubEntry album) =>
        LibraryHubController.TryStartBackAlbumArt(AlbumsList, album);

    private void OnAlbumClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry album)
        {
            LibraryHubController.PrepareAlbumArt(sender as ListViewBase, album);
            AlbumOpened?.Invoke(this, album);
        }
    }

    private void OnSongClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry song) PlaySong(song);
    }

    private void PlaySong(LibraryHubEntry song)
    {
        // Queue in the same album and track order the list displays.
        var paths = displayedSongs.Select(s => s.Paths[0]).ToArray();
        var index = Array.IndexOf(paths, song.Paths[0]);
        viewModel.Run(() => viewModel.SetQueuePathsAsync(paths, Math.Max(index, 0)));
    }

    private void OnContentSwitchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AlbumsList is null || SongsList is null) return;
        var showSongs = ContentSwitch.SelectedIndex == 1;
        AlbumsList.Visibility = showSongs ? Visibility.Collapsed : Visibility.Visible;
        SongsList.Visibility = showSongs ? Visibility.Visible : Visibility.Collapsed;
    }

}
