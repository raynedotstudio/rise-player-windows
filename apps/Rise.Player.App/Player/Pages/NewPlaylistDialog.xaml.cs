using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>Asks for a new playlist's name, picture and description.</summary>
public sealed partial class NewPlaylistDialog : ContentDialog
{
    private readonly IContentHubHost host;
    private string? coverPath;

    private NewPlaylistDialog(IContentHubHost host, string title, string primaryText, string? initialName)
    {
        this.host = host;
        InitializeComponent();
        TitleText.Text = title;
        AutomationProperties.SetName(this, title);
        PrimaryButtonText = primaryText;
        CloseButtonText = Strings.Get("Playlists_NewCancel.Text");
        HintIcon.Glyph = Icons.Cover;
        HintText.Text = Strings.Get("Playlists_NewChooseCover.Text");
        AutomationProperties.SetName(CoverButton, HintText.Text);
        AutomationProperties.SetName(NameBox, NameBox.PlaceholderText);
        DescriptionBox.PlaceholderText = Strings.Get("Playlists_NewDescriptionHeader.Text");
        AutomationProperties.SetName(DescriptionBox, DescriptionBox.PlaceholderText);
        NameBox.Text = initialName ?? string.Empty;
        AllowOnlyNamed();
        // The picture comes first, but the name is what has to be typed.
        Opened += (_, _) =>
        {
            NameBox.Focus(FocusState.Programmatic);
            NameBox.SelectAll();
        };
    }

    /// <summary>Asks, then creates the playlist with the songs of <paramref name="entry"/> in it, and its name to begin with. Does nothing when cancelled.</summary>
    internal static async Task CreateAsync(XamlRoot xamlRoot, IContentHubHost host, LibraryHubEntry? entry = null)
    {
        if (await AskAsync(xamlRoot, host, Strings.Get("Playlists_NewTitle.Text"), Strings.Get("Playlists_NewCreate.Text"), entry?.Title) is not { } playlist) return;
        IReadOnlyList<PlaylistSong>? songs = entry is null ? [] : await EntrySongs.OfAsync(entry, host, all: true);
        if (songs is not null) await host.CreatePlaylistAsync(playlist, songs);
    }

    internal static async Task<NewPlaylist?> AskAsync(XamlRoot xamlRoot, IContentHubHost host, string title, string primaryText, string? initialName = null)
    {
        var dialog = new NewPlaylistDialog(host, title, primaryText, initialName) { XamlRoot = xamlRoot };
        if (await dialog.ShowInAppThemeAsync() != ContentDialogResult.Primary) return null;
        var description = dialog.DescriptionBox.Text.Trim();
        return new NewPlaylist(dialog.NameBox.Text.Trim(), description.Length == 0 ? null : description, dialog.coverPath);
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => AllowOnlyNamed();

    private void AllowOnlyNamed() => IsPrimaryButtonEnabled = NameBox.Text.Trim().Length > 0;

    private void OnCoverClick(object sender, RoutedEventArgs e)
    {
        if (coverPath is null)
        {
            PickCover();
            return;
        }
        var change = new MenuFlyoutItem { Text = Strings.Get("Menu_ChangeCover.Text"), Icon = new FontIcon { Glyph = Icons.Cover } };
        change.Click += (_, _) => PickCover();
        var remove = new MenuFlyoutItem { Text = Strings.Get("Menu_RemoveCover.Text"), Icon = new FontIcon { Glyph = Icons.Delete } };
        remove.Click += (_, _) => ShowCover(null);
        new MenuFlyout { Items = { change, remove } }.ShowAt(CoverButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Bottom });
    }

    private void PickCover() => host.Run(async () =>
    {
        if (await host.PickPlaylistCoverAsync() is { } picked) ShowCover(picked);
    });

    private void ShowCover(string? path)
    {
        coverPath = path;
        // Decoded at twice its size, for sharp screens.
        Cover.Source = path is null ? null : new BitmapImage(new Uri(path)) { DecodePixelWidth = (int)CoverButton.Width * 2 };
        Cover.Visibility = (path is not null).ToVisibility();
        CoverHint.Visibility = (path is null).ToVisibility();
        EditHint.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(CoverButton, Strings.Get(path is null ? "Playlists_NewChooseCover.Text" : "Menu_ChangeCover.Text"));
    }

    private void OnCoverPointerEntered(object sender, PointerRoutedEventArgs e) => EditHint.Visibility = (coverPath is not null).ToVisibility();

    private void OnCoverPointerExited(object sender, PointerRoutedEventArgs e) => EditHint.Visibility = Visibility.Collapsed;
}
