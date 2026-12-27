using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Services;

internal static class DialogTheme
{
    private const string Acrylic = "AcrylicBackgroundFillColorDefaultBrush";

    /// <summary>Called before a dialog shows, for a window that is too small for one to make room.</summary>
    internal static event Action? Showing;

    /// <summary>
    /// Shows a dialog in the theme of the window it opens in. Left to itself, a dialog has the theme of Windows, which the
    /// app's need not be.
    /// </summary>
    internal static async Task<ContentDialogResult> ShowInAppThemeAsync(this ContentDialog dialog)
    {
        Showing?.Invoke();
        if (dialog.XamlRoot?.Content is FrameworkElement window)
        {
            var theme = window.ActualTheme;
            // A brush looked up in code is that of the Windows theme. One set in XAML follows the dialog.
            if (Application.Current.Resources.TryGetValue(Acrylic, out var ofWindows) && ReferenceEquals(dialog.Background, ofWindows))
                dialog.Background = LibraryHubController.ThemeBrush(theme, Acrylic);
            dialog.RequestedTheme = theme;
        }
        return await dialog.ShowAsync();
    }
}
