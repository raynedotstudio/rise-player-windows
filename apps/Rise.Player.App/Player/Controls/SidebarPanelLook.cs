using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// The look the player's sidebar panels share with the lyrics extension: buttons in a floating box at the top right
/// that shows while the panel is pointed at or reached by keyboard.
/// </summary>
internal static class SidebarPanelLook
{
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(180);

    /// <summary>Fills an empty panel with a heading, the content below it and a floating close button.</summary>
    internal static void Fill(Grid panel, FrameworkElement content, string title, Action close)
    {
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var heading = new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 12),
        };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        Grid.SetRow(content, 1);

        var closeButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE8BB", FontSize = 13 },
            Style = (Style)Application.Current.Resources["SidebarToolButtonStyle"],
        };
        var closeText = Strings.Get("Common_Close");
        ToolTipService.SetToolTip(closeButton, closeText);
        AutomationProperties.SetName(closeButton, closeText);
        closeButton.Click += (_, _) => close();
        var tools = new Border { Child = closeButton, Style = (Style)Application.Current.Resources["SidebarToolsStyle"] };

        panel.Children.Add(heading);
        panel.Children.Add(content);
        panel.Children.Add(tools);
        Apply(panel, tools);
    }

    /// <summary>Makes a panel's buttons come and go. The panel's content never moves.</summary>
    internal static void Apply(Grid panel, Border tools)
    {
        // Without a background the pointer only counts as over the panel where there is something to hit.
        panel.Background ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        FloatTools(panel, tools);
    }

    private static void FloatTools(Grid panel, Border tools)
    {
        var isPointerOver = false;
        tools.Opacity = 0;
        tools.IsHitTestVisible = false;
        tools.OpacityTransition = new ScalarTransition { Duration = FadeTime };

        void Update()
        {
            var isShown = isPointerOver || HasKeyboardFocus(tools);
            tools.Opacity = isShown ? 1 : 0;
            tools.IsHitTestVisible = isShown;
        }

        void SetPointerOver(bool isOver)
        {
            if (isPointerOver == isOver) return;
            isPointerOver = isOver;
            Update();
        }

        panel.PointerEntered += (_, _) => SetPointerOver(true);
        panel.PointerMoved += (_, _) => SetPointerOver(true);
        panel.PointerExited += (_, e) =>
        {
            // A finger always leaves when it lifts, which would take the buttons away before they could be tapped.
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) SetPointerOver(false);
        };
        tools.GotFocus += (_, _) => Update();
        tools.LostFocus += (_, _) => Update();
    }

    private static bool HasKeyboardFocus(Border tools)
    {
        if (tools.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not Control { FocusState: FocusState.Keyboard } focused) return false;
        for (DependencyObject? element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element == tools) return true;
        return false;
    }
}
