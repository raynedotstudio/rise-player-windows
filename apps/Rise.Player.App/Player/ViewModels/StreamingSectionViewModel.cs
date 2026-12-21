using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.App.Player.ViewModels;

public sealed class StreamingTrackRowViewModel
{
    private BitmapImage? artwork;

    internal StreamingTrackRowViewModel(
        int trackNumber,
        StreamingHomeItem item,
        ICommand playCommand)
    {
        TrackNumber = trackNumber;
        Item = item;
        PlayCommand = playCommand;
    }

    public int TrackNumber { get; }
    public string TrackNumberText => TrackNumber.ToString();
    public StreamingHomeItem Item { get; }
    public string Title => Item.Title;
    public string Artist => Item.Subtitle;
    public string DurationText => Item.Duration > TimeSpan.Zero
        ? (Item.Duration.TotalHours >= 1 ? Item.Duration.ToString(@"h\:mm\:ss") : Item.Duration.ToString(@"m\:ss"))
        : "--:--";
    public ICommand PlayCommand { get; }
    public BitmapImage? Artwork => EnsureArtwork();
    public Visibility ArtworkVisibility => Artwork is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PlaceholderVisibility => Artwork is null ? Visibility.Visible : Visibility.Collapsed;

    public BitmapImage? EnsureArtwork()
    {
        if (artwork is null && Uri.TryCreate(Item.ArtworkUrl, UriKind.Absolute, out var uri))
            artwork = new BitmapImage(uri) { DecodePixelWidth = 72 };
        return artwork;
    }
}

public sealed class StreamingSectionViewModel
{
    private static readonly ConditionalWeakTable<LibraryHubEntry, string> CardArtworkUrls = new();

    internal StreamingSectionViewModel(
        StreamingHomeSection section,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum,
        Action<StreamingHomeItem> onOpenPlaylist)
    {
        Title = section.Title;
        Subtitle = section.Subtitle;
        Layout = section.Layout;

        var firstKind = section.Items.Count > 0 ? section.Items[0].Kind : StreamingItemKind.Album;
        IsArtistGrid = Layout == StreamingSectionLayout.Grid && firstKind == StreamingItemKind.Artist;

        var cardSize = MapCardSize(section.CardSize);
        if (Layout == StreamingSectionLayout.TrackList)
        {
            var tracks = new List<StreamingTrackRowViewModel>(section.Items.Count);
            for (var i = 0; i < section.Items.Count; i++)
            {
                var item = section.Items[i];
                tracks.Add(new StreamingTrackRowViewModel(
                    i + 1,
                    item,
                    new RelayCommand(() => onPlayItem(item))));
            }
            Tracks = tracks;
            Cards = Array.Empty<LibraryHubEntry>();
        }
        else
        {
            var cards = new List<LibraryHubEntry>(section.Items.Count);
            foreach (var item in section.Items)
                cards.Add(CreateCardEntry(item, cardSize, onPlayItem, onOpenAlbum, onOpenPlaylist));
            Cards = cards;
            Tracks = Array.Empty<StreamingTrackRowViewModel>();
        }
    }

    public string Title { get; }
    public string? Subtitle { get; }
    public Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(Subtitle) ? Visibility.Collapsed : Visibility.Visible;
    public StreamingSectionLayout Layout { get; }
    public bool IsArtistGrid { get; }
    public bool IsHorizontalLayout => Layout == StreamingSectionLayout.HorizontalCards;
    public bool IsTrackListLayout => Layout == StreamingSectionLayout.TrackList;

    public IReadOnlyList<LibraryHubEntry> Cards { get; }
    public IReadOnlyList<StreamingTrackRowViewModel> Tracks { get; }

    internal static bool TryGetArtworkUrl(LibraryHubEntry entry, out string? url) =>
        CardArtworkUrls.TryGetValue(entry, out url) && !string.IsNullOrWhiteSpace(url);

    internal static void LoadCardArtwork(LibraryHubEntry entry)
    {
        if (entry.Card.ArtLoaded) return;
        entry.Card.ArtLoaded = true;
        if (!CardArtworkUrls.TryGetValue(entry, out var url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;
        entry.Card.Cover = new BitmapImage(uri) { DecodePixelWidth = 360 };
        entry.Card.PlaceholderVisibility = Visibility.Collapsed;
    }

    private static LibraryCardSize MapCardSize(StreamingCardSize size) => size switch
    {
        StreamingCardSize.Small => LibraryCardSize.Small,
        StreamingCardSize.Large => LibraryCardSize.Large,
        _ => LibraryCardSize.Medium
    };

    private static LibraryHubEntry CreateCardEntry(
        StreamingHomeItem item,
        LibraryCardSize cardSize,
        Action<StreamingHomeItem> onPlayItem,
        Action<LibraryHubEntry> onOpenAlbum,
        Action<StreamingHomeItem> onOpenPlaylist)
    {
        var play = new RelayCommand(() => onPlayItem(item));
        var entry = new LibraryHubEntry
        {
            Title = item.Title,
            Artist = item.Subtitle,
            Album = item.Title,
            TrackCount = item.TrackCount,
            Year = item.Year,
            Duration = item.Duration,
            Paths = string.IsNullOrWhiteSpace(item.ExternalUrl)
                ? Array.Empty<string>()
                : new[] { item.ExternalUrl },
            PlayCommand = play,
        };
        // Albums open the album page and playlists the playlist page; anything else (artists, songs, stations) just plays.
        entry.OpenCommand = entry.Paths.Count == 0
            ? play
            : item.Kind switch
            {
                StreamingItemKind.Album => new RelayCommand(() => onOpenAlbum(entry)),
                StreamingItemKind.Playlist => new RelayCommand(() => onOpenPlaylist(item)),
                _ => play
            };

        entry.Card.SetSize(cardSize);
        entry.Card.TitleVisibility = Visibility.Visible;
        entry.Card.TrackCountVisibility = item.TrackCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.YearVisibility = item.Year > 0 ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.DetailsVisibility = Visibility.Visible;
        entry.Card.PlaceholderVisibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(item.ArtworkUrl))
            CardArtworkUrls.AddOrUpdate(entry, item.ArtworkUrl);

        return entry;
    }
}
