using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>
/// The shelves of one Explore tab. A page can hold hundreds of cards, and making them all at once freezes the app, so
/// they are made a few at a time between frames, and only as far as a little way below what is on screen.
/// </summary>
public sealed partial class StreamingProviderHomeView : UserControl
{
    // How far below the visible page shelves are made ready.
    private const double ReadyBelow = 500;

    // The feed's sections made so far, always the first ones in its order.
    private readonly ObservableCollection<StreamingSectionViewModel> shownSections = new();
    private bool stepWaiting;

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(StreamingProviderHomeViewModel),
        typeof(StreamingProviderHomeView),
        new PropertyMetadata(null, OnViewModelChanged));

    public StreamingProviderHomeView()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowMore();
    }

    public StreamingProviderHomeViewModel? ViewModel
    {
        get => (StreamingProviderHomeViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    // The cities of the listener's country, then the other countries with theirs.
    private void OnCityMenuOpening(object sender, object e)
    {
        CityMenu.Items.Clear();
        var chosen = ConcertPlace.City;
        CityMenu.Items.Add(Choice(Strings.Get("Explore_UseMyLocation"), chosen is null, null));
        CityMenu.Items.Add(new MenuFlyoutSeparator());
        var home = ConcertPlace.CountryHere;
        foreach (var city in ConcertCity.All.Where(city => city.Country == home).OrderBy(city => city.Name, StringComparer.CurrentCulture))
            CityMenu.Items.Add(Choice(city.Name, city == chosen, city));
        var others = ConcertCity.All.Where(city => city.Country != home).GroupBy(city => new RegionInfo(city.Country.ToUpperInvariant()).DisplayName);
        foreach (var country in others.OrderBy(country => country.Key, StringComparer.CurrentCulture))
        {
            var menu = new MenuFlyoutSubItem { Text = country.Key };
            foreach (var city in country.OrderBy(city => city.Name, StringComparer.CurrentCulture)) menu.Items.Add(Choice(city.Name, city == chosen, city));
            CityMenu.Items.Add(menu);
        }
    }

    private static ToggleMenuFlyoutItem Choice(string text, bool isChosen, ConcertCity? city)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChosen };
        item.Click += (_, _) => ConcertPlace.City = city;
        return item;
    }

    private async void OnLocationSettingsClick(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-location"));

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (StreamingProviderHomeView)d;
        if (e.OldValue is StreamingProviderHomeViewModel old) old.Sections.CollectionChanged -= view.OnSectionsChanged;
        if (e.NewValue is StreamingProviderHomeViewModel feed) feed.Sections.CollectionChanged += view.OnSectionsChanged;
        view.shownSections.Clear();
        view.ShowMore();
    }

    // A feed is replaced whole: emptied, then filled.
    private void OnSectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) shownSections.Clear();
        WaitForStep();
    }

    private void OnPageViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => ShowMore();

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ReachEdges();
        ShowMore();
    }

    // The page scrolls over the hub's margins too, so that its shelves are not cut off before the edge of the window.
    private void ReachEdges()
    {
        DependencyObject? around = this;
        while (around is not null and not Grid { Name: "HubContentHost" }) around = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(around);
        var side = around is Grid host ? host.Padding.Left : 0;
        if (PageContent.Padding.Left == side) return;
        PageContent.Padding = new Thickness(side, 0, side, 0);
        PageScroll.Margin = new Thickness(-side, 0, -side, 0);
    }

    /// <summary>Makes the next few cards when the page is short of them, then waits for them to be laid out.</summary>
    internal void ShowMore()
    {
        if (stepWaiting || !IsLoaded || Visibility != Visibility.Visible || ViewModel is not { } feed) return;
        var isFilled = PageScroll.ExtentHeight > PageScroll.VerticalOffset + PageScroll.ViewportHeight + ReadyBelow;
        if (isFilled && shownSections.Count > 0) return;

        if (shownSections.Count > 0 && shownSections[^1] is { HasMoreItems: true } last) last.ShowMoreItems();
        else if (shownSections.Count < feed.Sections.Count)
        {
            var next = feed.Sections[shownSections.Count];
            next.StartItems();
            shownSections.Add(next);
        }
        else return;
        WaitForStep();
    }

    private void WaitForStep()
    {
        if (stepWaiting) return;
        stepWaiting = true;
        SectionsList.LayoutUpdated += OnStepLaidOut;
        // Nothing else may be about to change the layout.
        SectionsList.InvalidateArrange();
    }

    // Low priority lets the frame be drawn and input handled before the next step.
    private void OnStepLaidOut(object? sender, object e)
    {
        SectionsList.LayoutUpdated -= OnStepLaidOut;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            stepWaiting = false;
            ShowMore();
        });
    }

    internal void ScrollToTop() => PageScroll.ChangeView(null, 0, null, disableAnimation: true);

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
        if (e.ClickedItem is StreamingTrackRowViewModel track && SongClicks.Plays(track))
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
