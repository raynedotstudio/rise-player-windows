using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Services;

// Shows a user-facing error for a failed action from a page that has no view model.
internal static class ErrorDialog
{
    // Falls back to the main window's root when the caller's element is detached, so a failure is never dropped silently.
    internal static async Task ShowAsync(XamlRoot? xamlRoot, Exception ex)
    {
        Debug.WriteLine(ex);
        var root = xamlRoot ?? App.MainXamlRoot;
        if (root is null) return;

        var dialog = new ContentDialog
        {
            Title = Strings.Get("Ui_Error_Title.Text"),
            Content = Strings.Get("Ui_Error_Message.Text"),
            CloseButtonText = Strings.Get("Common_Close"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root
        };
        await dialog.ShowInAppThemeAsync();
    }

    // Runs a fire-and-forget page action, surfacing any failure instead of throwing into the UI.
    internal static async Task Guard(XamlRoot? xamlRoot, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await ShowAsync(xamlRoot, ex); }
    }
}
