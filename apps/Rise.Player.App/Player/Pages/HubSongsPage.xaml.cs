using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rise.Library;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class HubSongsPage : UserControl, IHubEmptyAware, IHubPage
{
    private readonly LibraryHubController hub;
    private readonly IContentHubHost viewModel;

    public bool IsLibraryEmpty => hub.IsEmpty;
    public event EventHandler? EmptyStateChanged { add => hub.EmptyStateChanged += value; remove => hub.EmptyStateChanged -= value; }

    void IHubPage.Close() => hub.Close();

    public HubSongsPage(IContentHubHost viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        hub = new LibraryHubController(
            viewModel,
            LibraryHubKind.Songs,
            LibrarySortField.Title,
            this,
            Zoom,
            ZoomedInList,
            ZoomedOutList,
            CommandBar,
            IndexingRing,
            SortByText,
            emptyView: EmptyView);
        hub.AttachFilter(FilterButton, FilterText, (Grid)Content);
        SortButton.Flyout = hub.BuildSortMenu(
            (Strings.Get("Hub_Sort_Title"), LibrarySortField.Title),
            (Strings.Get("Hub_Sort_Album"), LibrarySortField.Album),
            (Strings.Get("Hub_Sort_MainArtist"), LibrarySortField.Artist),
            (Strings.Get("Hub_Sort_Genre"), LibrarySortField.Genre),
            (Strings.Get("Hub_Sort_ReleaseYear"), LibrarySortField.Year),
            (Strings.Get("Hub_Sort_DateAdded"), LibrarySortField.Created));
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e) => hub.ShuffleAll();

    private void OnPlayAllClick(object sender, RoutedEventArgs e) => hub.PlayAll();

    private void OnAddFolderClick(object sender, RoutedEventArgs e) => viewModel.AddFolderCommand.Execute(null);

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry && SongClicks.Plays(entry)) hub.PlayEntry(entry);
    }

    // Raised by the song menu's Show album and Show artist items, with the song the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        hub.ShowContextMenu(e, ZoomedInList, LibraryHubKind.Songs,
            song => ShowAlbumRequested?.Invoke(this, song),
            song => ShowArtistRequested?.Invoke(this, song));
    }
}
