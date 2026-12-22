using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rise.App.Player.Hub;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class StreamingProviderHomeView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(StreamingProviderHomeViewModel),
        typeof(StreamingProviderHomeView),
        new PropertyMetadata(null));

    public StreamingProviderHomeView()
    {
        InitializeComponent();
    }

    public StreamingProviderHomeViewModel? ViewModel
    {
        get => (StreamingProviderHomeViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    // The grids' cards; a strip's cards are seen to by the strip itself (MediaStripSection).
    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
        StreamingCardFactory.PrepareCard(args);

    // Set by the page hosting the view; the item menus act through it.
    internal IContentHubHost? Host { get; set; }

    // Raised by the menus' Show album and Show artist items, with the card or song row the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    // Cards and song rows get the library's menu, offering only what streamed media allows.
    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Host is null || sender is not UIElement anchor) return;
        LibraryContextMenu.ShowStreamingItem(e, anchor, Host,
            showAlbum: item => ShowAlbumRequested?.Invoke(this, item),
            showArtist: item => ShowArtistRequested?.Invoke(this, item));
    }

    private void OnCardItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry)
            entry.OpenCommand?.Execute(null);
    }

    private void OnTrackItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StreamingTrackRowViewModel track)
            track.PlayCommand.Execute(null);
    }
}

public sealed partial class StreamingSectionTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AlbumGridTemplate { get; set; }
    public DataTemplate? ArtistGridTemplate { get; set; }
    public DataTemplate? HorizontalStripTemplate { get; set; }
    public DataTemplate? HorizontalCompactStripTemplate { get; set; }
    public DataTemplate? TrackListTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
    {
        if (item is not StreamingSectionViewModel section) return base.SelectTemplateCore(item, container);

        if (section.IsTrackListLayout) return TrackListTemplate;
        if (section.IsHorizontalLayout)
        {
            // Small horizontal cards render as a 2-row compact quick-picks grid (Spotify/Apple Recently Played style);
            // Medium/Large horizontal cards render as a single-row hero strip.
            var firstSize = section.Cards.Count > 0 ? section.Cards[0].Card.CardWidth : 168;
            return firstSize <= 140 ? HorizontalCompactStripTemplate : HorizontalStripTemplate;
        }
        return section.IsArtistGrid ? ArtistGridTemplate : AlbumGridTemplate;
    }
}
