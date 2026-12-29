using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;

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
        Album = Item.Album,
        ArtworkUrl = Item.ArtworkUrl,
        Duration = Item.Duration,
        IsVideo = Item.Kind == StreamingItemKind.MusicVideo,
        Paths = string.IsNullOrWhiteSpace(Item.ExternalUrl) ? Array.Empty<string>() : new[] { Item.ExternalUrl },
    };

    public BitmapImage? EnsureArtwork()
    {
        if (artwork is null && Uri.TryCreate(Item.ArtworkUrl, UriKind.Absolute, out var uri))
        {
            artwork = new BitmapImage { DecodePixelWidth = 72 };
            SmallCovers.Show(artwork, uri, 72);
        }
        return artwork;
    }
}

public sealed class StreamingSectionViewModel
{
    // How many cards or rows a grid or list is given at a time.
    private const int ItemsPerStep = 12;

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

    /// <summary>
    /// The cards or rows shown so far of a grid or list, which cannot leave out those off screen itself. A strip does,
    /// so it takes all of <see cref="Cards"/>.
    /// </summary>
    public ObservableCollection<object> ShownItems { get; } = new();

    private IReadOnlyList<object> Items => IsTrackListLayout ? Tracks : Cards;

    /// <summary>Whether a grid or list still has cards or rows to be given.</summary>
    public bool HasMoreItems => !IsHorizontalLayout && ShownItems.Count < Items.Count;

    /// <summary>Starts a grid or list again from its first cards or rows.</summary>
    public void StartItems()
    {
        ShownItems.Clear();
        ShowMoreItems();
    }

    /// <summary>Gives a grid or list its next few cards or rows.</summary>
    public void ShowMoreItems()
    {
        if (IsHorizontalLayout) return;
        var end = Math.Min(ShownItems.Count + ItemsPerStep, Items.Count);
        for (var i = ShownItems.Count; i < end; i++) ShownItems.Add(Items[i]);
    }

    private static LibraryCardSize MapCardSize(StreamingCardSize size) => size switch
    {
        StreamingCardSize.Small => LibraryCardSize.Small,
        StreamingCardSize.Large => LibraryCardSize.Large,
        _ => LibraryCardSize.Medium
    };
}
