using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Settings that go back to their defaults together. What belongs to the listener rather than to how the app is set up,
/// such as library folders, hidden songs, history and accounts, is in none of them.
/// </summary>
internal sealed record SettingsArea(HashSet<string> Keys, bool HasLyrics, bool HasSound)
{
    internal static SettingsArea Of(SettingsGroup group) => Of(SettingsAreaDto.Of(CoreCall.NameOf(group), null))!;

    internal static SettingsArea Of(SettingsPage page) => Of(SettingsAreaDto.Of(null, CoreCall.NameOf(page)))!;

    internal static SettingsArea Everything => Of(SettingsAreaDto.Of(null, null))!;

    /// <summary>Whether a page has settings of its own.</summary>
    internal static bool IsOn(SettingsPage page) => SettingsAreaDto.Of(null, CoreCall.NameOf(page)) is not null;

    private static SettingsArea? Of(SettingsAreaDto? area) => area is null ? null : new([.. area.Keys], area.HasLyrics, area.HasSound);
}

/// <summary>Asks before settings are put back.</summary>
internal static class ResetPrompt
{
    /// <summary>
    /// Makes a button in a dialog's heading ask, then reset. Another dialog cannot open over the first, so it asks right there.
    /// </summary>
    internal static void Attach(Button button, string title, Func<Task> reset)
    {
        var name = Strings.Get("Settings_Reset_Tip");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);

        var confirm = new Button
        {
            Content = Strings.Get("Settings_ResetConfirm.PrimaryButtonText"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        var cancel = new Button { Content = Strings.Get("Settings_ResetConfirm.CloseButtonText"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0), ColumnDefinitions = { new(), new() } };
        Grid.SetColumn(cancel, 1);
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel
            {
                Width = 280,
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = Strings.Format("Settings_Reset_AskGroup", title), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Strings.Get("Settings_Reset_WarnGroup"), TextWrapping = TextWrapping.Wrap },
                    buttons,
                },
            },
        };
        flyout.Opened += (_, _) => cancel.Focus(FocusState.Programmatic);
        cancel.Click += (_, _) => flyout.Hide();
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            _ = ErrorDialog.Guard(null, reset);
        };
        button.Flyout = flyout;
    }

    internal static async Task<bool> AskAsync(XamlRoot root, string title, string warning)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("Settings_ResetConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_ResetConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Close,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = root,
        };
        return await dialog.ShowInAppThemeAsync() == ContentDialogResult.Primary;
    }
}
