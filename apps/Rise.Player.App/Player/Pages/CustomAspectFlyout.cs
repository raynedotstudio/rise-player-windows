using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Windows.System;

namespace Rise.App.Player;

// Small flyout where the user types a custom aspect ratio (for example 16:9) and presses Enter to apply it.
internal static class CustomAspectFlyout
{
    internal static void Show(PlayerViewModel model, FrameworkElement anchor)
    {
        var box = new TextBox
        {
            PlaceholderText = "16:9",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Width = 300,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = Strings.Get("Menu_Aspect_Custom_Title.Text"), FontSize = 14 },
                    box
                }
            }
        };

        box.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter) return;
            var value = box.Text.Trim();
            if (value.Length == 0) return;
            var action = new AdvancedPlaybackAction("Video adjustments", "Action_Aspect_Custom", "\uE799",
                PlaybackAction.AspectCommand(value), PlaybackRequirement.Video, value);
            model.RunAdvancedActionCommand.Execute(action);
            flyout.Hide();
        };

        FlyoutPlacement.ShowAtBottomRight(flyout, anchor);
        box.Focus(FocusState.Programmatic);
    }
}
