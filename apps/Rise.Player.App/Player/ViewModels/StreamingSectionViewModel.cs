using System;
using System.Collections.Generic;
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

    // The row as a library entry, so it gets the same menu as a song in the library.
    internal LibraryHubEntry ToEntry() => new()
    {
        Title = Item.Title,
        Artist = Item.Subtitle,
        Duration = Item.Duration,
        IsVideo = Item.Kind == StreamingItemKind.MusicVideo,
        Paths = string.IsNullOrWhiteSpace(Item.ExternalUrl) ? Array.Empty<string>() : new[] { Item.ExternalUrl },
    };

    public BitmapImage? EnsureArtwork()
    {
        if (artwork is null && Uri.TryCreate(Item.ArtworkUrl, UriKind.Absolute, out var uri))
            artwork = new BitmapImage(uri) { DecodePixelWidth = 72 };
        return artwork;
    }
}

public sealed class StreamingSectionViewModel
{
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
                cards.Add(StreamingCardFactory.Create(item, cardSize, onPlayItem, onOpenAlbum, onOpenPlaylist));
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

    private static LibraryCardSize MapCardSize(StreamingCardSize size) => size switch
    {
        StreamingCardSize.Small => LibraryCardSize.Small,
        StreamingCardSize.Large => LibraryCardSize.Large,
        _ => LibraryCardSize.Medium
    };
}
