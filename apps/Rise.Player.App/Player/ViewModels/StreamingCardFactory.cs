using System;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.Library;

namespace Rise.App.Player.ViewModels;

/// <summary>
/// Builds the card for an item a streaming service lists (an album, playlist, artist, song, station, music video or concert),
/// and says what that card's menu offers and how it plays. Every page that shows such cards builds them here, so a
/// card looks and behaves the same wherever it appears.
/// </summary>
internal static class StreamingCardFactory
{
    private const MediaActions PlayAndShare = MediaActions.Play | MediaActions.ShareInfo | MediaActions.ShareLink;
    // A video is played, queued, kept in playlists and shared by its link; it has no album or artist page of its own to show.
    private const MediaActions VideoActions = MediaActions.Play | MediaActions.Queue | MediaActions.AddToPlaylist | MediaActions.ShareLink;

    // The service item behind each card, which says what kind of thing the card is.
    private static readonly ConditionalWeakTable<LibraryHubEntry, StreamingHomeItem> CardItems = new();

    /// <summary>
    /// The card for <paramref name="item"/>. Its play button runs <paramref name="play"/>. Clicking it opens an album
    /// through <paramref name="openAlbum"/>, a playlist through <paramref name="openPlaylist"/> and an artist through
    /// <paramref name="openArtist"/>; anything else, and one of those given no way to open, plays.
    /// <paramref name="showSource"/> puts the service's logo on the card, for a page that mixes it with the library.
    /// </summary>
    internal static LibraryHubEntry Create(
        StreamingHomeItem item,
        LibraryCardSize cardSize,
        Action<StreamingHomeItem> play,
        Action<LibraryHubEntry>? openAlbum = null,
        Action<StreamingHomeItem>? openPlaylist = null,
        Action<LibraryHubEntry>? openArtist = null,
        bool showSource = false,
        int trackNumber = 0)
    {
        var playCommand = new RelayCommand(() => play(item));
        var isVideo = item.Kind == StreamingItemKind.MusicVideo;
        var entry = new LibraryHubEntry
        {
            Title = item.Title,
            Artist = item.Subtitle,
            // A song names its album when its service did; otherwise the album is found from the song when it is asked for.
            Album = item.Kind == StreamingItemKind.Album ? item.Title : item.Album,
            TrackNumber = (uint)trackNumber,
            TrackCount = item.TrackCount,
            Year = item.Year,
            Duration = item.Duration,
            IsVideo = isVideo,
            ArtworkUrl = string.IsNullOrWhiteSpace(item.ArtworkUrl) ? null : item.ArtworkUrl,
            Paths = string.IsNullOrWhiteSpace(item.ExternalUrl)
                ? Array.Empty<string>()
                : new[] { item.ExternalUrl },
            PlayCommand = playCommand,
            Source = showSource ? LibraryHubEntries.SourceOfProvider(item.Provider) : LibraryItemSource.Local,
            InLibrary = !showSource,
        };
        entry.OpenCommand = entry.Paths.Count == 0
            ? playCommand
            : item.Kind switch
            {
                StreamingItemKind.Album when openAlbum is not null => new RelayCommand(() => openAlbum(entry)),
                StreamingItemKind.Artist when openArtist is not null => new RelayCommand(() => openArtist(entry)),
                StreamingItemKind.Playlist when openPlaylist is not null => new RelayCommand(() => openPlaylist(item)),
                _ => playCommand
            };

        entry.Card.SetSize(cardSize);
        entry.Card.TitleVisibility = Visibility.Visible;
        entry.Card.TrackCountVisibility = item.TrackCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.YearVisibility = item.Year > 0 ? Visibility.Visible : Visibility.Collapsed;
        // A video card shows its length under its title.
        entry.Card.RuntimeVisibility = isVideo && item.Duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.DetailsVisibility = Visibility.Visible;
        entry.Card.PlaceholderVisibility = Visibility.Visible;
        if (item.Kind == StreamingItemKind.Concert) entry.Card.PlayButtonVisibility = Visibility.Collapsed;

        CardItems.AddOrUpdate(entry, item);

        return entry;
    }

    /// <summary>
    /// Plays an item by its link on its service, or failing that its preview clip. The player works out where the
    /// link plays from. A concert has nothing to play, so its page opens in the browser.
    /// </summary>
    internal static void Play(IContentHubHost host, StreamingHomeItem item)
    {
        if (item.Kind == StreamingItemKind.Concert)
        {
            if (Uri.TryCreate(item.ExternalUrl, UriKind.Absolute, out var page))
                host.Run(async () => await Windows.System.Launcher.LaunchUriAsync(page));
            return;
        }
        if (item.QueuePath is not null || IsSpotifyVideo(item))
        {
            host.Run(() => host.OpenRemoteTracksAsync(new[] { item.ToTrack() }, 0));
            return;
        }
        var target = !string.IsNullOrWhiteSpace(item.ExternalUrl)
            ? item.ExternalUrl
            : item.PreviewUrl;
        if (string.IsNullOrWhiteSpace(target)) return;
        host.Run(() => host.OpenAsync(new[] { target }, scanFolder: false));
    }

    /// <summary>
    /// The menu for a card or song row (its DataContext): the entry it acts on, the library kind whose menu it takes,
    /// and what its kind allows. Artists and stations can only be played and shared: neither is a list of songs to queue.
    /// A playlist has no artist to show: its subtitle names whoever made it. A music video gets the video menu whether
    /// it is shown as a card or, in a list of songs, as a row.
    /// </summary>
    internal static StreamingMenuTarget? MenuTargetFor(object? dataContext) => dataContext switch
    {
        StreamingTrackRowViewModel { Item.Kind: StreamingItemKind.MusicVideo } row => new StreamingMenuTarget(row.ToEntry(), LibraryHubKind.Videos, VideoActions),
        StreamingTrackRowViewModel row => new StreamingMenuTarget(row.ToEntry(), LibraryHubKind.Songs, MediaActions.All),
        LibraryHubEntry entry when CardItems.TryGetValue(entry, out var item) => item.Kind switch
        {
            StreamingItemKind.Track => new StreamingMenuTarget(entry, LibraryHubKind.Songs, MediaActions.All),
            StreamingItemKind.Artist => new StreamingMenuTarget(entry, LibraryHubKind.Artists, PlayAndShare),
            StreamingItemKind.Station => new StreamingMenuTarget(entry, LibraryHubKind.Songs, PlayAndShare),
            StreamingItemKind.Playlist => new StreamingMenuTarget(entry, LibraryHubKind.Albums, MediaActions.All & ~MediaActions.Details),
            StreamingItemKind.MusicVideo => new StreamingMenuTarget(entry, LibraryHubKind.Videos, IsSpotifyVideo(item) ? MediaActions.ShareLink : VideoActions),
            StreamingItemKind.Concert => new StreamingMenuTarget(entry, LibraryHubKind.Videos, MediaActions.ShareLink),
            _ => new StreamingMenuTarget(entry, LibraryHubKind.Albums, MediaActions.All)
        },
        _ => null
    };

    // Spotify's link to a music video plays its song, so the link can be shared but the video has to be found by name.
    private static bool IsSpotifyVideo(StreamingHomeItem item) =>
        item is { Kind: StreamingItemKind.MusicVideo, Provider: StreamingProvider.Spotify };

    /// <summary>
    /// For a list's ContainerContentChanging: readies the container of a card as every hub card's is, and starts
    /// loading the card's picture.
    /// </summary>
    internal static void PrepareCard(ContainerContentChangingEventArgs args)
    {
        if (LibraryHubController.PrepareCard(args) && args.Item is LibraryHubEntry entry) LoadArtwork(entry);
    }

    /// <summary>
    /// Starts loading a card's picture the first time the card is shown. The picture comes from the hub's shared
    /// cache, so a card built again for another visit shows the one already decoded.
    /// </summary>
    internal static void LoadArtwork(LibraryHubEntry entry)
    {
        if (entry.Card.ArtLoaded) return;
        entry.Card.ArtLoaded = true;
        if (Uri.TryCreate(entry.ArtworkUrl, UriKind.Absolute, out var uri))
            LibraryHubController.ApplyCover(entry.Card, uri);
    }
}

internal sealed record StreamingMenuTarget(LibraryHubEntry Entry, LibraryHubKind Kind, MediaActions Limit);
