using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>What the user asked for in <see cref="NewPlaylistDialog"/>. The description and cover are optional.</summary>
public sealed record NewPlaylist(string Name, string? Description = null, string? CoverPath = null);

/// <summary>Asks for a new playlist's name, picture and description.</summary>
internal static class NewPlaylistDialog
{
    private const double CoverSize = 148;
    private const int MaxDescription = 600;

    /// <summary>Asks, then creates the playlist with <paramref name="paths"/> in it. Does nothing when cancelled.</summary>
    internal static async Task CreateAsync(XamlRoot xamlRoot, IContentHubHost host, IReadOnlyList<string> paths, string? initialName = null)
    {
        if (await ShowAsync(xamlRoot, host, Strings.Get("Playlists_NewTitle.Text"), Strings.Get("Playlists_NewCreate.Text"), initialName) is { } playlist)
            await host.CreatePlaylistAsync(playlist, paths);
    }

    internal static async Task<NewPlaylist?> ShowAsync(XamlRoot xamlRoot, IContentHubHost host, string title, string primaryText, string? initialName = null)
    {
        string? coverPath = null;
        var name = new TextBox
        {
            Header = Strings.Get("Playlists_NewNameHeader.Text"),
            PlaceholderText = Strings.Get("Playlists_NewName.PlaceholderText"),
            Text = initialName ?? string.Empty
        };
        var description = new TextBox
        {
            Header = Strings.Get("Playlists_NewDescriptionHeader.Text"),
            PlaceholderText = Strings.Get("PlaylistDescription_Placeholder.Text"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 104,
            MaxLength = MaxDescription
        };

        var picture = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        var hint = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        hint.Children.Add(new FontIcon { Glyph = Icons.Cover, FontSize = 32 });
        hint.Children.Add(new TextBlock { Text = Strings.Get("Playlists_NewChooseCover.Text"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var cover = new Button
        {
            Width = CoverSize,
            Height = CoverSize,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new Grid { Children = { hint, picture } }
        };
        AutomationProperties.SetName(cover, Strings.Get("Playlists_NewChooseCover.Text"));
        var removeCover = new HyperlinkButton { Content = Strings.Get("Menu_RemoveCover.Text"), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };

        void ShowCover(string? path)
        {
            coverPath = path;
            picture.Source = path is null ? null : new BitmapImage(new Uri(path)) { DecodePixelWidth = (int)CoverSize * 2 };
            picture.Visibility = (path is not null).ToVisibility();
            hint.Visibility = (path is null).ToVisibility();
            removeCover.Visibility = picture.Visibility;
        }
        cover.Click += (_, _) => host.Run(async () =>
        {
            if (await host.PickPlaylistCoverAsync() is { } picked) ShowCover(picked);
        });
        removeCover.Click += (_, _) => ShowCover(null);

        var pictureColumn = new StackPanel { Spacing = 4, Children = { cover, removeCover } };
        var textColumn = new StackPanel { Spacing = 12, Children = { name, description } };
        Grid.SetColumn(textColumn, 1);
        var content = new Grid
        {
            ColumnSpacing = 16,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { pictureColumn, textColumn }
        };

        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryText,
            CloseButtonText = Strings.Get("Playlists_NewCancel.Text"),
            DefaultButton = ContentDialogButton.Primary,
            Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = xamlRoot
        };
        void AllowOnlyNamed() => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        name.TextChanged += (_, _) => AllowOnlyNamed();
        AllowOnlyNamed();
        // The picture comes first on the page, but the name is what has to be typed.
        dialog.Opened += (_, _) =>
        {
            name.Focus(FocusState.Programmatic);
            name.SelectAll();
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var text = description.Text.Trim();
        return new NewPlaylist(name.Text.Trim(), text.Length == 0 ? null : text, coverPath);
    }
}
