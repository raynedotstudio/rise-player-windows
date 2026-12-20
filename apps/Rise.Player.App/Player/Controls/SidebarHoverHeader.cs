using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Services;
using Windows.Foundation;

namespace Rise.App.Player.Controls;

/// <summary>
/// Adds a hover-revealed header bar with a title and animated close button to a player sidebar panel,
/// matching the lyrics extension's slide-in/out header behaviour.
/// </summary>
internal static class SidebarHoverHeader
{
    private const double HeaderHeight = 40;

    internal static void Attach(Grid panel, UIElement content, string title, Action closePanel)
    {
        var headerTransform = new TranslateTransform { Y = -HeaderHeight };
        var contentTransform = new TranslateTransform();
        content.RenderTransform = contentTransform;

        var header = new Grid
        {
            Height = HeaderHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            RenderTransform = headerTransform,
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var closeButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE8BB", FontSize = 15 },
            Width = 32,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (Application.Current.Resources.TryGetValue("PlayerControlButtonStyle", out var styleObj) && styleObj is Style buttonStyle)
            closeButton.Style = buttonStyle;
        ToolTipService.SetToolTip(closeButton, Strings.Get("Common_Close"));
        closeButton.Click += (_, _) => closePanel();
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(closeButton);

        Canvas.SetZIndex(header, 1);
        panel.Background ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        panel.Children.Add(header);
        panel.SizeChanged += (_, e) => panel.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

        var isPointerOver = false;
        Storyboard? activeStoryboard = null;

        void SetHovered(bool hovered)
        {
            if (isPointerOver == hovered) return;
            isPointerOver = hovered;

            var fromHeaderY = headerTransform.Y;
            var fromHeaderOpacity = header.Opacity;
            var fromContentY = contentTransform.Y;

            activeStoryboard?.Stop();

            var toHeaderY = hovered ? 0.0 : -HeaderHeight;
            var toHeaderOpacity = hovered ? 1.0 : 0.0;
            var toContentY = hovered ? HeaderHeight : 0.0;

            if (hovered) header.Visibility = Visibility.Visible;

            headerTransform.Y = toHeaderY;
            header.Opacity = toHeaderOpacity;
            contentTransform.Y = toContentY;

            var duration = new Duration(TimeSpan.FromMilliseconds(220));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var sb = new Storyboard();
            AddTransition(sb, headerTransform, nameof(TranslateTransform.Y), fromHeaderY, toHeaderY, duration, ease);
            AddTransition(sb, header, nameof(UIElement.Opacity), fromHeaderOpacity, toHeaderOpacity, duration, ease);
            AddTransition(sb, contentTransform, nameof(TranslateTransform.Y), fromContentY, toContentY, duration, ease);
            sb.Completed += (_, _) =>
            {
                if (activeStoryboard != sb) return;
                activeStoryboard = null;
                if (!isPointerOver) header.Visibility = Visibility.Collapsed;
            };
            activeStoryboard = sb;
            sb.Begin();
        }

        panel.PointerEntered += (_, _) => SetHovered(true);
        panel.PointerMoved += (_, _) => SetHovered(true);
        panel.PointerPressed += (_, _) => SetHovered(true);
        panel.PointerExited += (_, _) => SetHovered(false);
    }

    private static void AddTransition(Storyboard storyboard, DependencyObject target, string property, double from, double to, Duration duration, EasingFunctionBase ease)
    {
        if (Math.Abs(from - to) < 0.001) return;
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EnableDependentAnimation = true,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        storyboard.Children.Add(anim);
    }
}
