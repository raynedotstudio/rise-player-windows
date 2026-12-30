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
    private Controls.ScrollEdge? compactQueueEdge;
    private Controls.ScrollEdge? compactLyricsEdge;
    private HubPlayerAction? compactPanel;
    // What was open last, for when the window is dragged open.
    private HubPlayerAction? lastCompactPanel;
    private double compactPanelHeight = 320;
    // The panel is never laid out lower than this. A window that is still growing shows the top of it.
    private double compactPanelLeast = SmallestCompactPanel;
    private double compactShape = 1;
    private const double CompactPanelSlide = 56;
    private const int CompactPanelSlideMilliseconds = 380;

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

    private bool holdsPanels;

    /// <summary>Whether the queue, the lyrics or another panel is open, in either window.</summary>
    internal bool HasOpenPanel => compactOverlay is null ? sidebar.IsOpen : compactPanel is not null;

    /// <summary>
    /// Keeps the panels away while the window turns into the small player or back. They open again by themselves once
    /// this ends, beside the player or under it.
    /// </summary>
    internal void HoldPanels(bool hold)
    {
        holdsPanels = hold;
        sidebar.IsHeld = hold;
        ShowCompactPanel();
    }

    /// <summary>Raised with the height that the panel fills with its own background, or 0. The window's background has to end there.</summary>
    internal event Action<double>? CompactPanelArranged;

    /// <summary>The height the queue or lyrics have under the player once nothing moves, or 0 with neither open.</summary>
    internal double CompactPanelHeight => compactPanel is null ? 0 : compactPanelHeight;

    private double SubtitleScale => compactOverlay is null ? 1
        : Math.Clamp(WindowLayout.ActualHeight / FullSubtitleHeight, SmallestSubtitles, 1);

    /// <summary>Where the cover is in the full window, or null without one. Beside the visualiser, it is the one in the small card.</summary>
    internal Windows.Foundation.Rect? CoverPlace
    {
        get
        {
            if (ViewModel.AlbumArtVisibility != Visibility.Visible) return null;
            var (cover, holder) = ViewModel.IsVisualising ? (CompactArtwork, (UIElement)CompactTrackCard) : (MusicArtwork, MusicNowPlaying);
            if (cover is null || holder.Visibility != Visibility.Visible || cover.ActualWidth == 0) return null;
            return cover.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, cover.ActualWidth, cover.ActualHeight));
        }
    }

    /// <summary>Counts the pictures of the video that were shown.</summary>
    internal long ShownVideoFrames => VideoView.ShownFrames;

    /// <summary>Whether the overlay's own cover is there.</summary>
    internal bool IsCompactCoverLoaded => compactOverlay?.IsCoverLoaded != false;

    /// <summary>Swaps the page's controls for the few of a compact overlay.</summary>
    /// <param name="resized">Called when the overlay has a new size.</param>
    /// <param name="panelToggled">Called when the queue or lyrics have opened or closed, for the window to make room.</param>
    internal void EnterCompactOverlay(Action resized, Action panelToggled)
    {
        if (compactOverlay is not null) return;
        FinishModeChange();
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
        ClearCompactPanel();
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
        Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
    });

    private void OnCompactOverlaySizeChanged(object sender, SizeChangedEventArgs args) => ShowCompactSizes();

    private void OnCompactWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        ArrangeCompactPanel();
        compactOverlayResized?.Invoke();
    }

    private void ArrangeCompactPanel()
    {
        // The player keeps its shape, and the panel gets the rest. One that is closing stays until the window is done.
        var isThere = CompactPanelContent.Children.Count > 0;
        var height = isThere ? Math.Max(0, ActualHeight - (ActualWidth / compactShape)) : 0;
        CompactPanelHost.Visibility = isThere.ToVisibility();
        CompactPanelHost.Height = height;
        CompactPanelContent.Height = Math.Max(height, compactPanelLeast);
        WindowLayout.Margin = new Thickness(0, 0, 0, height);
        CompactPanelArranged?.Invoke(height);
    }

    /// <summary>Called when the window has the size it was going to.</summary>
    internal void SettleCompactPanel()
    {
        if (compactOverlay is null) return;
        compactPanelLeast = SmallestCompactPanel;
        if (compactPanel is null) ClearCompactPanel();
        ArrangeCompactPanel();
    }

    /// <summary>Takes the height that the user dragged the panel to.</summary>
    internal void KeepCompactPanelHeight(double height) => compactPanelHeight = Math.Max(SmallestCompactPanel, height);

    /// <summary>Opens what was open last, or the lyrics if there are any, as the user drags the window open.</summary>
    internal void DragCompactPanelOpen()
    {
        if (lastCompactPanel != HubPlayerAction.Queue && ViewModel.CanShowSidebar) ViewModel.ToggleSidebarCommand.Execute(null);
        else ViewModel.ToggleQueueCommand.Execute(null);
        compactPanelLeast = SmallestCompactPanel;
        ArrangeCompactPanel();
    }

    internal void CloseCompactPanel()
    {
        if (compactPanel == HubPlayerAction.Queue) ViewModel.ToggleQueueCommand.Execute(null);
        else if (compactPanel == HubPlayerAction.Lyrics) ViewModel.ToggleSidebarCommand.Execute(null);
    }

    // The queue and lyrics are open or closed for the whole app, so what was open in the full window is open here too.
    private void ShowCompactPanel()
    {
        if (compactOverlay is null) return;
        HubPlayerAction? wanted = holdsPanels ? null
            : ViewModel.ShowQueue ? HubPlayerAction.Queue
            : ViewModel.ShowLyrics && ViewModel.CanShowSidebar ? HubPlayerAction.Lyrics
            : null;
        UIElement? content = wanted switch
        {
            HubPlayerAction.Queue => compactQueue ??= new QueueView(ViewModel, () => menus.QueueNavigation, isUnderPlayer: true),
            HubPlayerAction.Lyrics => ViewModel.SidebarElement,
            _ => null,
        };
        var wasOpen = compactPanel is not null;
        if (compactPanel == wanted && (content is null || CompactPanelContent.Children.Contains(content))) return;
        compactPanel = wanted;
        if (content is not null)
        {
            lastCompactPanel = wanted;
            ClearCompactPanel();
            // Lines of the lyrics fade out above the current one, which takes some room.
            CompactPanelContent.Padding = new Thickness(0, wanted == HubPlayerAction.Lyrics ? 16 : 0, 0, 0);
            if (wanted == HubPlayerAction.Lyrics) Controls.LyricsPlace.Keep(content);
            CompactPanelContent.Children.Add(content);
            if (wanted == HubPlayerAction.Lyrics) (compactLyricsEdge ??= new(CompactPanelScrolledAway, Controls.ScrollEdgePlace.Open)).Follow(content);
            else (compactQueueEdge ??= new(CompactPanelScrolledAway, Controls.ScrollEdgePlace.Panel)).Follow(content);
            // It may have last been measured somewhere it could not be seen.
            content.InvalidateMeasure();
            if (wanted == HubPlayerAction.Queue) compactQueue?.ShowFromTop();
        }
        if (wasOpen == wanted is not null) return;
        // The window's new size arranges the rest.
        compactPanelLeast = compactPanelHeight;
        ArrangeCompactPanel();
        if (wanted is not null) SlideCompactPanelIn();
        compactPanelToggled?.Invoke();
    }

    // It comes out from under the player as the window makes room for it.
    private void SlideCompactPanelIn()
    {
        if (!Helpers.Motion.IsOn) return;
        CompactPanelContent.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform { Y = -CompactPanelSlide };
        HoverAnimation.AnimateY(CompactPanelContent, 0, CompactPanelSlideMilliseconds);
    }

    private void ClearCompactPanel()
    {
        compactQueueEdge?.Follow(null);
        compactLyricsEdge?.Follow(null);
        CompactPanelContent.Children.Clear();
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
