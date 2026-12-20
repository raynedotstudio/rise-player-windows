using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

// Playlist page reached from the Playlists hub. Mirrors the album page: a hero with art and actions, then the tracks.
public sealed partial class HubPlaylistDetailsPage : UserControl
{
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private SavedPlaylist playlist;
    private IReadOnlyList<string> paths = [];
    private LibraryHubEntry[] tracks = [];
    private CancellationTokenSource? loadCts;

    internal HubPlaylistDetailsPage(IContentHubHost viewModel, IPlayerSettings settings, SavedPlaylist playlist)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        this.playlist = playlist;
        TitleText.Text = playlist.Name;
        ApplyDefaultTextColor();
        PlayButton.Click += OnPlayClick;
        PlayButton.Flyout = BuildPlayMenu();
        ShuffleButton.Click += OnShuffleClick;
        AddToButton.Flyout = BuildAddToMenu();
        ShareButton.Flyout = BuildShareMenu();
        OptionsButton.Flyout = BuildOptionsMenu();
        TrackList.ItemClick += OnTrackClick;
        TrackList.RightTapped += OnTrackRightTapped;
        Loaded += (_, _) => viewModel.Run(LoadAsync);
        Unloaded += (_, _) => CancelLoads();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var contentWidth = Math.Max(0, e.NewSize.Width - 112);
        var art = ResponsiveLayout.DetailArtworkSize(contentWidth);
        if (Math.Abs(PlaylistArtFrame.Width - art) > 0.5)
        {
            PlaylistArtFrame.Width = art;
            PlaylistArtFrame.Height = art;
        }
    }

    private async Task LoadAsync()
    {
        paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        tracks = LibraryHubEntries.FromPaths(paths, viewModel.LibraryIndexer.Items).ToArray();
        TrackList.ItemsSource = tracks;
        EmptyView.IsOpen = tracks.Length == 0;
        var itemText = Strings.Format(tracks.Length == 1 ? "PlaylistDetails_ItemCount_One.Text" : "PlaylistDetails_ItemCount_Many.Text", tracks.Length.ToString(CultureInfo.CurrentCulture));
        StatsText.Text = $"{itemText} \u2022 {LibraryHubRules.RuntimeLabel(TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks)))}";
        DescriptionText.Text = playlist.Description ?? string.Empty;
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(playlist.Description) ? Visibility.Collapsed : Visibility.Visible;
        PlaylistCover.Playlist = playlist;
        PlaylistCover.Refresh();
    }

    private void CancelLoads()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    private void OnPlayClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (paths.Count > 0) viewModel.Run(() => viewModel.OpenAsync(paths, scanFolder: false));
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (paths.Count > 0) viewModel.Run(() => viewModel.OpenShuffledAsync(paths));
    }

    private MenuFlyout BuildPlayMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(paths, playNext: true)));
        return flyout;
    }

    // Play next first, then the shared Add to submenu, the same as the album page.
    private MenuFlyout BuildAddToMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryContextMenu.PlayNextItem(() => viewModel.EnqueuePaths(paths, playNext: true)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        LibraryContextMenu.AddToItems(flyout.Items, playlist.Name, paths, viewModel);
        return flyout;
    }

    private MenuFlyout BuildShareMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(MenuItem(Strings.Get("Menu_SharePlaylistInfo.Text"), null, () => viewModel.Run(ShareInfoAsync)));
        flyout.Items.Add(MenuItem(Strings.Get("Menu_SharePlaylistFile.Text"), null, () => viewModel.Run(SharePlaylistFileAsync)));
        if (paths.Count > 0)
            flyout.Items.Add(MenuItem(Strings.Get("Menu_ShareAllFiles.Text"), null, () => viewModel.Run(() => viewModel.ShareFilesAsync(paths, playlist.Name))));
        return flyout;
    }

    private async Task ShareInfoAsync()
    {
        var text = Strings.Format("Share_PlaylistInfo.Text", playlist.Name, tracks.Length.ToString(CultureInfo.CurrentCulture));
        if (!string.IsNullOrWhiteSpace(playlist.Description)) text += Environment.NewLine + playlist.Description;
        await viewModel.ShareTextAsync(text, playlist.Name);
    }

    private Task SharePlaylistFileAsync() =>
        System.IO.File.Exists(playlist.FilePath)
            ? viewModel.ShareFilesAsync(new[] { playlist.FilePath }, playlist.Name)
            : Task.CompletedTask;

    private MenuFlyout BuildOptionsMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(MenuItem(Strings.Get("Menu_ChangeCover.Text"), Icons.Cover, () => viewModel.Run(ChangeCoverAsync)));
        var removeCover = MenuItem(Strings.Get("Menu_RemoveCover.Text"), Icons.Delete, () => viewModel.Run(() => ApplyCoverAsync(null)));
        removeCover.IsEnabled = !string.IsNullOrWhiteSpace(playlist.CoverPath);
        flyout.Items.Add(removeCover);
        flyout.Items.Add(MenuItem(Strings.Get("Menu_EditDescription.Text"), Icons.Info, () => viewModel.Run(EditDescriptionAsync)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem(Strings.Get("Menu_ExportPlaylist.Text"), Icons.Export, () => viewModel.Run(ExportAsync)));
        flyout.Items.Add(MenuItem(Strings.Get("Menu_RenamePlaylist.Text"), Icons.Rename, () => viewModel.Run(RenameAsync)));
        return flyout;
    }

    private async Task ChangeCoverAsync()
    {
        var picked = await viewModel.PickPlaylistCoverAsync();
        if (picked is null) return;
        await ApplyCoverAsync(picked);
    }

    private async Task ApplyCoverAsync(string? sourcePath)
    {
        var updated = await viewModel.SetPlaylistCoverAsync(playlist, sourcePath);
        if (updated is null) return;
        playlist = updated;
        PlaylistCover.Playlist = playlist;
        PlaylistCover.Refresh();
    }

    private async Task ExportAsync()
    {
        var path = await viewModel.PickPlaylistSaveLocationAsync(playlist.Name);
        if (path is not null) await viewModel.ExportPlaylistAsync(playlist, path);
    }

    private async Task EditDescriptionAsync()
    {
        var description = await PlaylistDescriptionDialog.ShowAsync(XamlRoot, playlist.Description);
        if (description is null) return;
        var updated = await viewModel.SetPlaylistDescriptionAsync(playlist, description);
        if (updated is null) return;
        playlist = updated;
        DescriptionText.Text = playlist.Description ?? string.Empty;
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(playlist.Description) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task RenameAsync()
    {
        var name = await PlaylistNameDialog.ShowAsync(XamlRoot, Strings.Get("Playlists_RenameTitle.Text"), Strings.Get("Playlists_RenameConfirm.Text"), playlist.Name);
        if (name is null || name == playlist.Name) return;
        viewModel.RenameSavedPlaylist(playlist, name);
        playlist = playlist with { Name = name };
        TitleText.Text = name;
    }

    private static MenuFlyoutItem MenuItem(string text, string? glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);

    private void OnTrackClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LibraryHubEntry song) return;
        var trackPaths = tracks.Select(t => t.Paths[0]).ToArray();
        var index = Array.IndexOf(trackPaths, song.Paths[0]);
        viewModel.Run(() => viewModel.SetQueuePathsAsync(trackPaths, Math.Max(index, 0)));
    }

    private void OnTrackRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (LibraryContextMenu.FindEntry(e.OriginalSource) is not { } entry) return;
        var index = Array.IndexOf(tracks, entry);
        if (index < 0) return;
        LibraryContextMenu.Show(e.OriginalSource, TrackList, e.GetPosition(TrackList), LibraryHubKind.Songs, viewModel, showAlbum: null, showArtist: null, removeFromRecent: null,
            LibraryContextMenu.PlaylistItem(Strings.Get("Menu_MovePlaylistItemUp.Text"), Icons.MoveUp, index > 0, () => Edit(() => viewModel.MovePlaylistEntryAsync(playlist, index, -1))),
            LibraryContextMenu.PlaylistItem(Strings.Get("Menu_MovePlaylistItemDown.Text"), Icons.MoveDown, index < tracks.Length - 1, () => Edit(() => viewModel.MovePlaylistEntryAsync(playlist, index, 1))),
            LibraryContextMenu.PlaylistItem(Strings.Get("Menu_RemoveFromPlaylist.Text"), Icons.Delete, enabled: true, () => Edit(() => viewModel.RemovePlaylistEntryAsync(playlist, index))));
    }

    // Applies a playlist edit, then reloads so the list and counts match the file on disk.
    private void Edit(Func<Task> edit) => viewModel.Run(async () =>
    {
        await edit();
        await LoadAsync();
    });

    // With no cover of its own, text follows the app theme so it stays readable in light and dark mode.
    private void ApplyDefaultTextColor()
    {
        if (Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var resource) && resource is SolidColorBrush brush)
            TextBrush.Color = brush.Color;
        else
            TextBrush.Color = ActualTheme == ElementTheme.Light ? Windows.UI.Color.FromArgb(255, 0x1A, 0x1A, 0x1A) : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    }
}
