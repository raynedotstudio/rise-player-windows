using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Graphics;

namespace Rise.App;

// The window as a compact overlay: small, always on top, with only the player in it.
public sealed partial class ShellWindow
{
    private static double OverlayWidth => PlayerSettingsStore.Instance.Choice(SettingKey.PopOutSize) switch { "Small" => 300, "Large" => 460, _ => 360 };
    // How much smaller or bigger than that the user can make it by its edges.
    private const double SmallestOverlay = 0.85;
    private const double BiggestOverlay = 1.25;
    private const double TallestCompactPanel = 480;
    private const double TallestOverlayPart = 0.6;
    // The room between it and the edges of the screen when it opens in a corner.
    private const double CornerGap = 16;

    private double overlayAspect;
    private bool overlayAfterOpening;
    // Where the full window goes back to.
    private RectInt32 fullPlace;
    private bool wasMaximised;
    // Kept here because Windows calls it for as long as the overlay is open.
    private readonly SubclassProc limitOverlaySize;

    private void OnCompactOverlayRequested(object? sender, EventArgs args)
    {
        if (ViewModel.IsCompactOverlay || !contentHubOpen && !inShellSettingsOpen || nowPlayingOpen && nowPlayingStoryboard is null)
        {
            SetCompactOverlay(!ViewModel.IsCompactOverlay);
            return;
        }
        // The player opens first, and the window shrinks once it is there.
        overlayAfterOpening = !overlayAfterOpening;
        if (overlayAfterOpening) ShowNowPlaying();
    }

    // This is the ordinary window kept small and on top. The compact overlay that Windows has cannot be resized by its
    // edges.
    private void SetCompactOverlay(bool isCompact)
    {
        if (isCompact == ViewModel.IsCompactOverlay || isCompact && !ViewModel.HasMedia) return;
        if (isCompact)
        {
            SetFullScreen(false);
            if (AppWindow.Presenter is not OverlappedPresenter window) return;
            wasMaximised = window.State == OverlappedPresenterState.Maximized;
            if (window.State != OverlappedPresenterState.Restored) window.Restore();
            fullPlace = Place;
            KeepHubSize();
            PlayerTitleBar.Window = null!;
            ViewModel.IsCompactOverlay = true;
            SetOverlayWindow(window, true);
            SetWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), limitOverlaySize, 1, 0);
            HideCompactOverlayTitleBar();
            overlayAspect = 0;
            playerPage.EnterCompactOverlay(ShowDragArea, OnCompactPanelToggled);
            FitCompactOverlay();
        }
        else
        {
            var window = (OverlappedPresenter)AppWindow.Presenter;
            // Minimised, it has no place of its own.
            if (window.State != OverlappedPresenterState.Restored) window.Restore();
            KeepOverlayPlace();
            ViewModel.IsCompactOverlay = false;
            playerPage.LeaveCompactOverlay();
            SetOverlayWindow(window, false);
            RemoveWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), limitOverlaySize, 1);
            // The window sets its own again once this one is gone.
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id).ClearRegionRects(NonClientRegionKind.Caption);
            WindowLayout.SizeChanged += OnFullSizeBack;
            AppWindow.MoveAndResize(fullPlace);
            if (wasMaximised) window.Maximize();
            PlayerTitleBar.Window = this;
            PlayerTitleBarHost.Visibility = Visibility.Visible;
            PlayerTitleBarHost.IsHitTestVisible = true;
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            titleHidden = false;
        }
        SetNoticeAtBottom(noticeAtBottom);
        ShowPage();
    }

    // The hub lies hidden behind the player. If it shrank with the window its NavigationView would fold up, and doing
    // that while it is covered can end the app inside WinUI. It is also spared the work.
    private void KeepHubSize()
    {
        WindowLayout.SizeChanged -= OnFullSizeBack;
        ContentHubHost.HorizontalAlignment = HorizontalAlignment.Left;
        ContentHubHost.VerticalAlignment = VerticalAlignment.Top;
        ContentHubHost.Width = WindowLayout.ActualWidth;
        ContentHubHost.Height = WindowLayout.ActualHeight;
    }

    private void OnFullSizeBack(object sender, SizeChangedEventArgs args)
    {
        WindowLayout.SizeChanged -= OnFullSizeBack;
        ContentHubHost.Width = ContentHubHost.Height = double.NaN;
        ContentHubHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        ContentHubHost.VerticalAlignment = VerticalAlignment.Stretch;
    }

    private static void SetOverlayWindow(OverlappedPresenter window, bool isOverlay)
    {
        window.IsAlwaysOnTop = PlayerSettingsStore.Instance.IsOn(isOverlay ? SettingKey.PopOutOnTop : SettingKey.WindowOnTop);
        window.IsMaximizable = window.IsMinimizable = !isOverlay;
    }

    private RectInt32 Place => new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);

    private void KeepOverlayPlace()
    {
        if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        var store = PlayerSettingsStore.Instance;
        store.Put(SettingKey.PopOutX, AppWindow.Position.X);
        store.Put(SettingKey.PopOutY, AppWindow.Position.Y);
        store.Put(SettingKey.PopOutWidth, AppWindow.ClientSize.Width);
    }

    // A setting was changed while it is open.
    private void ChangeCompactOverlay(string key)
    {
        if (key == SettingKey.PopOutOnTop) KeepOnTop();
        else if (key == SettingKey.PopOutKeepControls) ViewModel.NotifyControlsVisibilityChanged();
        else if (overlayAspect != 0) OpenCompactOverlayAt(UsualOverlayWidth, AppWindow.Position, WorkArea);
    }

    private void OpenCompactOverlayAt(double width, PointInt32 last, RectInt32 work)
    {
        SizeCompactOverlay(width, last, work);
        var place = PlayerSettingsStore.Instance.Choice(SettingKey.PopOutPlace);
        if (place == "Last") return;
        var gap = (int)Math.Round(CornerGap * WindowScale);
        AppWindow.Move(new PointInt32(
            place.EndsWith("Left", StringComparison.Ordinal) ? work.X + gap : work.X + work.Width - AppWindow.Size.Width - gap,
            place.StartsWith("Top", StringComparison.Ordinal) ? work.Y + gap : Math.Max(work.Y, work.Y + work.Height - AppWindow.Size.Height - gap)));
    }

    private void LeaveCompactOverlay() => SetCompactOverlay(false);

    private void MakeRoomForCompactPanel(double height)
    {
        var margin = new Thickness(0, 0, WindowBackground.Margin.Right, height);
        WindowBackground.Margin = margin;
        NowPlayingBackdrop.Margin = margin;
    }

    // Takes the shape of the video, or of a cover. The width stays as the user made it, within what the shape allows.
    private void FitCompactOverlay()
    {
        if (!ViewModel.IsCompactOverlay || ViewModel.Properties is not { } playing) return;
        var aspect = playing.IsVideo ? ViewModel.VideoAspect : 1;
        // Not known yet; it is asked again once it is.
        if (aspect <= 0) aspect = 16 / 9.0;
        if (Math.Abs(aspect - overlayAspect) < 0.01) return;
        var isOpening = overlayAspect == 0;
        overlayAspect = aspect;
        playerPage.CompactShape = aspect;

        if (!isOpening)
        {
            SizeCompactOverlay(AppWindow.ClientSize.Width, AppWindow.Position, WorkArea);
            return;
        }
        var store = PlayerSettingsStore.Instance;
        var lastWidth = store.Number(SettingKey.PopOutWidth);
        if (lastWidth == 0 || store.Choice(SettingKey.PopOutPlace) != "Last")
        {
            OpenCompactOverlayAt(lastWidth == 0 ? UsualOverlayWidth : lastWidth, AppWindow.Position, WorkArea);
            return;
        }
        // It may have been on another screen, or on one that is gone.
        var last = new PointInt32(store.Number(SettingKey.PopOutX), store.Number(SettingKey.PopOutY));
        var middle = new PointInt32(last.X + (lastWidth / 2), last.Y + (lastWidth / 2));
        OpenCompactOverlayAt(lastWidth, last, DisplayArea.GetFromPoint(middle, DisplayAreaFallback.Nearest).WorkArea);
    }

    // The queue or lyrics opened or closed: the window grows or shrinks by them, and the player stays as it is.
    private void OnCompactPanelToggled()
    {
        // Still opening, which sizes the window for them as well.
        if (overlayAspect == 0) return;
        var work = WorkArea;
        var bottom = AppWindow.Position.Y + AppWindow.Size.Height;
        var atBottom = bottom >= work.Y + work.Height - (CornerGap * 2 * WindowScale);
        SizeCompactOverlay(AppWindow.ClientSize.Width, AppWindow.Position, work);
        // At the bottom of the screen it grows upwards, and comes back down again.
        if (atBottom) AppWindow.Move(new PointInt32(AppWindow.Position.X, Math.Max(work.Y, Math.Min(bottom, work.Y + work.Height) - AppWindow.Size.Height)));
    }

    private double WindowScale => WindowLayout.XamlRoot?.RasterizationScale ?? 1;

    private RectInt32 WorkArea => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    // The window has invisible borders around what it shows.
    private SizeInt32 BorderSize => new(AppWindow.Size.Width - AppWindow.ClientSize.Width, AppWindow.Size.Height - AppWindow.ClientSize.Height);

    // A tall video as wide as a wide one would fill the screen.
    private double UsualOverlayWidth => Math.Min(OverlayWidth * WindowScale * Math.Sqrt(Math.Min(1, playerPage.CompactShape)),
        WorkArea.Height * TallestOverlayPart * playerPage.CompactShape / BiggestOverlay);

    private double LimitWidth(double width) => Math.Clamp(width, UsualOverlayWidth * SmallestOverlay, UsualOverlayWidth * BiggestOverlay);

    private void SizeCompactOverlay(double width, PointInt32 at, RectInt32 work)
    {
        var aspect = playerPage.CompactShape;
        width = LimitWidth(width);
        var height = (width / aspect) + (playerPage.CompactPanelHeight * WindowScale);
        var border = BorderSize;
        var size = new SizeInt32((int)Math.Round(width) + border.Width, Math.Min(work.Height, (int)Math.Round(height) + border.Height));
        AppWindow.MoveAndResize(new RectInt32(
            Math.Clamp(at.X, work.X, Math.Max(work.X, work.X + work.Width - size.Width)),
            Math.Clamp(at.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - size.Height)), size.Width, size.Height));
    }

    // Windows asks how small and how big it may be, and then about each size as the user drags an edge.
    private nint LimitOverlaySize(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        var result = DefSubclassProc(window, message, wParam, lParam);
        // Its shape is not known yet.
        if (overlayAspect == 0) return result;
        if (message == GetMinMaxInfo)
        {
            var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var border = BorderSize;
            var (smallest, biggest) = (LimitWidth(0), LimitWidth(double.MaxValue));
            var hasPanel = playerPage.CompactPanelHeight > 0;
            limits.SmallestWidth = (int)smallest + border.Width;
            limits.LargestWidth = (int)Math.Ceiling(biggest) + border.Width;
            limits.SmallestHeight = (int)((smallest / playerPage.CompactShape) + (hasPanel ? Player.PlayerPage.SmallestCompactPanel * WindowScale : 0)) + border.Height;
            limits.LargestHeight = (int)Math.Ceiling((biggest / playerPage.CompactShape) + (hasPanel ? TallestCompactPanel * WindowScale : 0)) + border.Height;
            Marshal.StructureToPtr(limits, lParam, false);
        }
        else if (message == Sizing)
        {
            Marshal.StructureToPtr(KeepOverlayShape((DraggedEdge)wParam, Marshal.PtrToStructure<Edges>(lParam)), lParam, false);
            return 1;
        }
        return result;
    }

    // The player always has the shape of what it shows, so a cover is never cut off. The edge across from the dragged one
    // stays where it is.
    private Edges KeepOverlayShape(DraggedEdge edge, Edges area)
    {
        var aspect = playerPage.CompactShape;
        var border = BorderSize;
        double width = area.Right - area.Left - border.Width, height = area.Bottom - area.Top - border.Height;
        var isSide = edge is DraggedEdge.Left or DraggedEdge.Right;
        var isTopOrBottom = edge is DraggedEdge.Top or DraggedEdge.Bottom;
        var panel = playerPage.CompactPanelHeight * WindowScale;
        if (panel == 0 && !isSide) width = isTopOrBottom ? height * aspect : Math.Max(width, height * aspect);
        width = LimitWidth(width);
        if (panel > 0)
        {
            var smallest = Player.PlayerPage.SmallestCompactPanel * WindowScale;
            var room = WorkArea.Height - border.Height - (width / aspect);
            panel = Math.Clamp(isSide ? panel : height - (width / aspect), smallest, Math.Max(smallest, Math.Min(room, TallestCompactPanel * WindowScale)));
        }
        var across = (int)Math.Round(width) + border.Width;
        var down = (int)Math.Round((width / aspect) + panel) + border.Height;
        if (edge is DraggedEdge.Left or DraggedEdge.TopLeft or DraggedEdge.BottomLeft) area.Left = area.Right - across;
        else area.Right = area.Left + across;
        if (edge is DraggedEdge.Top or DraggedEdge.TopLeft or DraggedEdge.TopRight) area.Top = area.Bottom - down;
        else area.Bottom = area.Top + down;
        return area;
    }

    // The top of the window is what it is dragged by, so the buttons there have to ask for their own clicks.
    // The title bars of the full window set the same areas as they are laid out, so this comes after them.
    private void ShowDragArea() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (!ViewModel.IsCompactOverlay) return;
        var button = Player.CompactOverlayView.TopButtonSize;
        var width = AppWindow.ClientSize.Width;
        var height = (int)Math.Ceiling(button.Height * WindowScale);
        var left = (int)Math.Ceiling(button.Width * WindowScale);
        var right = left * Player.CompactOverlayView.RightButtonCount;
        var areas = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        areas.SetRegionRects(NonClientRegionKind.Caption, [new RectInt32(0, 0, width, height)]);
        areas.SetRegionRects(NonClientRegionKind.Passthrough, [new RectInt32(0, 0, left, height), new RectInt32(width - right, 0, right, height)]);
    });

    // Without a title bar there is no close button either. The return button is the way out.
    private void HideCompactOverlayTitleBar()
    {
        PlayerTitleBarHost.Visibility = Visibility.Collapsed;
        if (AppWindow.TitleBar.PreferredHeightOption != TitleBarHeightOption.Collapsed) AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
    }

    private const uint GetMinMaxInfo = 0x0024;
    private const uint Sizing = 0x0214;

    private enum DraggedEdge { Left = 1, Right, Top, TopLeft, TopRight, Bottom, BottomLeft, BottomRight }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public int Reserved1, Reserved2, MaximisedWidth, MaximisedHeight, MaximisedX, MaximisedY;
        public int SmallestWidth, SmallestHeight, LargestWidth, LargestHeight;
    }

    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
