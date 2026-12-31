using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class HubArtistsPage : UserControl, IHubEmptyAware, IHubPage, IHubScrolls
{
    // Raised when an artist card is clicked or its play button is pressed; the host opens the artist page.
    public event EventHandler<LibraryHubEntry>? ArtistOpened;

    // Raised by the right-click menu's Artist info item, so the hub opens that artist scrolled to its info section.
    public event EventHandler<string>? ArtistInfoRequested;

    // For whatever follows the page's scrolling, which another view does elsewhere or not at all.
    public event EventHandler? ScrollerChanged;
    bool IHubScrolls.IsCoverFlow => layouts.IsFlow;

    /// <summary>Makes the page of an artist, to be shown below Cover Flow.</summary>
    internal Func<LibraryHubEntry, UserControl>? PageOf { get; set; }

    private readonly LibraryHubController hub;
    private readonly CardLayouts layouts;
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private CancellationTokenSource? loadCts;
    private bool showArt = HubViews.IsOn("Artists.Art", true);
    private bool showLogo = HubViews.IsOn("Artists.Logo", false);
    private bool showTitle = HubViews.IsOn("Artists.Title", true);
    private bool showTrackCount = HubViews.IsOn("Artists.TrackCount", true);
    private LibraryCardSize cardSize = HubViews.Get("Artists.Size", LibraryCardSize.Medium);

    public bool IsLibraryEmpty => hub.IsEmpty;
    public event EventHandler? EmptyStateChanged { add => hub.EmptyStateChanged += value; remove => hub.EmptyStateChanged -= value; }

    void IHubPage.Close() => hub.Close();

    internal HubArtistsPage(IContentHubHost viewModel, IPlayerSettings settings)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        hub = new LibraryHubController(
            viewModel,
            LibraryHubKind.Artists,
            LibrarySortField.Title,
            this,
            Zoom,
            ZoomedInList,
            ZoomedOutList,
            CommandBar,
            IndexingRing,
            SortByText,
            emptyView: EmptyView,
            defaultGrouped: false);
        hub.EntriesRefreshed += OnEntriesRefreshed;
        ZoomedInList.ContainerContentChanging += OnArtistContainerContentChanging;
        Loaded += (_, _) =>
        {
            settings.InternetArtistArtChanged += OnInternetArtistArtChanged;
            ActualThemeChanged += OnActualThemeChanged;
        };
        Unloaded += (_, _) =>
        {
            settings.InternetArtistArtChanged -= OnInternetArtistArtChanged;
            ActualThemeChanged -= OnActualThemeChanged;
            CancelLoads();
        };
        hub.AttachFilter(FilterButton, FilterText, (Grid)Content);
        SortButton.Flyout = hub.BuildSortMenu(
            (Strings.Get("Hub_Sort_Name"), LibrarySortField.Title),
            (Strings.Get("Hub_Sort_NumberOfTracks"), LibrarySortField.TrackCount));
        ViewButton.Flyout = BuildViewMenu();
        HubViews.RestoreLayout(CardStyleSwitch, "Artists");
        layouts = hub.AttachLayouts(this, () => new CoverFlowItems(
            (DataTemplate)Application.Current.Resources["CoverFlowArtistTemplate"], (DataTemplate)Application.Current.Resources["CoverFlowArtistCaptionTemplate"], 1,
            async item =>
            {
                if (((LibraryHubEntry)item).Card.ArtLoaded) return;
                loadCts ??= new CancellationTokenSource();
                await LoadArtistArtAsync((LibraryHubEntry)item, loadCts.Token);
            },
            item => ArtistOpened?.Invoke(this, (LibraryHubEntry)item),
            item => hub.PlayEntry((LibraryHubEntry)item),
            (item, anchor, point) => LibraryContextMenu.ShowEntry((LibraryHubEntry)item, anchor, point, LibraryHubKind.Artists, viewModel, MediaActions.All, null, artist => ArtistInfoRequested?.Invoke(this, artist.Title)),
            item => PageOf?.Invoke((LibraryHubEntry)item), () => Look.Current.ArtistsAreRound));
        layouts.Size = cardSize;
        layouts.AddPageOption((PageMenu)ViewButton.Flyout, "Artists");
        layouts.Changed += (_, _) => ScrollerChanged?.Invoke(this, EventArgs.Empty);
        ApplyAllCards();
        UseLayout(HubViews.LayoutOf("Artists"));
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new PageMenu();

        var art = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_ArtistArt"), showArt, value => HubViews.Set("Artists.Art", showArt = value), ApplyAllCards, () => showTitle);
        var title = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => HubViews.Set("Artists.Title", showTitle = value), ApplyAllCards, () => showArt);
        var logo = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_ArtistLogo"), showLogo, value => HubViews.Set("Artists.Logo", showLogo = value), ReloadForLogos);
        flyout.Items.Add(art);
        flyout.Items.Add(title);
        flyout.Items.Add(logo);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var tracks = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_NumberOfTracks"), showTrackCount, value => HubViews.Set("Artists.TrackCount", showTrackCount = value), ApplyAllCards);
        flyout.Items.Add(tracks);
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { HubViews.Set("Artists.Size", layouts.Size = cardSize = value); ApplyAllCards(); });

        return flyout;
    }

    // The logos are only fetched while they are shown.
    private void ReloadForLogos()
    {
        ApplyAllCards();
        if (showLogo) ReloadArtistArt();
    }

    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubViews.KeepLayout(CardStyleSwitch, "Artists") is { } layout) UseLayout(layout);
    }

    private void UseLayout(CardLayout layout)
    {
        if (layout != CardLayout.CoverFlow)
            ZoomedInList.ItemTemplate = (DataTemplate)Application.Current.Resources[layout == CardLayout.Horizontal ? "SharedHorizontalArtistCardTemplate" : "SharedArtistCardTemplate"];
        layouts.Use(layout);
    }

    private void ApplyAllCards()
    {
        foreach (var entry in hub.Entries) ApplyCardState(entry);
    }

    private void ApplyCardState(LibraryHubEntry entry)
    {
        entry.Card.SetSize(cardSize);
        // The logo takes the place of the name text when it's on and the artist has one.
        var logoShown = showLogo && entry.Card.Logo is not null;
        entry.Card.ArtVisibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.ArtContainerVisibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.LogoVisibility = logoShown ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TitleVisibility = showTitle && !logoShown ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TrackCountVisibility = showTrackCount ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.PlaceholderVisibility = showArt && entry.Card.Cover is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEntriesRefreshed(object? sender, System.EventArgs e)
    {
        CancelLoads();
        foreach (var entry in hub.Entries) Attach(entry);
        ApplyAllCards();
    }

    private void Attach(LibraryHubEntry entry) =>
        LibraryHubController.AttachCommands(entry, e => ArtistOpened?.Invoke(this, e), e => ArtistOpened?.Invoke(this, e));

    // Artist images come from Apple Music (iTunes Search) only when the Internet artist art setting is on.
    private void OnArtistContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        Attach(entry);
        ApplyCardState(entry);
        // Art already loaded for this entry survives a template swap, so only fetch what's still missing.
        if (entry.Card.ArtLoaded) return;
        loadCts ??= new CancellationTokenSource();
        _ = LoadIfItStaysAsync(sender, args.ItemContainer, entry, loadCts.Token);
    }

    private async Task LoadIfItStaysAsync(ListViewBase list, DependencyObject container, LibraryHubEntry entry, CancellationToken ct)
    {
        if (await LibraryHubController.StaysAsync(list, container, entry)) await LoadArtistArtAsync(entry, ct);
    }

    private void OnInternetArtistArtChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!settings.InternetArtistArt)
            {
                foreach (var entry in hub.Entries)
                {
                    entry.Card.Picture = null;
                    entry.Card.Cover = null;
                    entry.Card.Logo = null;
                    entry.Card.ArtLoaded = false;
                    ApplyCardState(entry);
                }
                layouts.RefreshPictures();
                return;
            }

            foreach (var entry in hub.Entries) ApplyCardState(entry);
            ReloadArtistArt();
        });
    }

    // Starts a fresh load for every card. Each load is cancelled by CancelLoads, so the discarded task cannot fault.
    private void ReloadArtistArt()
    {
        CancelLoads();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        _ = Task.WhenAll(hub.Entries.ToList().Select(entry => LoadArtistArtAsync(entry, token)));
    }

    // Not disposed here: in-flight loads still hold the token and registering on a disposed source throws.
    private void CancelLoads()
    {
        loadCts?.Cancel();
        loadCts = null;
    }

    // Each await is raced against the token so a cancelled load stops without writing to its card.
    private async Task LoadArtistArtAsync(LibraryHubEntry entry, CancellationToken ct)
    {
        try
        {
            var photoTask = ArtistCardArtwork.LoadAsync(entry.Title, ApplePicture.Photo, settings);
            var logoTask = showLogo ? ArtistCardArtwork.LoadAsync(entry.Title, ApplePicture.Logo, settings) : Task.FromResult<Uri?>(null);
            var photo = await photoTask.WaitAsync(ct);
            var logo = await logoTask.WaitAsync(ct);
            if (!settings.InternetArtistArt || ct.IsCancellationRequested) return;

            entry.Card.ArtLoaded = true;
            if (photo is not null) LibraryHubController.ApplyCover(entry.Card, photo);
            if (logo is not null)
            {
                var tinted = await ArtistLogoTint.ForThemeAsync(logo, IsLightTheme()).WaitAsync(ct);
                if (ct.IsCancellationRequested) return;
                entry.Card.Logo = LibraryHubController.ToBitmap(tinted);
            }
            ApplyCardState(entry);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer load or the page unloaded.
        }
        catch (Exception ex)
        {
            AppLog.Append("hub.log", ex.ToString());
        }
    }

    // Logos are tinted per theme, so they are reloaded when the theme changes.
    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (settings.InternetArtistArt && showLogo) ReloadArtistArt();
    }

    private bool IsLightTheme() => ActualTheme == ElementTheme.Light;

    private void OnShuffleClick(object sender, RoutedEventArgs e) => hub.ShuffleAll();

    private void OnPlayAllClick(object sender, RoutedEventArgs e) => hub.PlayAll();

    private void OnAddFolderClick(object sender, RoutedEventArgs e) => viewModel.AddFolderCommand.Execute(null);

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry) ArtistOpened?.Invoke(this, entry);
    }

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        hub.ShowContextMenu(e, ZoomedInList, LibraryHubKind.Artists, null, artist => ArtistInfoRequested?.Invoke(this, artist.Title));
    }

}
