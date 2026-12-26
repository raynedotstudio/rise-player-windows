using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Asks for a playlist description. Blank clears the description.
internal static class PlaylistDescriptionDialog
{
    public static async Task<string?> ShowAsync(XamlRoot xamlRoot, string? initialDescription)
    {
        var box = new TextBox
        {
            PlaceholderText = Strings.Get("PlaylistDescription_Placeholder.Text"),
            Text = initialDescription ?? string.Empty,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 120,
            MaxLength = 600,
        };
        var dialog = new ContentDialog
        {
            Title = Strings.Get("Playlists_DescriptionTitle.Text"),
            Content = box,
            PrimaryButtonText = Strings.Get("Playlists_DescriptionSave.Text"),
            CloseButtonText = Strings.Get("Playlists_NewCancel.Text"),
            DefaultButton = ContentDialogButton.Primary,
            Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = xamlRoot
        };

        if (await dialog.ShowInAppThemeAsync() != ContentDialogResult.Primary) return null;
        return box.Text.Trim();
    }
}
