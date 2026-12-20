using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

// View-facing wrapper that exposes display text for the card template.
public sealed record PlaylistCard(PlaylistSummary Summary)
{
    public SavedPlaylist Playlist => Summary.Playlist;

    public string Name => Summary.Name;

    public string TrackCountText => Summary.TrackCount == 1
        ? Strings.Get("Playlists_TrackCount_One.Text")
        : Strings.Format("Playlists_TrackCount_Many.Text", Summary.TrackCount);

    public string RuntimeText => LibraryHubRules.RuntimeLabel(Summary.Duration);
}

public sealed partial class HubPlaylistsPage : UserControl, IHubEmptyAware
{
    private readonly IContentHubHost viewModel;
    private bool sortDescending;
    private bool isEmpty = true;
    private RadioMenuFlyoutItem? ascendingSortItem;
    private RadioMenuFlyoutItem? descendingSortItem;

    public bool IsLibraryEmpty => isEmpty;
    public event EventHandler? EmptyStateChanged;

    public HubPlaylistsPage(IContentHubHost viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        SortButton.Flyout = BuildSortMenu();
        SortByText.Text = Strings.Get("Hub_Sort_Ascending");
        viewModel.SavedPlaylistsChanged += () => DispatcherQueue.TryEnqueue(() => viewModel.Run(RefreshAsync));
        Loaded += (_, _) => viewModel.Run(RefreshAsync);
    }

    // Raised when a playlist row is opened, so the window can show its details.
    public event EventHandler<SavedPlaylist>? PlaylistOpened;

    private async Task RefreshAsync()
    {
        var summaries = await viewModel.LoadPlaylistSummariesAsync();
        var sorted = sortDescending
            ? summaries.OrderByDescending(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            : summaries.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase);
        var cards = sorted.Select(s => new PlaylistCard(s)).ToList();
        PlaylistGrid.ItemsSource = cards;
        var empty = cards.Count == 0;
        CommandBar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PlaylistGrid.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyView.IsOpen = empty;
        if (isEmpty != empty)
        {
            isEmpty = empty;
            EmptyStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnNewPlaylistClick(object sender, RoutedEventArgs e) => viewModel.Run(async () =>
    {
        var name = await PlaylistNameDialog.ShowAsync(XamlRoot, Strings.Get("Playlists_NewTitle.Text"), Strings.Get("Playlists_NewCreate.Text"));
        if (name is not null) await viewModel.CreatePlaylistAsync(name, []);
    });

    // The segmented control raises SelectionChanged while it loads, so ignore calls before the grid exists.
    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlaylistGrid is null) return;
        PlaylistGrid.ItemTemplate = (DataTemplate)Application.Current.Resources[CardStyleSwitch.SelectedIndex == 1 ? "SharedHorizontalPlaylistCardTemplate" : "SharedPlaylistCardTemplate"];
    }

    private MenuFlyout BuildSortMenu()
    {
        var flyout = new MenuFlyout();
        ascendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Ascending"), GroupName = "PlaylistSortDirection", IsChecked = !sortDescending };
        ascendingSortItem.Click += (_, _) => SetSortDescending(false);
        descendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Descending"), GroupName = "PlaylistSortDirection", IsChecked = sortDescending };
        descendingSortItem.Click += (_, _) => SetSortDescending(true);
        flyout.Items.Add(ascendingSortItem);
        flyout.Items.Add(descendingSortItem);
        flyout.Opening += (_, _) => SyncSortMenu();
        return flyout;
    }

    private void SyncSortMenu()
    {
        if (ascendingSortItem is not null) ascendingSortItem.IsChecked = !sortDescending;
        if (descendingSortItem is not null) descendingSortItem.IsChecked = sortDescending;
    }

    private void SetSortDescending(bool value)
    {
        sortDescending = value;
        SyncSortMenu();
        SortByText.Text = Strings.Get(value ? "Hub_Sort_Descending" : "Hub_Sort_Ascending");
        viewModel.Run(RefreshAsync);
    }

    private void OnImportClick(object sender, RoutedEventArgs e) => viewModel.Run(async () =>
    {
        var path = await viewModel.PickPlaylistToImportAsync();
        if (path is not null) await viewModel.ImportPlaylistAsync(path);
    });

    private void OnExportQueueClick(object sender, RoutedEventArgs e) => viewModel.Run(async () =>
    {
        var path = await viewModel.PickPlaylistSaveLocationAsync(Strings.Get("Playlists_QueueFileName.Text"));
        if (path is not null) await viewModel.ExportQueueAsync(path);
    });

    private void OnPlaylistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistCard card) PlaylistOpened?.Invoke(this, card.Playlist);
    }

    // Remove only forgets the reference. The playlist file stays on disk.
    private void OnPlaylistRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (FindPlaylist(e.OriginalSource) is not { } playlist) return;

        var flyout = new MenuFlyout();
        flyout.Items.Add(Item(Strings.Get("Menu_Play.Text"), Icons.Play, () => viewModel.Run(() => PlayAsync(playlist))));
        flyout.Items.Add(Item(Strings.Get("Menu_Queue.Text"), Icons.Queue, () => viewModel.Run(() => QueueAsync(playlist))));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item(Strings.Get("Menu_RenamePlaylist.Text"), Icons.Rename, () => viewModel.Run(() => RenameAsync(playlist))));
        flyout.Items.Add(Item(Strings.Get("Menu_ExportPlaylist.Text"), Icons.Export, () => viewModel.Run(() => ExportAsync(playlist))));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item(Strings.Get("Menu_RemovePlaylist.Text"), Icons.Delete, () => viewModel.RemoveSavedPlaylist(playlist)));
        flyout.ShowAt(PlaylistGrid, new FlyoutShowOptions { Position = e.GetPosition(PlaylistGrid) });
    }

    private async Task RenameAsync(SavedPlaylist playlist)
    {
        var name = await PlaylistNameDialog.ShowAsync(XamlRoot, Strings.Get("Playlists_RenameTitle.Text"), Strings.Get("Playlists_RenameConfirm.Text"), playlist.Name);
        if (name is not null && name != playlist.Name) viewModel.RenameSavedPlaylist(playlist, name);
    }

    private async Task ExportAsync(SavedPlaylist playlist)
    {
        var path = await viewModel.PickPlaylistSaveLocationAsync(playlist.Name);
        if (path is not null) await viewModel.ExportPlaylistAsync(playlist, path);
    }

    private async Task PlayAsync(SavedPlaylist playlist)
    {
        var paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        if (paths.Count > 0) await viewModel.OpenAsync(paths, scanFolder: false);
    }

    private async Task QueueAsync(SavedPlaylist playlist)
    {
        var paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        if (paths.Count > 0) viewModel.EnqueuePaths(paths, playNext: false);
    }

    private static SavedPlaylist? FindPlaylist(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: PlaylistCard card }) return card.Playlist;
        }
        return null;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);
}
