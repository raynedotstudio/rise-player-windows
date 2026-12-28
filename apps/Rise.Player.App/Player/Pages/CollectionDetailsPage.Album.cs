using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

// The album side of the collection page: the artist link, Info, CD ripping and more albums by the artist.
public sealed partial class CollectionDetailsPage
{
    private readonly AudioCdDisc? disc;
    private readonly bool isDisc;
    private readonly bool isRemoteAlbum;
    private bool ripping;
    private bool ripCompleted;
    private List<LibraryHubEntry> moreInLibraryAlbums = new();
    private List<LibraryHubEntry> moreRemoteAlbums = new();
    private bool isStreamingSignedIn;
    private bool moreAlbumsReady;

    internal CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album)
        : this(viewModel, settings, album, BuildLibraryTracks(viewModel.HubCatalog, album), disc: null)
    {
    }

    internal CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, LibraryHubEntry album,
        IReadOnlyList<LibraryHubEntry> albumTracks, AudioCdDisc? disc = null)
        : this(viewModel, settings, album.Title, isPlaylist: false)
    {
        Album = album;
        this.disc = disc;
        isDisc = album.Paths.Count > 0 && MediaSource.IsDisc(album.Paths[0]);
        isRemoteAlbum = !isDisc && album.Paths.Count > 0 && MediaSource.IsStream(album.Paths[0]);
        playPaths = album.Paths;
        loadContent = LoadAlbumAsync;

        SubtitleText.Text = album.Artist;
        ShowTracks(InAlbumOrder(albumTracks));
        if (isRemoteAlbum && tracks.Length == 0) StatsText.Text = Strings.Get("PlaylistDetails_Loading.Text");
        if (album.Card.Cover is not null)
        {
            AlbumArtImage.Source = album.Card.Cover;
            AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        // A service's album whose card has not loaded its picture, or that was opened from a menu and has no card,
        // still knows its cover; it shows while the songs load.
        else if (isRemoteAlbum && Uri.TryCreate(album.ArtworkUrl, UriKind.Absolute, out var knownCover))
        {
            ShowCoverImage(knownCover);
        }
        // An album opened from the service has only its link to say where it plays from.
        SourceLogo.Source = isRemoteAlbum ? LibraryHubEntries.SourceOfPath(album.Paths[0]) : album.Source;
        SourceLogo.PartlyLocal = album.PartlyLocal;
        SourceLogo.InLibrary = !isRemoteAlbum && album.InLibrary;
        if (isDisc)
        {
            AddToButton.Visibility = Visibility.Collapsed;
            ShareButton.Visibility = Visibility.Collapsed;
            ArtistButton.IsEnabled = false;
            RipButton.Visibility = Visibility.Visible;
            RipSettingsButton.Visibility = Visibility.Visible;
        }

        BuildAlbumMenus(album);
        ArtistButton.Click += OnArtistClick;
        ItemList.RightTapped += OnAlbumSongRightTapped;
    }

    private static LibraryHubEntry[] InAlbumOrder(IEnumerable<LibraryHubEntry> songs) => songs
        .OrderBy(t => t.TrackNumber)
        .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    private void BuildAlbumMenus(LibraryHubEntry album)
    {
        PlayButton.Flyout = BuildAlbumPlayMenu(album);
        AddToButton.Flyout = BuildAlbumAddToMenu(album);
        ShareButton.Flyout = BuildAlbumShareMenu(album);
    }

    // The songs, and the album's own name, artist and cover, all come from the files. The page follows the album that
    // most of its songs are in now, so editing one song does not take it elsewhere and renaming the album does.
    private async Task ShowAlbumChangesAsync()
    {
        var shown = ShownAlbum;
        var catalog = viewModel.HubCatalog;
        var part = LibraryHubEntries.Build(catalog, LibraryHubKind.Albums, scope: new HubScope(Paths: shown.Paths.ToArray()))
            .OrderByDescending(a => a.TrackCount)
            .ThenByDescending(a => string.Equals(a.Title, shown.Title, StringComparison.CurrentCultureIgnoreCase))
            .FirstOrDefault();
        // The last of its songs has gone from the library.
        if (part is null || catalog?.FindAlbum(part.Paths, part.Title, part.Artist) is not { } found) return;
        var album = LibraryHubEntries.FromCore(found);
        Album = album;
        playPaths = album.Paths;
        TitleText.Text = album.Title;
        SubtitleText.Text = album.Artist;
        BuildAlbumMenus(album);
        ShowTracks(InAlbumOrder(BuildLibraryTracks(catalog, album)));
        if (loadCts is { IsCancellationRequested: false } load) ShowAlbumGuests(load.Token);

        var cover = await AlbumCardArtwork.LoadAsync(album, settings.CacheAlbumArt);
        if (!IsLoaded || !ReferenceEquals(Album, album) || cover is null || (AlbumArtImage.Source as BitmapImage)?.UriSource == cover) return;
        AlbumArtFrame.Visibility = Visibility.Visible;
        ShowCoverImage(cover);
        ShowHeroImage(cover);
        // Motion art stays on top of the new cover.
        if (AlbumArtVideo.Visibility == Visibility.Visible) AlbumArtImage.Visibility = Visibility.Collapsed;
        if (HeroVideo.Visibility == Visibility.Visible) HeroImage.Visibility = Visibility.Collapsed;
    }

    private static LibraryHubEntry[] BuildLibraryTracks(RiseHubCatalog? catalog, LibraryHubEntry album) =>
        LibraryHubEntries.Build(catalog, LibraryHubKind.Songs, scope: new HubScope(Paths: album.Paths.ToArray())).ToArray();

    private LibraryHubEntry ShownAlbum => Album ?? throw new InvalidOperationException("This page is not showing an album.");

    internal bool TryStartBackAlbumArt(LibraryHubEntry target) =>
        LibraryHubController.TryStartBackAlbumArt(MoreAlbumsList, target);

    private async Task LoadAlbumAsync(CancellationToken ct)
    {
        // Each part of the page comes from somewhere else, so they load together and each shows as soon as it arrives.
        // A disc's page shows only what is on the disc.
        var album = ShownAlbum;
        ShowAlbumGuests(ct);
        await Task.WhenAll(
            isRemoteAlbum && tracks.Length == 0 ? LoadRemoteAlbumTracksAsync(ct) : Task.CompletedTask,
            LoadAlbumHeroAsync(ct),
            LoadAlbumInfoAsync(ct),
            isDisc ? Task.CompletedTask : LoadMoreAlbumsAsync(ct),
            isDisc
                ? Task.CompletedTask
                : MusicVideos.LoadAsync(token => StreamingCatalog.GetAlbumVideosAsync(album.Title, album.Artist, album.Paths, token), ct));
    }

    // Everyone on the album but the artist it is by, as its songs' artists and titles name them.
    private void ShowAlbumGuests(CancellationToken ct)
    {
        if (isDisc) return;
        ShowFeaturedArtists(viewModel.HubCatalog?.FeaturedOn(ShownAlbum.Artist, tracks.Select(t => t.Title), tracks.Select(t => t.Artist)) ?? [], ct);
    }

    private async Task LoadRemoteAlbumTracksAsync(CancellationToken ct)
    {
        var album = ShownAlbum;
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

        var mapped = collection.Tracks.Select((t, i) => new LibraryHubEntry
        {
            Title = t.Title,
            Artist = string.IsNullOrWhiteSpace(t.Artist) ? album.Artist : t.Artist,
            Album = string.IsNullOrWhiteSpace(t.Album) ? album.Title : t.Album,
            TrackNumber = (uint)(i + 1),
            Duration = t.Duration,
            Paths = SongPaths(t, album.Paths[0]),
        }).ToArray();

        DispatcherQueue.TryEnqueue(() =>
        {
            remoteTracks = collection.Tracks;
            ShowTracks(mapped);
            ShowAlbumGuests(ct);
            if (AlbumArtImage.Source is null &&
                collection.Tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.ArtworkUrl))?.ArtworkUrl is { } trackArt &&
                Uri.TryCreate(trackArt, UriKind.Absolute, out var artUri))
            {
                ShowCoverImage(artUri);
                ShowHeroImage(artUri);
            }
        });
    }

    private async Task LoadAlbumHeroAsync(CancellationToken ct)
    {
        var album = ShownAlbum;
        // Optical discs already carry their cover from the lookup, so they skip the Apple animated art request.
        var appleMusicUrl = AppleMusicUrl(album);
        var mediaTask = isDisc
            ? Task.FromResult<ArtistHeroMedia?>(null)
            : ArtistCardArtwork.LoadAlbumHeroMediaAsync(album.Title, album.Artist, settings, appleMusicUrl, cancellationToken: ct);
        var coverTask = AlbumCardArtwork.LoadAsync(album, settings.CacheAlbumArt);
        // Spotify's Canvas, for any album Spotify also has, is the hero's video when there is one.
        var canvasTask = isDisc || !settings.InternetArtistArt || !settings.AnimatedArt
            ? Task.FromResult<Uri?>(null)
            : FindCanvasSafeAsync(album, ct);

        // The cover is on this PC or one small request away, so it never waits for Apple's page.
        var cover = await coverTask;
        // Without one here, the album's own tracks bring it (LoadRemoteAlbumTracksAsync).
        if (cover is null && isRemoteAlbum && Uri.TryCreate(album.ArtworkUrl, UriKind.Absolute, out var remoteCover))
            cover = remoteCover;

        // The page may have been left while art was loading. Applying now would start video on a detached page.
        if (!IsLoaded) return;
        if (cover is not null)
        {
            ShowCoverImage(cover);
            ShowHeroImage(cover);
        }
        else if (SourceLogo.Source == LibraryItemSource.Local)
        {
            // Only an album on this device gives up the cover's space. One that plays from a service keeps the frame
            // and its placeholder, so the service's logo still has somewhere to sit.
            AlbumArtFrame.Visibility = Visibility.Collapsed;
        }

        var media = await mediaTask;
        // Showing the cover usually gives the page its colour. It is kept, so the page does not change colour twice.
        if (sourceColor is null)
        {
            var colour = media?.BackgroundColor;
            if (colour is null && cover is not null) colour = await ArtistArtColor.DominantAsync(cover);
            if (IsLoaded && sourceColor is null && colour is { } background) SetPageBackground(background);
        }
        if (IsLoaded && media?.Video is { } video)
            StartCoverVideo(video, AlbumArtImage);

        var heroVideo = await canvasTask ?? media?.Video;
        if (IsLoaded && heroVideo is not null)
            StartHeroVideo(heroVideo);
    }

    // A missing canvas never holds up the rest of the hero.
    private static async Task<Uri?> FindCanvasSafeAsync(LibraryHubEntry album, CancellationToken ct)
    {
        try
        {
            return await StreamingShell.Client.CanvasAsync(album.Title, album.Artist, album.Paths.FirstOrDefault(), ct) is { } url ? new Uri(url) : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    // Loads Apple's album notes into the Info flyout. The button stays hidden when album info is off or Apple has no notes.
    private async Task LoadAlbumInfoAsync(CancellationToken ct)
    {
        if (!settings.AlbumInfo || isDisc) return;

        var album = ShownAlbum;
        var notes = await ArtistCardArtwork.LoadAlbumNotesAsync(album.Title, album.Artist, AppleMusicUrl(album), ct);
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

    private string? AppleMusicUrl(LibraryHubEntry album) =>
        isRemoteAlbum && album.Paths.Count > 0 && AppleMusicLinkParser.IsAppleMusicUrl(album.Paths[0]) ? album.Paths[0] : null;

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        LibraryHubController.PrepareCard(args);

    // A video has no album or artist page of its own, so its menu offers neither.
    private void OnMusicVideoRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.ShowStreamingItem(e, MusicVideosSection, viewModel, showAlbum: null, showArtist: null);

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (!isDisc) ShowArtistRequested?.Invoke(this, ShownAlbum);
    }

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

    private MenuFlyout BuildAlbumPlayMenu(LibraryHubEntry album)
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(album.Paths, playNext: true)));
        return flyout;
    }

    // The shared Add to submenu, so the album page offers the same queue and playlist choices as the library menus.
    private MenuFlyout BuildAlbumAddToMenu(LibraryHubEntry album)
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => FillAddToMenu(flyout.Items, album);
        return flyout;
    }

    private MenuFlyout BuildAlbumShareMenu(LibraryHubEntry album)
    {
        var flyout = new MenuFlyout();
        LibraryContextMenu.AddShareItems(flyout.Items, album, LibraryHubKind.Albums, viewModel);
        return flyout;
    }

    // Track rows get the song menu. Show artist opens this album's artist, and Show album is left out since this page is that album.
    private void OnAlbumSongRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, ItemList, LibraryHubKind.Songs, viewModel,
            showAlbum: null,
            showArtist: _ => ShowArtistRequested?.Invoke(this, ShownAlbum));

    private async Task LoadMoreAlbumsAsync(CancellationToken ct)
    {
        var album = ShownAlbum;
        if (string.IsNullOrWhiteSpace(album.Artist)) return;

        var signedIn = StreamingSessionStore.IsSignedIn(StreamingProvider.Spotify)
            || StreamingSessionStore.IsSignedIn(StreamingProvider.AppleMusic);

        var remoteAlbums = signedIn
            ? await LoadArtistCatalogAlbumsAsync(album, ct).ConfigureAwait(false)
            : Array.Empty<CatalogAlbum>();
        if (ct.IsCancellationRequested) return;

        // Any edition of this album, or of an album already in the library, is left out.
        var catalog = viewModel.HubCatalog;
        var ownedTitles = new HashSet<string>(
            LibraryHubEntries.Build(catalog, LibraryHubKind.Albums, scope: new HubScope(Artist: album.Artist))
                .Select(a => AlbumEditions.BaseTitle(a.Title)),
            StringComparer.Ordinal) { AlbumEditions.BaseTitle(album.Title) };

        var filteredRemote = AlbumEditions.PreferFullestEditions(remoteAlbums)
            .Where(r => !ownedTitles.Contains(AlbumEditions.BaseTitle(r.Title)))
            .OrderByDescending(r => r.Year)
            .Take(24)
            .ToArray();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (ct.IsCancellationRequested || !IsLoaded) return;

            isStreamingSignedIn = signedIn;
            moreInLibraryAlbums = LibraryHubEntries.Build(catalog, LibraryHubKind.Albums)
                .Where(entry =>
                    string.Equals(entry.Artist, album.Artist, StringComparison.OrdinalIgnoreCase) &&
                    !AlbumEditions.AreSameAlbum(entry.Title, album.Title))
                .Take(24)
                .ToList();

            foreach (var entry in moreInLibraryAlbums)
            {
                entry.Card.SetSize(LibraryCardSize.Small);
                entry.Card.ArtistVisibility = Visibility.Collapsed;
                LibraryHubController.AttachCommands(entry, _ => PlayPaths(entry.Paths), _ => AlbumOpened?.Invoke(this, entry));
            }

            moreRemoteAlbums = new List<LibraryHubEntry>(filteredRemote.Length);
            foreach (var remote in filteredRemote)
            {
                var entry = LibraryHubEntries.FromCatalogAlbum(remote);
                entry.Card.SetSize(LibraryCardSize.Small);
                entry.Card.ArtistVisibility = Visibility.Collapsed;
                LibraryHubController.AttachCommands(entry, _ => PlayPaths(new[] { remote.Url }), _ => AlbumOpened?.Invoke(this, entry));
                moreRemoteAlbums.Add(entry);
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
            foreach (var entry in moreRemoteAlbums)
            {
                if (Uri.TryCreate(entry.ArtworkUrl, UriKind.Absolute, out var cover))
                    LibraryHubController.ApplyCover(entry.Card, cover);
            }
        });
    }

    // Apple Music's catalog when signed in to it (the artist taken from this album's own Apple Music page when it has
    // one); otherwise the public iTunes search.
    private async Task<IReadOnlyList<CatalogAlbum>> LoadArtistCatalogAlbumsAsync(LibraryHubEntry album, CancellationToken ct)
    {
        var appleMusic = await StreamingShell.Client.ArtistAlbumsAsync(album.Artist, AppleMusicUrl(album), ct).ConfigureAwait(false);
        return appleMusic ?? await ArtistCardArtwork.LoadArtistAlbumsAsync(album.Artist, ct).ConfigureAwait(false);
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
        LibraryContextMenu.Show(e, MoreAlbumsList, LibraryHubKind.Albums, viewModel,
            showAlbum: null,
            showArtist: album => ShowArtistRequested?.Invoke(this, album));

    private void PlayPaths(IReadOnlyList<string> paths) =>
        viewModel.Run(() => viewModel.OpenAsync(paths, scanFolder: false));

    private async Task LoadMoreInLibraryAlbumArtAsync(LibraryHubEntry entry, CancellationToken ct)
    {
        var uri = await AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt);
        if (uri is null || ct.IsCancellationRequested || !IsLoaded) return;
        LibraryHubController.ApplyCover(entry.Card, uri);
    }
}
