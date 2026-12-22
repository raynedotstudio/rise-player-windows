using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Opens and closes the docked sidebar. Its column takes or gives back its room in a single layout, and the sidebar and
// the content beside it then glide into place, so nothing is laid out again on every frame.
internal sealed class SidebarColumnController
{
    private const double DefaultWidth = 360;

    private readonly ColumnDefinition column;
    private readonly FrameworkElement host;
    private readonly TranslateTransform transform;
    private readonly FrameworkElement splitter;
    private readonly FrameworkElement windowLayout;
    private readonly FrameworkElement widthFallback;
    private readonly Func<double, IEnumerable<SettleAnimation.Track>> contentMoves;
    private double width;
    private bool isOpen;
    private bool isSettingColumn;
    private Storyboard? chromeStoryboard;

    /// <param name="contentMoves">Told how much width the content has just lost, and answers with what should move.</param>
    public SidebarColumnController(
        ColumnDefinition column,
        FrameworkElement host,
        TranslateTransform transform,
        FrameworkElement splitter,
        FrameworkElement windowLayout,
        FrameworkElement widthFallback,
        Func<double, IEnumerable<SettleAnimation.Track>> contentMoves)
    {
        this.column = column;
        this.host = host;
        this.transform = transform;
        this.splitter = splitter;
        this.windowLayout = windowLayout;
        this.widthFallback = widthFallback;
        this.contentMoves = contentMoves;
        // The sidebar lies over its column, not in it, so that it can keep its width while it slides away. When the
        // splitter resizes the column the sidebar has to follow.
        column.RegisterPropertyChangedCallback(ColumnDefinition.WidthProperty, (_, _) =>
        {
            if (isOpen && !isSettingColumn && column.Width.IsAbsolute) host.Width = column.Width.Value;
        });
    }

    internal SettleAnimation Motion { get; } = new();

    // The room the sidebar takes from the content once it has settled.
    internal double ReservedWidth => isOpen && column.Width.IsAbsolute ? column.Width.Value : 0;

    // The window bounds the sidebar so the content always keeps a usable width.
    public double Clamp(double requested)
    {
        var windowWidth = windowLayout.ActualWidth > 0 ? windowLayout.ActualWidth : widthFallback.ActualWidth;
        return ResponsiveLayout.ClampSidebarWidth(requested, windowWidth);
    }

    public void RememberWidth()
    {
        if (!isOpen || column.ActualWidth <= 0 || !column.Width.IsAbsolute) return;
        width = Clamp(column.Width.Value);
        PlayerSettingsStore.Instance.SaveSidebarWidth(width);
    }

    public void Open()
    {
        if (isOpen) return;
        // The content hub's sidebar shares the saved width and may have changed it.
        var target = Clamp(PlayerSettingsStore.Instance.LoadSidebarWidth(DefaultWidth));
        width = target;
        // Still sliding out: come back from there. Otherwise start just outside the window.
        var from = host.Visibility == Visibility.Visible ? Motion.Current(transform, nameof(TranslateTransform.X), target) : target;
        var opacity = host.Visibility == Visibility.Visible ? Motion.Current(host, nameof(UIElement.Opacity), 0) : 0;
        host.Width = target;
        host.Visibility = Visibility.Visible;
        host.IsHitTestVisible = true;
        Settle(open: true, target, from, 0, opacity, 1);
    }

    public void Close()
    {
        if (!isOpen) return;
        RememberWidth();
        var from = Motion.Current(transform, nameof(TranslateTransform.X), 0);
        var opacity = Motion.Current(host, nameof(UIElement.Opacity), 1);
        host.IsHitTestVisible = false;
        Settle(open: false, 0, from, host.Width, opacity, 0);
    }

    private void Settle(bool open, double columnWidth, double fromX, double toX, double fromOpacity, double toOpacity)
    {
        var lost = columnWidth - ReservedWidth;
        isOpen = open;
        splitter.Visibility = open.ToVisibility();
        isSettingColumn = true;
        column.Width = new GridLength(columnWidth);
        isSettingColumn = false;
        transform.X = toX;
        host.Opacity = toOpacity;
        var tracks = new List<SettleAnimation.Track>
        {
            new(transform, nameof(TranslateTransform.X), fromX, toX),
            new(host, nameof(UIElement.Opacity), fromOpacity, toOpacity),
        };
        tracks.AddRange(contentMoves(lost));
        Motion.Start(tracks, animate: host.IsLoaded, () =>
        {
            if (isOpen) return;
            host.Visibility = Visibility.Collapsed;
            Finished?.Invoke();
        });
    }

    // Raised when the sidebar has slid out, so the page can collapse the panels it no longer shows.
    public event Action? Finished;

    // The title bar hides on idle, so the docked panel only follows its top offset.
    public void UpdateChrome(Thickness target)
    {
        if (host.Visibility != Visibility.Visible) return;
        if (host.Margin == target) return;

        chromeStoryboard?.Stop();
        var storyboard = new Storyboard();

        // The top offset is animated through the transform so the row layout does not reflow each frame.
        var fromOffset = host.Margin.Top - target.Top;
        host.Margin = target;
        transform.Y = fromOffset;
        var offset = new DoubleAnimation
        {
            From = fromOffset, To = 0, Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(offset, transform);
        Storyboard.SetTargetProperty(offset, "Y");
        storyboard.Children.Add(offset);

        chromeStoryboard = storyboard;
        storyboard.Begin();
    }
}
