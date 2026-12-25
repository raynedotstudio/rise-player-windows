using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player.ViewModels;

/// <summary>One of the artist page's strips of cards, such as Music videos or Singles and EPs.</summary>
internal sealed record ArtistStrip(string Title, IReadOnlyList<LibraryHubEntry> Cards, bool IsVideos)
{
    public DataTemplate CardTemplate => (DataTemplate)Application.Current.Resources[
        IsVideos ? "SharedWideVideoCardTemplate" : "SharedAlbumCardTemplate"];
}

/// <summary>
/// What the artist page shows from the user's streaming service while the libraries are fused: everything the service
/// has for the artist, joined with what the library has so each album and song is listed once and plays from the
/// library when it is there. Without an answer from the service everything stays empty and the page shows the library
/// alone. Used on the UI thread.
/// </summary>
internal sealed partial class ArtistCatalogViewModel(
    IContentHubHost host,
    string artistName,
    StreamingArtistRef? serviceArtist,
    Action<LibraryHubEntry> openAlbum,
    Action<StreamingHomeItem> openPlaylist) : ObservableObject
{
    // An artist can have thousands of songs, which would take minutes to queue one by one. This many follow the song
    // picked, and a few before it stay within reach of Previous.
    private const int MaxQueued = 200;
    private const int QueuedBefore = 25;

    private StreamingArtistCatalog? catalog;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestReleaseVisibility), nameof(HighlightsVisibility))]
    public partial IReadOnlyList<LibraryHubEntry> LatestRelease { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TopSongsVisibility), nameof(HighlightsVisibility))]
    public partial IReadOnlyList<LibraryHubEntry> TopSongs { get; private set; } = [];

    /// <summary>The sections after the discography, in the order a service's own artist page has them.</summary>
    public ObservableCollection<ArtistStrip> Strips { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingSongsVisibility))]
    public partial bool IsLoadingSongs { get; private set; }

    public Visibility LatestReleaseVisibility => VisibleWhen(LatestRelease.Count > 0);
    public Visibility TopSongsVisibility => VisibleWhen(TopSongs.Count > 0);
    public Visibility HighlightsVisibility => VisibleWhen(LatestRelease.Count > 0 || TopSongs.Count > 0);
    public Visibility LoadingSongsVisibility => VisibleWhen(IsLoadingSongs);

    /// <summary>True once everything the service has for the artist is known.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Asks for the artist ahead of <see cref="LoadAsync"/>, which then finds the answer on its way or there.</summary>
    public void Prefetch() => _ = FindAsync();

    /// <summary>
    /// Asks the service for the artist and fills the sections: first with the start of each, which comes quickly, and
    /// again when the rest is known. <paramref name="showAlbums"/> is given the albums for the discography each time,
    /// the library's own (<paramref name="owned"/>) among them. False when the service gave no answer.
    /// </summary>
    public async Task<bool> LoadAsync(IReadOnlyList<LibraryHubEntry> owned, Action<IReadOnlyList<LibraryHubEntry>> showAlbums)
    {
        if (await FindAsync() is not { } page) return false;
        LatestRelease = page.Start.LatestRelease is { } latest ? Cards(new[] { latest }) : [];
        TopSongs = TopSongCards(page.Start.TopSongs);
        Show(page.Start, owned, showAlbums);

        var whole = await page.Whole;
        if (!ReferenceEquals(whole, page.Start)) Show(whole, owned, showAlbums);
        IsLoaded = true;
        return true;
    }

    /// <summary>Joins what the service has with the library's albums again, after those changed.</summary>
    public void ShowAgain(IReadOnlyList<LibraryHubEntry> owned, Action<IReadOnlyList<LibraryHubEntry>> showAlbums)
    {
        if (catalog is null) return;
        // The strips would otherwise keep their cards.
        Strips.Clear();
        Show(catalog, owned, showAlbums);
    }

    private Task<StreamingArtistPage?> FindAsync() => StreamingCatalog.GetArtistAsync(artistName, serviceArtist, CancellationToken.None);

    private void Show(StreamingArtistCatalog found, IReadOnlyList<LibraryHubEntry> owned, Action<IReadOnlyList<LibraryHubEntry>> showAlbums)
    {
        catalog = found;

        // Each of the library's albums goes in the section the service puts it in, and in Albums when it has none.
        var discography = new ArtistDiscography(owned.Select(album => new OwnedAlbum(
            album.Title, album.Year, album.TrackCount,
            OnDevice: album.PartlyLocal || album.Source == LibraryItemSource.Local)).ToArray());
        var singles = Albums(discography.Place(found.Singles), owned);
        var live = Albums(discography.Place(found.LiveAlbums), owned);
        var compilations = Albums(discography.Place(found.Compilations), owned);
        var albums = Albums(discography.PlaceWithRest(found.Albums), owned);

        ShowStrips(new[]
        {
            new ArtistStrip(Strings.Get("Hub_MusicVideos.Title"), Cards(found.MusicVideos), IsVideos: true),
            new ArtistStrip(Strings.Get("Hub_ArtistPlaylists"), Cards(found.Playlists), IsVideos: false),
            new ArtistStrip(Strings.Get("Hub_SinglesAndEps"), singles, IsVideos: false),
            new ArtistStrip(Strings.Get("Hub_LiveAlbums"), live, IsVideos: false),
            new ArtistStrip(Strings.Get("Hub_Compilations"), compilations, IsVideos: false),
            new ArtistStrip(Strings.Get("Hub_AppearsOn"), Cards(found.AppearsOn), IsVideos: false),
        }.Where(strip => strip.Cards.Count > 0).ToArray());
        showAlbums(albums);
    }

    // A strip that has not grown keeps its cards, and its place if it has been scrolled.
    private void ShowStrips(IReadOnlyList<ArtistStrip> strips)
    {
        for (var i = 0; i < strips.Count; i++)
        {
            if (i >= Strips.Count) Strips.Add(strips[i]);
            else if (Strips[i].Title != strips[i].Title) Strips.Insert(i, strips[i]);
            else if (Strips[i].Cards.Count != strips[i].Cards.Count) Strips[i] = strips[i];
        }
        while (Strips.Count > strips.Count) Strips.RemoveAt(Strips.Count - 1);
    }

    /// <summary>
    /// Every song the artist has released, grouped by album, the library's own (<paramref name="owned"/>) among them;
    /// null when the service gave no answer. Each row plays from there on through the list.
    /// </summary>
    public async Task<IReadOnlyList<LibraryHubGroup>?> LoadSongsAsync(IReadOnlyList<LibraryHubEntry> owned, CancellationToken cancellationToken)
    {
        if (catalog is null) return null;
        IsLoadingSongs = true;
        try
        {
            if (await StreamingCatalog.GetSongsAsync(catalog, cancellationToken) is not { } albums) return null;
            var ownedSongs = owned.Select(song => new OwnedSong(song.Paths[0], song.Title, song.Album, song.Year)).ToArray();
            return SongGroups(await Task.Run(() => ArtistDiscography.MergeSongs(ownedSongs, albums), cancellationToken), owned);
        }
        finally
        {
            IsLoadingSongs = false;
        }
    }

    public void PlayTopSongs() => Play(TopTracks(), 0);

    public void ShuffleTopSongs()
    {
        var tracks = TopTracks();
        Random.Shared.Shuffle(tracks);
        Play(tracks, 0);
    }

    private MusicTrack[] TopTracks() => catalog?.TopSongs.Select(song => song.ToTrack()).ToArray() ?? [];

    private LibraryHubEntry[] TopSongCards(IReadOnlyList<StreamingHomeItem> songs)
    {
        var tracks = songs.Select(song => song.ToTrack()).ToArray();
        return songs.Select((song, index) =>
            StreamingCardFactory.Create(song, LibraryCardSize.Small, _ => Play(tracks, index))).ToArray();
    }

    private LibraryHubGroup[] SongGroups(IReadOnlyList<DiscographySongGroup> groups, IReadOnlyList<LibraryHubEntry> owned)
    {
        var tracks = new List<MusicTrack>();
        return groups.Select(group => new LibraryHubGroup(string.IsNullOrWhiteSpace(group.Album) ? "Unknown album" : group.Album, group.Songs.Select(song =>
        {
            var index = tracks.Count;
            var entry = SongRow(song, owned, () => Play(tracks, index));
            tracks.Add(song.Song?.ToTrack() ?? LibraryTrack(entry));
            return entry;
        }).ToArray())).ToArray();
    }

    private static LibraryHubEntry SongRow(DiscographySong song, IReadOnlyList<LibraryHubEntry> owned, Action play)
    {
        if (song.Song is { } item)
            return StreamingCardFactory.Create(item, LibraryCardSize.Small, _ => play(), showSource: true, trackNumber: song.TrackNumber);
        var entry = owned[song.Owned!.Value];
        entry.PlayCommand = new RelayCommand(play);
        return entry;
    }

    private static MusicTrack LibraryTrack(LibraryHubEntry song) =>
        new(song.Title, song.Artist, song.Album, song.ArtworkUrl, PreviewUrl: null, song.Duration) { LibraryPath = song.Paths[0] };

    private void Play(IReadOnlyList<MusicTrack> tracks, int index)
    {
        if (tracks.Count == 0) return;
        host.Run(() =>
        {
            // Songs that are all in the library need nothing looked up, so they are queued together.
            if (tracks.All(track => track.LibraryPath is not null))
                return host.SetQueuePathsAsync(tracks.Select(track => track.LibraryPath!).ToArray(), index);
            var first = Math.Max(0, index - QueuedBefore);
            return host.OpenRemoteTracksAsync(tracks.Skip(first).Take(MaxQueued).ToArray(), index - first);
        });
    }

    private LibraryHubEntry[] Albums(IReadOnlyList<DiscographyAlbum> albums, IReadOnlyList<LibraryHubEntry> owned) =>
        albums.Select(album => album.Owned is { } index ? owned[index] : Card(album.Release!, showSource: true)).ToArray();

    private LibraryHubEntry[] Cards(IReadOnlyList<StreamingHomeItem> items) => items.Select(item => Card(item)).ToArray();

    private LibraryHubEntry Card(StreamingHomeItem item, bool showSource = false) =>
        StreamingCardFactory.Create(item, LibraryCardSize.Medium, play => StreamingCardFactory.Play(host, play), openAlbum, openPlaylist, showSource: showSource);

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
