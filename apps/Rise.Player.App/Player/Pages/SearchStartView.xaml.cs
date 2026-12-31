using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>A genre to look around in, with a cover of it.</summary>
public sealed record GenreTile(string Name, string Count, Brush Background, LibraryHubEntry Sample);

/// <summary>
/// What the search page shows before anything is searched for: what was searched for and played lately, the genres of the
/// library, and suggestions from it and from a streaming service. Each part is only there while it has something.
/// </summary>
internal sealed partial class SearchStartView : UserControl
{
    private const int MostRecent = 16;
    private const int MostShelves = 2;
    private const double WidestSearch = 240;

    // From one corner of a tile to the other. Dark enough for white text. Those next to each other are far apart in hue.
    private static readonly (uint From, uint To)[] TileColours =
    [
        (0x8B1FA9, 0x4B1D95), (0x0B6E99, 0x123F7A), (0xB3261E, 0x6D1236), (0x0F7B4F, 0x0B4A4A),
        (0xB4460F, 0x7A1F2B), (0x3B49C4, 0x232A7C), (0xA61E69, 0x5B1663), (0x4B6A12, 0x1F4A2B),
        (0x5B4FC9, 0x7A2A8C), (0x8A5A00, 0x6B2F12), (0x1B6F8A, 0x2A3E8F), (0x9C2C4F, 0x4A1F6E),
    ];

    private readonly IContentHubHost host;
    private readonly SearchCards cards;
    private readonly SearchNavigation navigation;
    private int refreshes;
    private (RiseHubCatalog? Catalog, int Day, string Recent)? shown;
    private StreamingProviderHomeViewModel? feed;
    private StreamingProvider[] feedOf = [];

    /// <summary>Raised with a search to make again.</summary>
    internal event Action<string>? SearchChosen;
    internal event Action<string>? GenreChosen;
    internal event Action<LibraryHubEntry>? AlbumOpened;
    internal event Action<string>? ArtistOpened;
    internal event Action<LibraryHubEntry>? ShowAlbumRequested;
    internal event Action<LibraryHubEntry>? ShowArtistRequested;

    /// <summary>Raised once it is known whether there is anything to show.</summary>
    internal event Action? Refreshed;

    /// <summary>Whether there is nothing at all to show, such as before there is a library.</summary>
    internal bool IsEmpty { get; private set; }

    internal SearchStartView(IContentHubHost host, SearchCards cards, SearchNavigation navigation)
    {
        this.host = host;
        this.cards = cards;
        this.navigation = navigation;
        InitializeComponent();
        RecentStrip.Title = Strings.Get("Search_PlayedLately");
        ArtistStrip.Title = Strings.Get("Search_Artists");
        AddedStrip.Title = Strings.Get("Search_Added");
        AlbumStrip.Title = Strings.Get("Search_Albums");
        RecentStrip.Prepare = card => cards.LoadCover(card, card.IsVideo ? SearchCategory.Videos : SearchCategory.Songs);
        ArtistStrip.Prepare = card => cards.Prepare(card, SearchCategory.Artists);
        AddedStrip.Prepare = AlbumStrip.Prepare = card => cards.Prepare(card, SearchCategory.Albums);
        // The page is kept and shown again, so it listens each time it comes back.
        Loaded += (_, _) =>
        {
            host.PropertyChanged -= OnHostChanged;
            ExploreSource.Changed -= Refresh;
            host.PropertyChanged += OnHostChanged;
            ExploreSource.Changed += Refresh;
        };
        Unloaded += (_, _) =>
        {
            host.PropertyChanged -= OnHostChanged;
            ExploreSource.Changed -= Refresh;
        };
    }

    private void OnHostChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IContentHubHost.RecentlyPlayed)) Refresh();
    }

    /// <summary>Shows how things are now. What has not changed stays as it is.</summary>
    internal void Refresh() => host.Run(RefreshAsync);

    private async Task RefreshAsync()
    {
        var number = ++refreshes;
        ShowSearches();
        var recent = host.RecentlyPlayed;
        var paths = recent.SelectMany(item => (item.Elsewhere ?? []).Prepend(item.Path)).ToArray();
        var now = (Catalog: host.HubCatalog, Day: DateOnly.FromDateTime(DateTime.Now).DayNumber, Recent: string.Join('\n', paths));
        if (shown != now)
        {
            SearchStart? start = null;
            try
            {
                if (now.Catalog is { } catalog) start = await Task.Run(() => catalog.SearchStart(paths, now.Day));
            }
            // The library was replaced meanwhile. The page is told of that too.
            catch (ObjectDisposedException) { return; }
            if (number != refreshes) return;
            // Playing something changes only what was played lately. The suggestions stay until the next day.
            var isSameLibrary = shown is { } last && ReferenceEquals(last.Catalog, now.Catalog) && last.Day == now.Day;
            shown = now;
            Show(RecentStrip, [.. recent.Take(MostRecent).Select(CreateRecent)]);
            if (!isSameLibrary) ShowLibrary(start);
        }
        SayWhetherEmpty();
        await ShowServiceAsync(number);
    }

    private void SayWhetherEmpty()
    {
        IsEmpty = ((UIElement[])[SearchesSection, RecentStrip, GenresSection, ArtistStrip, AddedStrip, AlbumStrip, ServiceSections])
            .All(section => section.Visibility == Visibility.Collapsed);
        Refreshed?.Invoke();
    }

    private void ShowLibrary(SearchStart? start)
    {
        Genres.ItemsSource = (start?.Genres ?? []).Select((genre, at) => new GenreTile(genre.Name, CountOf(genre.SongCount), BrushOf(at), LibraryHubEntries.FromCore(genre.Sample))).ToArray();
        GenresSection.Visibility = (start?.Genres.Length > 0).ToVisibility();
        Show(ArtistStrip, CardsOf(start?.Artists, artist => ArtistOpened?.Invoke(artist.Title)));
        Show(AddedStrip, CardsOf(start?.Added, album => AlbumOpened?.Invoke(album)));
        Show(AlbumStrip, CardsOf(start?.Albums, album => AlbumOpened?.Invoke(album)));
    }

    private List<LibraryHubEntry> CardsOf(HubEntry[]? entries, Action<LibraryHubEntry> open)
    {
        var made = LibraryHubEntries.FromCore(entries ?? []);
        foreach (var card in made) LibraryHubController.AttachCommands(card, cards.Play, open);
        return made;
    }

    private static void Show(MediaStripSection strip, List<LibraryHubEntry> entries)
    {
        strip.Visibility = (entries.Count > 0).ToVisibility();
        strip.ItemsSource = entries;
    }

    private static string CountOf(int songs) => Strings.Format(songs == 1 ? "Hub_Stat_Song_One.Text" : "Hub_Stat_Songs_Many.Text", songs);

    private static LinearGradientBrush BrushOf(int at)
    {
        var (from, to) = TileColours[at % TileColours.Length];
        return new LinearGradientBrush
        {
            StartPoint = new(0, 0),
            EndPoint = new(1, 1),
            GradientStops = { new GradientStop { Color = ColourOf(from), Offset = 0 }, new GradientStop { Color = ColourOf(to), Offset = 1 } },
        };

        static Windows.UI.Color ColourOf(uint rgb) => Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    // ---- Recent searches ----

    private void ShowSearches()
    {
        var searches = RecentSearches.All;
        SearchesSection.Visibility = (searches.Count > 0).ToVisibility();
        if (Searches.Children.OfType<FrameworkElement>().Select(pill => pill.Tag as string).SequenceEqual(searches)) return;
        Searches.Children.Clear();
        foreach (var search in searches) Searches.Children.Add(CreatePill(search));
    }

    // The search, and a smaller button that forgets it, in one shape.
    private Grid CreatePill(string search)
    {
        var text = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE81C", FontSize = 14, Opacity = 0.75 },
                new TextBlock { Text = search, MaxWidth = WidestSearch, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var again = new Button { Content = text, Padding = new Thickness(12, 6, 6, 6), CornerRadius = new CornerRadius(15, 0, 0, 15) };
        AutomationProperties.SetName(again, search);
        again.Click += (_, _) => SearchChosen?.Invoke(search);

        var forget = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
            Padding = new Thickness(8, 6, 11, 6),
            CornerRadius = new CornerRadius(0, 15, 15, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var name = Strings.Format("Search_Forget", search);
        AutomationProperties.SetName(forget, name);
        ToolTipService.SetToolTip(forget, name);
        forget.Click += (_, _) => Forget(search);

        foreach (var button in new[] { again, forget })
        {
            button.BorderThickness = new Thickness(0);
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        var pill = new Grid
        {
            Tag = search,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Style = (Style)Resources["SearchPillStyle"],
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { again, forget },
        };
        Grid.SetColumn(forget, 1);
        return pill;
    }

    private void Forget(string? search)
    {
        RecentSearches.Remove(search);
        ShowSearches();
        SayWhetherEmpty();
    }

    private void OnClearSearchesClick(object sender, RoutedEventArgs e) => Forget(null);

    // ---- What was played lately ----

    private LibraryHubEntry CreateRecent(RecentlyPlayedItem item)
    {
        var elsewhere = item.Elsewhere ?? [];
        var play = new RelayCommand(() => host.Run(() => host.OpenRecentAsync(item)));
        var card = new LibraryHubEntry
        {
            Title = item.Title,
            Artist = item.Artist,
            Album = item.Album,
            Paths = [item.Path],
            Elsewhere = elsewhere,
            IsVideo = item.IsVideo,
            ArtworkUrl = item.ArtworkUrl,
            Source = elsewhere.Aggregate(LibraryHubEntries.SourceOfPath(item.Path), (all, path) => all | LibraryHubEntries.SourceOfPath(path)),
            PlayCommand = play,
            OpenCommand = play,
        };
        card.Card.SetSize(LibraryCardSize.Small);
        return card;
    }

    // ---- The library ----

    private void OnGenrePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (sender.ItemsSourceView.GetAt(args.Index) is GenreTile { Sample.Card.Cover: null } tile) cards.LoadCover(tile.Sample, SearchCategory.Songs);
    }

    private void OnGenreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GenreTile tile }) GenreChosen?.Invoke(tile.Name);
    }

    // ---- A streaming service ----

    private async Task ShowServiceAsync(int number)
    {
        StreamingProvider[] services = PlayerSettingsStore.Instance.StreamingEnabled ? [.. ExploreSource.Shown] : [];
        if (feed is null || !services.SequenceEqual(feedOf))
        {
            feedOf = services;
            feed = services.Length == 0 ? null
                : new StreamingProviderHomeViewModel(ExploreTabs.For(services)[0], "", item => StreamingCardFactory.Play(host, item), navigation.OpenAlbum, navigation.OpenPlaylist);
            ServiceSections.Children.Clear();
        }
        if (feed is { } read && RiseNetwork.IsOnline)
        {
            var before = read.Sections.ToArray();
            await read.EnsureLoadedAsync();
            if (number != refreshes || read != feed) return;
            var shelves = read.Sections.Where(shelf => shelf.IsHorizontalLayout && shelf.Cards.Count > 0).Take(MostShelves).ToArray();
            if (ServiceSections.Children.Count == 0 || !before.SequenceEqual(read.Sections))
            {
                ServiceSections.Children.Clear();
                foreach (var shelf in shelves) ServiceSections.Children.Add(CreateShelf(shelf, services));
            }
        }
        ServiceSections.Visibility = (ServiceSections.Children.Count > 0).ToVisibility();
        SayWhetherEmpty();
    }

    private MediaStripSection CreateShelf(StreamingSectionViewModel shelf, StreamingProvider[] services)
    {
        var strip = new MediaStripSection
        {
            Title = shelf.Title,
            Subtitle = services.Length == 1 && string.IsNullOrWhiteSpace(shelf.Subtitle) ? Strings.Format("Search_From", StreamingProviderNames.Of(services[0])) : shelf.Subtitle,
            ItemTemplate = (DataTemplate)Application.Current.Resources["SharedAlbumCardTemplate"],
            ItemsSource = shelf.Cards,
        };
        strip.RightTapped += (_, e) => LibraryContextMenu.ShowStreamingItem(e, strip, host, ShowAlbum, ShowArtist);
        return strip;
    }

    // ---- Menus ----

    private void ShowAlbum(LibraryHubEntry item) => ShowAlbumRequested?.Invoke(item);

    private void ShowArtist(LibraryHubEntry item) => ShowArtistRequested?.Invoke(item);

    private void OnRecentRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { DataContext: LibraryHubEntry entry }) return;
        var item = host.RecentlyPlayed.FirstOrDefault(item => item.Path == entry.Paths[0]);
        LibraryContextMenu.Show(e, RecentStrip, entry.IsVideo ? LibraryHubKind.Videos : LibraryHubKind.Songs, host, ShowAlbum, ShowArtist,
            item is null ? null : () => host.RemoveRecentlyPlayed(item));
    }

    // The artist callback of an artist's menu is its info item, which it has without one.
    private void OnArtistRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, ArtistStrip, LibraryHubKind.Artists, host, ShowAlbum, null);

    private void OnAlbumRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        LibraryContextMenu.Show(e, (UIElement)sender, LibraryHubKind.Albums, host, ShowAlbum, ShowArtist);
}
