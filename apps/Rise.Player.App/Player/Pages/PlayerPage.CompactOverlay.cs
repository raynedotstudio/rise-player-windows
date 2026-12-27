using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

// The player while its window is a compact overlay.
public sealed partial class PlayerPage
{
    // Subtitles have their full size in a player this high, and shrink with it below that.
    private const double FullSubtitleHeight = 540;
    private const double SmallestSubtitles = 0.4;

    private CompactOverlayView? compactOverlay;
    private Action? compactOverlayResized;
    private Action? compactPanelToggled;
    private QueueView? compactQueue;
    private HubPlayerAction? compactPanel;
    private double compactPanelHeight = 320;
    private double compactShape = 1;

    /// <summary>The least room the queue or lyrics can have under the player.</summary>
    internal const double SmallestCompactPanel = 160;

    /// <summary>The width of the player in a compact overlay for each unit of its height, without the panel under it.</summary>
    internal double CompactShape
    {
        get => compactShape;
        set
        {
            compactShape = value;
            ArrangeCompactPanel();
        }
    }

    /// <summary>Raised with the height that the panel fills with its own background, or 0. The window's background has to end there.</summary>
    internal event Action<double>? CompactPanelArranged;

    /// <summary>The height of the queue or lyrics under the player, or 0 with neither open.</summary>
    internal double CompactPanelHeight => compactPanel is null ? 0 : compactPanelHeight;

    private double SubtitleScale => compactOverlay is null ? 1
        : Math.Clamp(WindowLayout.ActualHeight / FullSubtitleHeight, SmallestSubtitles, 1);

    /// <summary>Swaps the page's controls for the few of a compact overlay.</summary>
    /// <param name="resized">Called when the overlay has a new size.</param>
    /// <param name="panelToggled">Called when the queue or lyrics have opened or closed, for the window to make room.</param>
    internal void EnterCompactOverlay(Action resized, Action panelToggled)
    {
        if (compactOverlay is not null) return;
        compactOverlayResized = resized;
        compactPanelToggled = panelToggled;
        HideMenus();
        Transport.HideFlyouts();
        HideSeekToolTip();
        sidebar.SetActive(false);
        ControlsSurface.Visibility = VideoHoverOverlay.Visibility = Visibility.Collapsed;
        controlsHiding = false;
        if (CompactTrackCard is not null) CompactTrackCard.Visibility = Visibility.Collapsed;
        compactOverlay = new CompactOverlayView(ViewModel, ShowCompactMenu);
        compactOverlay.RightTapped += OnVideoRightTapped;
        CompactOverlayHost.Children.Add(compactOverlay);
        WindowLayout.SizeChanged += OnCompactOverlaySizeChanged;
        SizeChanged += OnCompactWindowSizeChanged;
        ShowCompactPanel();
        ShowCompactSizes();
        RecordInteraction();
        UpdateControls();
    }

    internal void LeaveCompactOverlay()
    {
        if (compactOverlay is null) return;
        WindowLayout.SizeChanged -= OnCompactOverlaySizeChanged;
        SizeChanged -= OnCompactWindowSizeChanged;
        CompactOverlayHost.Children.Clear();
        compactOverlay.Close();
        compactOverlay = null;
        compactOverlayResized = compactPanelToggled = null;
        // The sidebar takes the lyrics back, so they are let go of first.
        CompactPanelContent.Children.Clear();
        compactPanel = null;
        ArrangeCompactPanel();
        sidebar.SetActive(isOnScreen);
        ShowCompactSizes();
        RecordInteraction();
        UpdateControls();
        RefreshChromeSoon();
    }

    private void ShowCompactMenu() => menus.Context.ShowAt(compactOverlay!.MenuAnchor, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
    {
        Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
    });

    private void OnCompactOverlaySizeChanged(object sender, SizeChangedEventArgs args) => ShowCompactSizes();

    private void OnCompactWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // The player keeps its shape, and the panel gets the rest.
        if (compactPanel is not null) compactPanelHeight = Math.Max(SmallestCompactPanel, args.NewSize.Height - (args.NewSize.Width / compactShape));
        ArrangeCompactPanel();
        compactOverlayResized?.Invoke();
    }

    private void ArrangeCompactPanel()
    {
        var isOpen = compactPanel is not null;
        CompactPanelHost.Visibility = isOpen.ToVisibility();
        var height = isOpen ? Math.Max(SmallestCompactPanel, ActualHeight - (ActualWidth / compactShape)) : 0;
        CompactPanelHost.Height = height;
        WindowLayout.Margin = new Thickness(0, 0, 0, height);
        CompactPanelArranged?.Invoke(height);
    }

    // The queue and lyrics are open or closed for the whole app, so what was open in the full window is open here too.
    private void ShowCompactPanel()
    {
        if (compactOverlay is null) return;
        HubPlayerAction? wanted = ViewModel.ShowQueue ? HubPlayerAction.Queue
            : ViewModel.ShowLyrics && ViewModel.CanShowSidebar ? HubPlayerAction.Lyrics
            : null;
        UIElement? content = wanted switch
        {
            HubPlayerAction.Queue => compactQueue ??= new QueueView(ViewModel, () => menus.QueueNavigation, isUnderPlayer: true),
            HubPlayerAction.Lyrics => ViewModel.SidebarElement,
            _ => null,
        };
        var wasOpen = compactPanel is not null;
        if (compactPanel == wanted && (content is null ? CompactPanelContent.Children.Count == 0 : CompactPanelContent.Children.Contains(content))) return;
        compactPanel = wanted;
        CompactPanelContent.Children.Clear();
        if (content is not null)
        {
            CompactPanelContent.Children.Add(content);
            // It may have last been measured somewhere it could not be seen.
            content.InvalidateMeasure();
            if (wanted == HubPlayerAction.Queue) compactQueue?.ShowFromTop();
        }
        if (wasOpen == wanted is not null) return;
        // The window's new size arranges the rest. Until then the panel would squeeze the player.
        compactPanelToggled?.Invoke();
        ArrangeCompactPanel();
    }

    private void ShowCompactSizes()
    {
        ApplySubtitleOverlayStyle(ViewModel.CurrentSubtitleStyle);
        var isCompact = compactOverlay is not null;
        SkipIntroButton.Padding = isCompact ? new Thickness(12, 6, 12, 6) : new Thickness(20, 12, 20, 12);
        SkipIntroButton.FontSize = isCompact ? 12 : 16;
    }

    // The other panels have no room here, so their shortcuts wait for the full window.
    private bool HasRoomFor(Rise.Library.Native.Shortcut shortcut) => compactOverlay is null || shortcut.Group != "view"
        || shortcut.Id is "compactOverlay" or "queue" or "lyrics" or "fullScreen" or "openFiles" or "openFolder";

    /// <summary>The page's own cover, which the compact overlay covers with one of its own.</summary>
    public static Visibility FullArtwork(Visibility artwork, bool isCompactOverlay) =>
        isCompactOverlay ? Visibility.Collapsed : artwork;
}
