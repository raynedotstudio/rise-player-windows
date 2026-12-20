using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        StreamingSectionViewModel.LoadCardArtwork(entry);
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
