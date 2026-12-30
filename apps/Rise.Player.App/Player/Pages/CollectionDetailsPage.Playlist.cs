using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

// The playlist side of the collection page. A saved playlist (from the Playlists hub) can be played, shared and edited;
// a streaming service's playlist is read-only, with the service's artwork and description, and its songs stream.
// Behind the hero sits a grid of the items' covers; the cover itself plays animated art when Apple Music has some.
public sealed partial class CollectionDetailsPage
{
    // The hero grid is at most 9 x 9 covers.
    private const int MaxHeroGridSide = 9;
    // Saved playlists borrow animated art from their first albums; a few lookups find it without slowing the page.
    private const int MaxAnimatedArtLookups = 3;
    private const int MaxFeaturedArtists = 24;

    private SavedPlaylist? savedPlaylist;
    private readonly bool isFavourites;
    // The covers behind the hero, and the grid they are laid out in, kept so a resize only resizes the cells.
    private IReadOnlyList<Uri> heroCovers = [];
    private int heroGridColumns;
    private int heroGridRows;
    private CoverCollageAnimator? heroCollageAnimator;
    private readonly StreamingHomeItem? streamingPlaylist;

    internal CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, SavedPlaylist playlist)
        : this(viewModel, settings, playlist.Name, isPlaylist: true)
    {
        savedPlaylist = playlist;
        loadContent = LoadSavedPlaylistAsync;
        reloadOnEveryVisit = true;

        ShowDescription(playlist.Description);
        ShowPlaylistCover(playlist);
        PlayButton.Flyout = BuildSavedPlayMenu();
        AddToButton.Flyout = BuildSavedAddToMenu();
        ShareButton.Flyout = BuildSavedShareMenu();
        OptionsButton.Flyout = BuildSavedOptionsMenu();
        OptionsButton.Visibility = Visibility.Visible;
        ItemList.RightTapped += OnSavedItemRightTapped;
        LetTracksMove();
        isFavourites = PlaylistStore.Instance.IsFavourites(playlist);
        if (!isFavourites) return;
        Loaded += (_, _) => FavouritesStore.Changed += OnFavouritesChanged;
        Unloaded += (_, _) => FavouritesStore.Changed -= OnFavouritesChanged;
    }

    internal CollectionDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, StreamingHomeItem playlist)
        : this(viewModel, settings, playlist.Title, isPlaylist: true)
    {
        streamingPlaylist = playlist;
        loadContent = LoadStreamingPlaylistAsync;
        playPaths = string.IsNullOrWhiteSpace(playlist.ExternalUrl) ? [] : new[] { playlist.ExternalUrl };

        ShowDescription(playlist.Subtitle);
        if (Uri.TryCreate(playlist.ArtworkUrl, UriKind.Absolute, out var cover)) ShowCoverImage(cover);
        StatsText.Text = Strings.Get("PlaylistDetails_Loading.Text");
        SourceLogo.Source = LibraryHubEntries.SourceOfProvider(playlist.Provider);
        SourceLogo.InLibrary = false;
        AddToButton.Visibility = (playPaths.Count > 0).ToVisibility();
        AddToButton.Flyout = BuildStreamingAddToMenu(playlist);
        ShareButton.Flyout = BuildStreamingShareMenu(playlist);
        ShareButton.Visibility = playlist.ExternalUrl is { } link &&
            (AppleMusicLinkParser.IsAppleMusicUrl(link) || SpotifyLinkParser.IsSpotifyUrl(link)) ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Flyout = BuildStreamingPlayMenu(playlist);
        ItemList.RightTapped += OnStreamingItemRightTapped;
    }

    // Moving a song here changes them too, which this page shows already.
    private void OnFavouritesChanged(object? sender, EventArgs e) => viewModel.Run(ReloadIfChangedAsync);

    // A saved playlist only; every edit and share of a playlist file goes through this.
    private SavedPlaylist Saved => savedPlaylist ?? throw new InvalidOperationException("Only a saved playlist can be edited.");

    private async Task LoadSavedPlaylistAsync(CancellationToken ct)
    {
        var playlist = Saved;
        var paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        if (ct.IsCancellationRequested) return;
        playPaths = paths;
        var rows = await PlaylistRowsAsync(paths);
        if (ct.IsCancellationRequested) return;
        ShowTracks(rows);
        ShowDescription(playlist.Description);
        ShowPlaylistCover(playlist);
        ShowPlaylistArtists(ct);
        // The user's own cover is never replaced by animated art borrowed from an album.
        var animatedArt = string.IsNullOrWhiteSpace(playlist.CoverPath) ? FindAlbumAnimatedArtAsync(ct) : NoAnimatedArt();
        await LoadPlaylistHeroAsync(animatedArt, PlaylistCover, colourSource: null, ct);
    }

    // The library has the details of its own songs. Those of any other file are read from the file.
    private async Task<LibraryHubEntry[]> PlaylistRowsAsync(IReadOnlyList<string> paths)
    {
        var rows = LibraryHubEntries.FromPaths(viewModel.HubCatalog, paths).ToArray();
        // Streamed songs need not be in the library.
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i].Modified != default || !MediaSource.IsOnline(paths[i]) || StreamingShell.Client.TrackDetails(paths[i]) is not { } known) continue;
            rows[i] = new LibraryHubEntry
            {
                Title = known.Title,
                Artist = known.Artist,
                Album = known.Album,
                ArtworkUrl = known.ArtworkUrl,
                Duration = known.Duration,
                TrackCount = 1,
                Paths = rows[i].Paths,
                Source = rows[i].Source,
                InLibrary = false,
            };
        }
        var others = Enumerable.Range(0, rows.Length)
            .Where(i => rows[i] is { Modified.Ticks: 0, Source: LibraryItemSource.Local } row && !MediaSource.IsStream(row.Paths[0]) && !MediaSource.IsDisc(row.Paths[0]))
            .ToArray();
        if (others.Length == 0) return rows;
        var read = await Task.Run(() => Array.ConvertAll(others, i => StreamingShell.Client.ReadSong(paths[i])));
        for (var i = 0; i < others.Length; i++)
        {
            var row = rows[others[i]];
            var tags = read[i];
            rows[others[i]] = new LibraryHubEntry
            {
                Title = tags.Title,
                Artist = tags.Artist,
                Album = tags.Album,
                Duration = tags.Duration,
                FileName = row.FileName,
                TrackCount = row.TrackCount,
                Paths = row.Paths,
            };
        }
        return rows;
    }

    private async Task ShowPlaylistChangesAsync()
    {
        var paths = playPaths;
        var rows = await PlaylistRowsAsync(paths);
        if (!IsLoaded || loadCts is not { IsCancellationRequested: false } load) return;
        // The playlist itself was changed meanwhile.
        if (!ReferenceEquals(paths, playPaths))
        {
            ShowChangesSoon();
            return;
        }
        ShowTracks(rows);
        PlaylistCover.Refresh();
        ShowPlaylistArtists(load.Token);
    }

    // The songs, the playlist's details (full description, larger artwork) and its animated art load together, and each
    // shows as soon as it arrives.
    private async Task LoadStreamingPlaylistAsync(CancellationToken ct)
    {
        if (streamingPlaylist?.ExternalUrl is not { } url) return;
        var cover = LoadStreamingPlaylistDetailsAsync(streamingPlaylist, url, ct);
        // Apple Music gives some playlists their own animated art, on the playlist's page.
        var animatedArt = AppleMusicLinkParser.IsAppleMusicUrl(url)
            ? ArtistCardArtwork.LoadAlbumHeroMediaAsync(albumTitle: "", artistName: "", settings, url, cancellationToken: ct)
            : NoAnimatedArt();

        var collection = await StreamingService.Instance.ResolveCollectionAsync(url, ct);
        if (ct.IsCancellationRequested) return;
        remoteTracks = collection.Tracks;
        ShowTracks(collection.Tracks.Select((track, index) => new LibraryHubEntry
        {
            Title = track.Title,
            Artist = track.Artist,
            Album = track.Album,
            TrackNumber = (uint)(index + 1),
            Duration = track.Duration,
            ArtworkUrl = track.ArtworkUrl,
            Paths = SongPaths(track, url),
        }).ToArray());
        if (collection.Error is not null)
        {
            // Not known to be empty: the error says why there is nothing, and Play can still open the playlist's link.
            ShowPlaylistEmpty(tracks.Length == 0 && playPaths.Count == 0);
            EmptyView.IsOpen = false;
            StatsText.Text = collection.Error;
        }
        ShowPlaylistArtists(ct);

        await LoadPlaylistHeroAsync(animatedArt, AlbumArtImage, await cover, ct);
    }

    // Shows the playlist's details and returns its cover: the larger one they bring, or the one its card had.
    private async Task<Uri?> LoadStreamingPlaylistDetailsAsync(StreamingHomeItem playlist, string url, CancellationToken ct)
    {
        Uri.TryCreate(playlist.ArtworkUrl, UriKind.Absolute, out var cover);
        if (await StreamingService.Instance.GetPlaylistDetailsAsync(url, ct) is not { } details || ct.IsCancellationRequested) return cover;

        ShowDescription(string.IsNullOrWhiteSpace(details.Description) ? details.Curator : details.Description);
        if (Uri.TryCreate(details.ArtworkUrl, UriKind.Absolute, out var larger))
        {
            ShowCoverImage(larger);
            cover = larger;
        }
        return cover;
    }

    // There is nothing to play, shuffle, add or share in an empty playlist, so all of that goes. Its picture, name and
    // description can still be changed from its card on the Playlists page.
    private void ShowPlaylistEmpty(bool isEmpty)
    {
        if (!isPlaylist) return;
        EmptyView.IsOpen = isEmpty;
        TracksHeading.Visibility = (!isEmpty).ToVisibility();
        CommandBar.Visibility = (!isEmpty).ToVisibility();
    }

    // A credit such as "Anne-Marie & Little Mix" counts for each of its artists. The library helps tell those apart
    // from bands with an "&" in their name.
    private void ShowPlaylistArtists(CancellationToken ct) => ShowFeaturedArtists(
        viewModel.HubCatalog?.ArtistsIn(tracks.Where(t => !string.IsNullOrWhiteSpace(t.Artist)).Select(t => t.Artist)) ?? [], ct);

    private void ShowFeaturedArtists(IEnumerable<string> names, CancellationToken ct)
    {
        var catalog = viewModel.HubCatalog;
        var inLibrary = LibraryHubEntries.Build(catalog, LibraryHubKind.Artists)
            .GroupBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Paths, StringComparer.OrdinalIgnoreCase);
        var artists = names.Take(MaxFeaturedArtists).Select(name =>
        {
            var paths = inLibrary.GetValueOrDefault(name) ?? [];
            var entry = new LibraryHubEntry { Title = name, Artist = name, Paths = paths };
            entry.Card.SetSize(LibraryCardSize.Small);
            entry.Card.TrackCountVisibility = Visibility.Collapsed;
            // An artist with nothing in the library has nothing to play from here.
            if (paths.Count == 0) entry.Card.PlayButtonVisibility = Visibility.Collapsed;
            LibraryHubController.AttachCommands(entry, _ => PlayPaths(paths), _ => ArtistOpened?.Invoke(this, name));
            return entry;
        }).ToArray();
        FeaturedArtistsList.ItemsSource = artists;
        FeaturedArtistsSection.Visibility = (artists.Length > 0).ToVisibility();
        foreach (var artist in artists) viewModel.Run(() => LoadFeaturedArtistPhotoAsync(artist, ct));
    }

    private async Task LoadFeaturedArtistPhotoAsync(LibraryHubEntry artist, CancellationToken ct)
    {
        var photo = await ArtistCardArtwork.LoadAsync(artist.Title, ApplePicture.Photo, settings);
        if (photo is not null && !ct.IsCancellationRequested) LibraryHubController.ApplyCover(artist.Card, photo);
    }

    private void OnFeaturedArtistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry artist) ArtistOpened?.Invoke(this, artist.Title);
    }

    private void OnFeaturedArtistRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, FeaturedArtistsList, LibraryHubKind.Artists, viewModel,
            showAlbum: null,
            showArtist: artist => ArtistOpened?.Invoke(this, artist.Title));

    private static Task<ArtistHeroMedia?> NoAnimatedArt() => Task.FromResult<ArtistHeroMedia?>(null);

    // The first albums in the playlist with animated art on Apple Music; null when none has any.
    private Task<ArtistHeroMedia?> FindAlbumAnimatedArtAsync(CancellationToken ct)
    {
        if (!settings.AnimatedArt) return NoAnimatedArt();
        var albums = tracks
            .Where(t => !t.IsVideo && !string.IsNullOrWhiteSpace(t.Album))
            .Select(t => (t.Album, t.Artist))
            .Distinct()
            .Take(MaxAnimatedArtLookups)
            .ToArray();
        return Task.Run(async () =>
        {
            foreach (var (album, artist) in albums)
            {
                var media = await ArtistCardArtwork.LoadAlbumHeroMediaAsync(album, artist, settings, cancellationToken: ct).ConfigureAwait(false);
                if (media?.Video is not null) return media;
            }
            return null;
        }, ct);
    }

    // Fills the hero with the items' covers, tints the page, and starts any animated art on the cover. The tint comes
    // from the playlist's own artwork (colourSource) when it has one, not from the songs' covers behind the hero.
    private async Task LoadPlaylistHeroAsync(Task<ArtistHeroMedia?> animatedArt, UIElement still, Uri? colourSource, CancellationToken ct)
    {
        var sources = tracks.Select(CoverSource.From).ToArray();
        var maxCovers = MaxHeroGridSide * MaxHeroGridSide;
        var covers = await Task.Run(() => CoverCollage.FindCoversAsync(sources, maxCovers, settings.CacheAlbumArt, ct), ct);
        // A streaming playlist's cover may have coloured the page already, as it was shown.
        var coloursFrom = colourSource ?? covers.FirstOrDefault();
        if (coloursFrom is not null && (savedPlaylist is not null || sourceColor is null))
        {
            var colour = await ArtistArtColor.DominantAsync(coloursFrom);
            if (ct.IsCancellationRequested || !IsLoaded) return;
            SetPageBackground(colour);
        }
        if (ct.IsCancellationRequested || !IsLoaded) return;
        ShowHeroCollage(covers);

        var media = await animatedArt;
        if (!ct.IsCancellationRequested && IsLoaded && media?.Video is { } video) StartCoverVideo(video, still);
    }

    // One cover fills the hero alone; more make a grid of square covers, up to 9 across, repeating covers to fill the
    // hero's height.
    private void ShowHeroCollage(IReadOnlyList<Uri> covers)
    {
        if (covers.Count == 0) return;
        if (covers.Count == 1)
        {
            ShowHeroImage(covers[0]);
            return;
        }
        heroCovers = covers;
        heroGridColumns = 0;
        LayoutHeroCollage();
        HeroImage.Visibility = Visibility.Collapsed;
        HeroCollage.Visibility = Visibility.Visible;
        FadeInElement(HeroMedia);
    }

    // Rebuilds the grid only when its shape changes; a resize within the same shape just resizes the cells.
    private void LayoutHeroCollage()
    {
        if (heroCovers.Count < 2 || HeroMedia.Width is not (> 0 and var width) || HeroMedia.Height is not (> 0 and var height)) return;
        var columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(heroCovers.Count)), 2, MaxHeroGridSide);
        var cellSize = CoverCollage.SquareCellSize(width, columns);
        var rows = CoverCollage.RowsToFill(height, cellSize);
        if (columns == heroGridColumns && rows == heroGridRows)
        {
            CoverCollage.ResizeCells(HeroCollage, cellSize);
            return;
        }
        heroGridColumns = columns;
        heroGridRows = rows;
        var pictures = CoverCollage.Fill(HeroCollage, heroCovers, columns, columns * rows, decodePixelWidth: (int)Math.Clamp(cellSize, 160, 600), cellSize);
        heroCollageAnimator?.Stop();
        heroCollageAnimator = CoverCollageAnimator.Start(HeroCollage, pictures);
    }

    private void StopHeroCollageAnimation()
    {
        heroCollageAnimator?.Stop();
        heroCollageAnimator = null;
    }

    private void ShowDescription(string? description)
    {
        DescriptionText.Text = description ?? string.Empty;
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(description) ? Visibility.Collapsed : Visibility.Visible;
    }

    // The user's cover, or a grid of the playlist's first covers.
    private void ShowPlaylistCover(SavedPlaylist playlist)
    {
        AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
        AlbumArtImage.Visibility = Visibility.Collapsed;
        PlaylistCover.Visibility = Visibility.Visible;
        PlaylistCover.Playlist = playlist;
        PlaylistCover.Refresh();
    }

    // A streaming playlist cannot be queued as files, so the Play menu offers the service's own page instead.
    private static MenuFlyout BuildStreamingPlayMenu(StreamingHomeItem item)
    {
        var flyout = new MenuFlyout();
        if (Uri.TryCreate(item.ExternalUrl, UriKind.Absolute, out var uri))
        {
            var service = item.Provider == StreamingProvider.AppleMusic ? "Apple Music" : "Spotify";
            flyout.Items.Add(MenuItem(Strings.Format("Menu_OpenInService.Text", service), Icons.OpenInNewWindow,
                () => _ = Windows.System.Launcher.LaunchUriAsync(uri)));
        }
        return flyout;
    }

    private MenuFlyout BuildStreamingAddToMenu(StreamingHomeItem playlist)
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => FillAddToMenu(flyout.Items, new LibraryHubEntry { Title = playlist.Title, Paths = playPaths });
        return flyout;
    }

    private MenuFlyout BuildStreamingShareMenu(StreamingHomeItem playlist)
    {
        var flyout = new MenuFlyout();
        if (playlist.ExternalUrl is not { Length: > 0 } url) return flyout;
        flyout.Items.Add(MenuItem(Strings.Get("Menu_ShareLink.Text"), Icons.Share, () => viewModel.Run(() => viewModel.ShareTextAsync(url, playlist.Title))));
        if (EmbedCode.CanCopy(url)) flyout.Items.Add(EmbedCode.MenuItem(url, ofAlbum: false, viewModel));
        return flyout;
    }

    // The queue, the favourites and the playlists. Made as it opens, since the songs may be favourites by now.
    private void FillAddToMenu(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry)
    {
        items.Clear();
        SongTasteMenu.AddFavouriteTo(items, entry, viewModel);
        LibraryContextMenu.AddToItems(items, entry, viewModel);
    }

    private MenuFlyout BuildSavedPlayMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(playPaths, playNext: true)));
        return flyout;
    }

    // Play next first, then the shared Add to submenu, the same as the album page.
    private MenuFlyout BuildSavedAddToMenu()
    {
        var flyout = new MenuFlyout();
        // Made as it opens, once the songs are known.
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(playPaths, playNext: true)));
            flyout.Items.Add(new MenuFlyoutSeparator());
            LibraryContextMenu.AddToItems(flyout.Items, new LibraryHubEntry { Title = Saved.Name, Paths = playPaths }, viewModel);
        };
        return flyout;
    }

    private MenuFlyout BuildSavedShareMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(MenuItem(Strings.Get("Menu_SharePlaylistInfo.Text"), null, () => viewModel.Run(ShareInfoAsync)));
        flyout.Items.Add(MenuItem(Strings.Get("Menu_SharePlaylistFile.Text"), null, () => viewModel.Run(SharePlaylistFileAsync)));
        var files = MenuItem(Strings.Get("Menu_ShareAllFiles.Text"), null, () =>
            viewModel.Run(() => viewModel.ShareFilesAsync(playPaths.Where(path => MediaSource.Allows(path, MediaActions.ShareFile)).ToList(), Saved.Name)));
        flyout.Items.Add(files);
        // Streamed songs have no files to share.
        flyout.Opening += (_, _) => files.Visibility = playPaths.Any(path => MediaSource.Allows(path, MediaActions.ShareFile)).ToVisibility();
        return flyout;
    }

    private async Task ShareInfoAsync()
    {
        var text = Strings.Format("Share_PlaylistInfo.Text", Saved.Name, tracks.Length.ToString(CultureInfo.CurrentCulture));
        if (!string.IsNullOrWhiteSpace(Saved.Description)) text += Environment.NewLine + Saved.Description;
        await viewModel.ShareTextAsync(text, Saved.Name);
    }

    private Task SharePlaylistFileAsync() =>
        System.IO.File.Exists(Saved.FilePath)
            ? viewModel.ShareFilesAsync(new[] { Saved.FilePath }, Saved.Name)
            : Task.CompletedTask;

    private MenuFlyout BuildSavedOptionsMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(MenuItem(Strings.Get("Menu_ChangeCover.Text"), Icons.Cover, () => viewModel.Run(ChangeCoverAsync)));
        var removeCover = MenuItem(Strings.Get("Menu_RemoveCover.Text"), Icons.Delete, () => viewModel.Run(() => ApplyCoverAsync(null)));
        flyout.Opening += (_, _) => removeCover.IsEnabled = !string.IsNullOrWhiteSpace(Saved.CoverPath);
        flyout.Items.Add(removeCover);
        flyout.Items.Add(MenuItem(Strings.Get("Menu_EditDescription.Text"), Icons.Info, () => viewModel.Run(EditDescriptionAsync)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem(Strings.Get("Menu_ExportPlaylist.Text"), Icons.Export, () => viewModel.Run(ExportAsync)));
        flyout.Items.Add(MenuItem(Strings.Get("Menu_RenamePlaylist.Text"), Icons.Rename, () => viewModel.Run(RenameAsync)));
        return flyout;
    }

    private async Task ChangeCoverAsync()
    {
        var picked = await viewModel.PickPlaylistCoverAsync();
        if (picked is null) return;
        await ApplyCoverAsync(picked);
    }

    // A new cover changes the hero too, so the page reloads around it.
    private async Task ApplyCoverAsync(string? sourcePath)
    {
        var updated = await viewModel.SetPlaylistCoverAsync(Saved, sourcePath);
        if (updated is null) return;
        savedPlaylist = updated;
        motion.Stop(AlbumArtVideo);
        Reload();
    }

    private async Task ExportAsync()
    {
        var path = await viewModel.PickPlaylistSaveLocationAsync(Saved.Name);
        if (path is not null) await viewModel.ExportPlaylistAsync(Saved, path);
    }

    private async Task EditDescriptionAsync()
    {
        var description = await PlaylistDescriptionDialog.ShowAsync(XamlRoot, Saved.Description);
        if (description is null) return;
        var updated = await viewModel.SetPlaylistDescriptionAsync(Saved, description);
        if (updated is null) return;
        savedPlaylist = updated;
        ShowDescription(updated.Description);
    }

    private async Task RenameAsync()
    {
        var name = await PlaylistNameDialog.ShowAsync(XamlRoot, Strings.Get("Playlists_RenameTitle.Text"), Strings.Get("Playlists_RenameConfirm.Text"), Saved.Name);
        if (name is null || name == Saved.Name) return;
        viewModel.RenameSavedPlaylist(Saved, name);
        savedPlaylist = Saved with { Name = name };
        TitleText.Text = name;
    }

    // A streamed song gets the library's song menu, offering only what streamed media allows.
    private void OnStreamingItemRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, ItemList, LibraryHubKind.Songs, viewModel, RaiseShowAlbum, RaiseShowArtist);

    private void OnSavedItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (LibraryContextMenu.FindEntry(e.OriginalSource) is not { } entry) return;
        var index = Array.IndexOf(tracks, entry);
        if (index < 0) return;
        var up = LibraryContextMenu.PlaylistItem(Strings.Get("Menu_MovePlaylistItemUp.Text"), Icons.MoveUp, index > 0, () => MoveTrack(entry, -1));
        var down = LibraryContextMenu.PlaylistItem(Strings.Get("Menu_MovePlaylistItemDown.Text"), Icons.MoveDown, index < tracks.Length - 1, () => MoveTrack(entry, 1));
        var remove = LibraryContextMenu.PlaylistItem(Strings.Get("Menu_RemoveFromPlaylist.Text"), Icons.Delete, enabled: true, () => EditSaved(() => viewModel.RemovePlaylistEntryAsync(Saved, index)));
        // Every song of the favourites has Remove from favourites already.
        LibraryContextMenu.Show(e, ItemList, LibraryHubKind.Songs, viewModel, RaiseShowAlbum, RaiseShowArtist, removeFromRecent: null,
            isFavourites ? [up, down] : [up, down, remove]);
    }

    private void RaiseShowAlbum(LibraryHubEntry song) => ShowAlbumRequested?.Invoke(this, song);

    private void RaiseShowArtist(LibraryHubEntry song) => ShowArtistRequested?.Invoke(this, song);

    // Applies a playlist edit, then reloads so the list, counts and covers match the file on disk.
    private void EditSaved(Func<Task> edit) => viewModel.Run(async () =>
    {
        // The edit names a song by its place, which moves still being saved would change.
        await savingMoves;
        await edit();
        // The favourites say so themselves.
        if (!isFavourites) Reload();
    });
}
