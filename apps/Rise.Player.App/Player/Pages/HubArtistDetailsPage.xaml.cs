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
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;
using Rise.Library.Native;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Artist page reached by clicking an artist in the hub. Shows a hero with Play/Shuffle and that artist's albums and
// songs in the library. While the libraries are fused it shows everything the streaming service has as well (Catalog).
public sealed partial class HubArtistDetailsPage : UserControl
{
    // The hero image moves at a fraction of the scroll speed to give a parallax effect.
    private const double ParallaxFactor = 0.8;
    private const double HeroHeight = 240;
    // Below this width the latest release goes above the top songs instead of beside them.
    private const double WideHighlightsWidth = 800;
    // A longer song list scrolls by itself, so only the rows in view are built.
    private const int MaxUnscrolledSongs = 150;
    // The rest are behind Show all.
    private const int FirstConcerts = 6;

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly string artistName;
    private IReadOnlyList<string> artistPaths = [];
    private IReadOnlyList<LibraryHubEntry> albums = [];
    private IReadOnlyList<LibraryHubEntry> songs = [];
    private List<LibraryHubEntry> displayedSongs = [];
    // Null until the page is ready, and the items it was last filled from after that.
    private List<IndexedMediaItem>? libraryMusic;
    private IReadOnlyList<IndexedMediaItem>? shownItems;
    private Windows.UI.Color? sourceColor;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? songsCts;
    private bool catalogRequested;
    private readonly Task<ArtistHeroMedia?> heroMedia;
    private bool allSongsShown;
    private readonly PageMotionArt motion;

    // Raised when a related artist is clicked, so the hub can open that artist's page.
    public event EventHandler<string>? ArtistOpened;

    // Raised when an album is clicked, so the hub can open that album's page.
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    // Raised when one of the artist's playlists on the streaming service is clicked.
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;

    // Raised when one of the artist's coming concerts is clicked.
    public event EventHandler<StreamingHomeItem>? ConcertOpened;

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

    private string? AppleMusicId => ServiceArtist is { Provider: StreamingProvider.AppleMusic } artist ? artist.Id : null;

    // What the streaming service has for the artist. Stays empty while the libraries are not fused.
    internal ArtistCatalogViewModel Catalog { get; }

    internal HubArtistDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, string artistName, IReadOnlyList<IndexedMediaItem> libraryItems, StreamingArtistRef? serviceArtist = null)
    {
        // Set before the page's bindings are.
        Catalog = new ArtistCatalogViewModel(viewModel, artistName, serviceArtist,
            openAlbum: album => AlbumOpened?.Invoke(this, album),
            openPlaylist: playlist => PlaylistOpened?.Invoke(this, playlist));
        InitializeComponent();
        motion = new PageMotionArt(Hero);
        this.viewModel = viewModel;
        this.settings = settings;
        this.artistName = artistName;
        ServiceArtist = serviceArtist;
        Catalog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ArtistCatalogViewModel.LatestRelease)) LayOutHighlights();
        };
        // Asked for before the page is built and shown, so the answers are here, or nearly, by the time it is.
        if (PlayerSettingsStore.Instance.StreamingEnabled) Catalog.Prefetch();
        heroMedia = ArtistCardArtwork.LoadHeroMediaAsync(artistName, AppleMusicId, settings, CancellationToken.None);
        ArtistName.Text = artistName;
        HeroMedia.Visibility = Look.Current.HeaderArt.ToVisibility();
        ShowLibrary(libraryItems);
        ContentSwitch.SelectionChanged += OnContentSwitchChanged;
        SectionReveal.Attach(Sections);
        Loaded += OnLoaded;
        Loaded += (_, _) => ResumeCatalog();
        Loaded += (_, _) =>
        {
            viewModel.LibraryIndexer.IndexChanged -= OnIndexChanged;
            viewModel.LibraryIndexer.IndexChanged += OnIndexChanged;
            OnIndexChanged(this, EventArgs.Empty);
        };
        Unloaded += OnUnloaded;
        Hero.SizeChanged += (_, e) => HeroMedia.Height = Math.Max(HeroHeight, e.NewSize.Height) * 2.5;
    }

    // Songs were edited, added or removed, perhaps while another page was open.
    private void OnIndexChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (!IsLoaded || ReferenceEquals(viewModel.LibraryIndexer.Items, shownItems)) return;
        ShowLibrary(viewModel.LibraryIndexer.Items);
        viewModel.Run(LoadAlbumCoversAsync);
        // The service's albums and songs join the library's again.
        allSongsShown = false;
        Catalog.ShowAgain(albums, ShowDiscography);
        if (ContentSwitch.SelectedIndex == 1) viewModel.Run(LoadAllSongsAsync);
    });

    // Fills the page with what the library has by the artist.
    private void ShowLibrary(IReadOnlyList<IndexedMediaItem> libraryItems)
    {
        shownItems = libraryItems;
        libraryMusic = libraryItems.Where(i => !LibraryHubRules.IsVideo(i)).ToList();

        // The catalogue knows which songs credit this artist, including those they share with others.
        songs = LibraryHubEntries.Build(viewModel.HubCatalog, LibraryHubKind.Songs, scope: new HubScope(Artist: artistName))
            .OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        artistPaths = songs.SelectMany(s => s.Paths).ToList();
        ShareButton.Flyout = BuildShareMenu();
        // Sharing goes by the artist's songs in the library, so without any there is nothing on the menu.
        ShareButton.Visibility = artistPaths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Albums come from the same aggregation as the Albums hub, limited to this artist's files.
        albums = LibraryHubEntries.Build(viewModel.HubCatalog, LibraryHubKind.Albums, scope: new HubScope(Artist: artistName))
            .OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        // Commands are set before the cards bind, because the bindings do not refresh when a command is assigned later.
        foreach (var album in albums)
            LibraryHubController.AttachCommands(album, a => PlayPaths(a.Paths), a => AlbumOpened?.Invoke(this, a));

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
        ShowCommands();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        loadCts?.Cancel();
        songsCts?.Cancel();
        if (!IsLoaded) viewModel.LibraryIndexer.IndexChanged -= OnIndexChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        LibraryHubController.TrackPageTheme(this, settings, OnPageThemeChanged, OnAdaptiveSettingChanged, ApplyPageLook);
        ApplyDefaultTextColor();
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        viewModel.Run(LoadHeroAsync);
        viewModel.Run(LoadHeroLogoAsync);
        viewModel.Run(LoadAlbumCoversAsync);
        viewModel.Run(() => LoadRelatedArtistsAsync(token));
        viewModel.Run(() => LoadArtistInfoAsync(token));
        viewModel.Run(() => LoadConcertsAsync(token));
        viewModel.Run(() => LoadStationAsync(token));
        if (scrollToInfoOnLoad) ScrollToArtistInfo();
    }

    // Runs each time the page is shown: starts loading the service's side of the page, and carries on with the song
    // list if the page was left while it was loading.
    private void ResumeCatalog()
    {
        if (!PlayerSettingsStore.Instance.StreamingEnabled) return;
        if (!Catalog.IsLoaded) viewModel.Run(LoadCatalogAsync);
        else if (ContentSwitch.SelectedIndex == 1) viewModel.Run(LoadAllSongsAsync);
    }

    // The lookup is not stopped when the page is left: it is kept for the session, and one service page is all it reads.
    private async Task LoadCatalogAsync()
    {
        if (catalogRequested) return;
        catalogRequested = true;
        try
        {
            if (await Catalog.LoadAsync(albums, ShowDiscography) && ContentSwitch.SelectedIndex == 1) await LoadAllSongsAsync();
        }
        finally
        {
            catalogRequested = false;
        }
    }

    private void ShowDiscography(IReadOnlyList<LibraryHubEntry> allAlbums)
    {
        if ((AlbumsList.ItemsSource as IReadOnlyList<LibraryHubEntry>)?.Count != allAlbums.Count) AlbumsList.ItemsSource = allAlbums;
        if (allAlbums.Count > 0) DiscographySection.Visibility = Visibility.Visible;
        // An artist with nothing in the library plays from the service's top songs.
        ShowCommands();
    }

    private string? station;

    // An artist without songs to play can still have a station.
    private void ShowCommands()
    {
        var canPlay = (songs.Count > 0 || Catalog.TopSongs.Count > 0).ToVisibility();
        HeroPlayButton.Visibility = HeroShuffleButton.Visibility = AddToButton.Visibility = ShareButton.Visibility = canPlay;
        StationButton.Visibility = (station is not null).ToVisibility();
        CommandBar.Visibility = station is not null ? Visibility.Visible : canPlay;
    }

    private async Task LoadStationAsync(CancellationToken ct)
    {
        station ??= await StreamingShell.Client.ArtistStationAsync(artistName, AppleMusicId, ct);
        ShowCommands();
    }

    private void OnStationClick(object sender, RoutedEventArgs e)
    {
        if (station is { } link) viewModel.Run(() => viewModel.OpenAsync([link], scanFolder: false));
    }

    // Replaces the library's songs with every song the artist has released, the first time the song list is shown.
    private async Task LoadAllSongsAsync()
    {
        if (allSongsShown || Catalog.IsLoadingSongs || !Catalog.IsLoaded) return;
        songsCts?.Dispose();
        songsCts = new CancellationTokenSource();
        if (await Catalog.LoadSongsAsync(songs, songsCts.Token) is not { } groups)
        {
            viewModel.ShowStatusNotice(Strings.Get("Hub_ArtistSongsFailed"));
            return;
        }
        allSongsShown = true;
        ShowSongs(groups);
    }

    private void ShowSongs(IReadOnlyList<LibraryHubGroup> groups)
    {
        displayedSongs = groups.SelectMany(group => group).ToList();
        SongsList.ItemsSource = new CollectionViewSource { IsSourceGrouped = true, Source = groups }.View;
        UpdateSongsHeight();
    }

    // Inside the page's own scrolling a list builds every row at once, which takes seconds for a whole discography.
    // A long one gets the height of the page instead, and hands the scrolling back at its ends.
    private void UpdateSongsHeight()
    {
        var isLong = displayedSongs.Count > MaxUnscrolledSongs;
        SongsList.MaxHeight = isLong ? Math.Max(HeroHeight, Root.ActualHeight - HeroHeight) : double.PositiveInfinity;
        ScrollViewer.SetIsVerticalScrollChainingEnabled(SongsList, isLong);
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
        var bio = await ArtistCardArtwork.LoadBioAsync(artistName, AppleMusicId, ct);
        ArtistInfoText.Blocks.Clear();
        ArtistInfoText.Blocks.Add(BioParser.ToParagraph(bio ?? Strings.Get("Hub_Artist_NoBio.Text")));
    }

    private IReadOnlyList<ConcertRow> concerts = [];

    // Apple's page for the artist lists them, as it does what the artist info is.
    private async Task LoadConcertsAsync(CancellationToken ct)
    {
        if (!settings.ArtistInfo) return;
        // The nearest first, then the rest of the country's, then the others. Only the Concerts tab asks where the listener is.
        var place = await ConcertPlace.NearAsync(ask: false);
        var country = await ConcertPlace.CountryAsync();
        var readingAll = StreamingShell.Client.ArtistConcertsAsync(artistName, AppleMusicId, country, ct);
        var near = place is null ? [] : await StreamingShell.Client.ArtistNearbyConcertsAsync(artistName, AppleMusicId, place, country, ct);
        var all = near.Select(ConcertRow.Upcoming).Concat(ConcertPlace.CountryFirst(await readingAll, country)).DistinctBy(concert => concert.Id);
        concerts = ConcertRow.Of(all, viewModel);
        ConcertsList.ItemsSource = concerts.Take(FirstConcerts).ToArray();
        AllConcertsButton.Visibility = (concerts.Count > FirstConcerts).ToVisibility();
        ConcertsSection.Visibility = (concerts.Count > 0).ToVisibility();
    }

    private void OnAllConcertsClick(object sender, RoutedEventArgs e)
    {
        ConcertsList.ItemsSource = concerts;
        AllConcertsButton.Visibility = Visibility.Collapsed;
    }

    private void OnConcertClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ConcertRow concert) ConcertOpened?.Invoke(this, concert.ToItem(artistName));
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
    private string? MainGenre() => songs
        .Where(s => !string.IsNullOrWhiteSpace(s.Genre))
        .GroupBy(s => s.Genre, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count())
        .Select(g => g.Key)
        .FirstOrDefault();

    // Same main genre from the library first, then Apple's similar artists. Duplicates and this artist are dropped.
    private async Task LoadRelatedArtistsAsync(CancellationToken ct)
    {
        var names = new List<string>();
        var mainGenre = MainGenre();
        var libraryArtists = LibraryHubEntries.Build(viewModel.HubCatalog, LibraryHubKind.Artists);
        if (mainGenre is not null)
        {
            var sameGenre = libraryMusic!
                .Where(i => string.Equals(i.Genre, mainGenre, StringComparison.OrdinalIgnoreCase))
                .Select(i => i.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            names.AddRange(libraryArtists.Where(a => a.Paths.Any(sameGenre.Contains)).Select(a => a.Title));
        }

        // With similar artists off, only artists already in the library are shown and the switch is hidden.
        var similarEnabled = settings.SimilarArtists;
        RelatedSwitch.Visibility = similarEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (similarEnabled) names.AddRange(await ArtistCardArtwork.LoadSimilarArtistsAsync(artistName, AppleMusicId, ct));

        var libraryPaths = libraryArtists
            .GroupBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.First().Paths.ToList(), StringComparer.OrdinalIgnoreCase);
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
            libraryMusic!.Where(i => !string.IsNullOrWhiteSpace(i.Artist)).Select(i => i.Artist!),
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

    // The library's covers are loaded by the page; the service's albums bring the address of theirs.
    private void OnAlbumContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        StreamingCardFactory.PrepareCard(args);

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        LibraryHubController.PrepareCard(args);

    // Related artists use the same artist card as the Artists hub, so their photo fills Card.Cover.
    private async Task LoadRelatedArtistArtAsync(LibraryHubEntry artist)
    {
        var uri = await ArtistCardArtwork.LoadAsync(artist.Title, ApplePicture.Photo, settings);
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
        storyboard.Play();

        // The fade uses the page colour at increasing alpha, so it blends into the grid background.
        var alphas = new byte[] { 0, 0x60, 0xC0, 0xFF };
        var stops = HeroVideoFadeBrush.GradientStops;
        for (int i = 0; i < stops.Count && i < alphas.Length; i++)
        {
            stops[i].Color = Windows.UI.Color.FromArgb(Math.Min(alphas[i], color.A), color.R, color.G, color.B);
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
        storyboard.Play();
    }

    // The photo is often on disk already, so it shows as soon as it is read and Apple's colour and video follow.
    // A page left while loading must not start video or colour changes on a detached view.
    private async Task LoadHeroAsync()
    {
        var photo = await ArtistCardArtwork.LoadAsync(artistName, ApplePicture.Photo, settings, RequestPriority.Page, AppleMusicId);
        if (photo is not null && IsLoaded)
        {
            HeroImage.Source = LibraryHubController.ToBitmap(photo);
            HeroImage.Visibility = Visibility.Visible;
            FadeInHero();
        }

        var media = await heroMedia;
        var colour = media?.BackgroundColor;
        if (colour is null && photo is not null) colour = await ArtistArtColor.DominantAsync(photo);
        if (!IsLoaded) return;
        if (colour is { } background) SetPageBackground(background);
        // The video fades into the page's colour, so a page without one keeps the photo.
        if (media?.Video is { } video && IsTinted && Look.Current.HeaderArt) StartHeroVideo(video);
    }

    // Plays the header video, with the photo kept until the first frame is ready so there is no blank hero meanwhile.
    private void StartHeroVideo(Uri video) => motion.Play(video, HeroVideo, isShown =>
    {
        HeroVideo.Visibility = isShown.ToVisibility();
        HeroVideoFade.Visibility = isShown.ToVisibility();
        HeroImage.Visibility = (!isShown).ToVisibility();
        if (isShown) FadeInHero();
    });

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
        if (!IsTinted)
        {
            FadeInBackground(Microsoft.UI.Colors.Transparent);
            TextBrush.Color = LibraryHubController.PrimaryTextColor(ActualTheme);
            TintRequested?.Invoke(this, source);
            return;
        }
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

    /// <summary>Whether the page takes its colour from the artist's photo.</summary>
    internal bool IsTinted => Look.Current.ArtistTint;

    private void ApplyPageLook()
    {
        HeroMedia.Visibility = Look.Current.HeaderArt.ToVisibility();
        RestoreWindowThemeAndTint();
    }

    private void OnPageThemeChanged(FrameworkElement sender, object args)
    {
        if (sourceColor is null) ApplyDefaultTextColor();
        else ApplyPageColours();
        viewModel.Run(LoadHeroLogoAsync);
    }

    // The logo stands in for the name text, so the name is only hidden once a logo has loaded.
    private async Task LoadHeroLogoAsync()
    {
        var logo = await ArtistCardArtwork.LoadAsync(artistName, ApplePicture.Logo, settings, RequestPriority.Page, AppleMusicId);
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
        motion.SetInView(PageScroll.VerticalOffset < Hero.ActualHeight);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        HeroMedia.Height = Math.Max(HeroHeight, Hero.ActualHeight) * 2.5;
        HeroMedia.Width = e.NewSize.Width;
        LayOutHighlights();
        UpdateSongsHeight();
    }

    // Without a latest release the top songs take its place, and the gaps between the two go with it.
    private void LayOutHighlights()
    {
        var hasRelease = Catalog.LatestRelease.Count > 0;
        var isWide = Root.ActualWidth >= WideHighlightsWidth;
        Highlights.ColumnSpacing = hasRelease ? 32 : 0;
        Highlights.RowSpacing = hasRelease && !isWide ? 16 : 0;
        Grid.SetRow(TopSongsSection, hasRelease && !isWide ? 1 : 0);
        Grid.SetColumn(TopSongsSection, hasRelease && isWide ? 1 : 0);
        Grid.SetColumnSpan(TopSongsSection, hasRelease && isWide ? 1 : 2);
    }

    private void OnInfoClick(object sender, RoutedEventArgs e) => ScrollToArtistInfo();

    private void OnSongRightTapped(object sender, RightTappedRoutedEventArgs e) => ShowMenu(e, LibraryHubKind.Songs, SongsList);

    // The albums and strips mix the service's items with the library's albums.
    private void OnCatalogItemRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        ShowMenu(e, LibraryHubKind.Albums, (UIElement)sender);

    private void OnRelatedArtistRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (LibraryContextMenu.FindEntry(e.OriginalSource) is not { Paths.Count: > 0 }) return;
        LibraryContextMenu.Show(e, RelatedArtistsList, LibraryHubKind.Artists, viewModel,
            showAlbum: null,
            showArtist: artist => ArtistOpened?.Invoke(this, artist.Title));
    }

    // Opens a service's item's own menu, or the menu for the kind of library item the list holds.
    private void ShowMenu(RightTappedRoutedEventArgs e, LibraryHubKind kind, UIElement anchor)
    {
        void ShowAlbum(LibraryHubEntry song) => ShowAlbumRequested?.Invoke(this, song);

        LibraryContextMenu.ShowStreamingItem(e, anchor, viewModel, ShowAlbum, showArtist: null);
        if (!e.Handled) LibraryContextMenu.Show(e, anchor, kind, viewModel, ShowAlbum, showArtist: null);
    }

    private MenuFlyout BuildShareMenu()
    {
        var flyout = new MenuFlyout();
        var entry = new LibraryHubEntry { Title = artistName, Artist = artistName, Paths = artistPaths };
        LibraryContextMenu.AddShareItems(flyout.Items, entry, LibraryHubKind.Artists, viewModel);
        return flyout;
    }

    // The hero's buttons play what the library has by the artist, or the service's top songs when it has nothing.
    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (artistPaths.Count > 0) PlayPaths(artistPaths);
        else Catalog.PlayTopSongs();
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (artistPaths.Count > 0) viewModel.Run(() => viewModel.OpenShuffledAsync(artistPaths.ToArray()));
        else Catalog.ShuffleTopSongs();
    }

    private void OnPlayNextClick(object sender, RoutedEventArgs e) => viewModel.EnqueuePaths(PathsToQueue(), playNext: true);

    private void OnAddToQueueClick(object sender, RoutedEventArgs e) => viewModel.EnqueuePaths(PathsToQueue(), playNext: false);

    private string[] PathsToQueue() =>
        (artistPaths.Count > 0 ? artistPaths : Catalog.TopSongs.SelectMany(song => song.Paths)).ToArray();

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
        if (e.ClickedItem is LibraryHubEntry song && SongClicks.Plays(song)) song.PlayCommand?.Execute(null);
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
        if (showSongs) viewModel.Run(LoadAllSongsAsync);
    }
}
