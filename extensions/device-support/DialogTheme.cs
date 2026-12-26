using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.DeviceSupport;

internal static class DialogTheme
{
    // A dialog made in code takes the Windows theme, which can differ from the theme chosen in the app.
    // The window's content has the app's theme, so the dialog copies it from there.
    public static async Task<ContentDialogResult> ShowInAppThemeAsync(this ContentDialog dialog)
    {
        if (dialog.XamlRoot?.Content is FrameworkElement root)
        {
            dialog.RequestedTheme = root.ActualTheme;
        }

        return await dialog.ShowAsync();
    }
}
