using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Rise.App.Player;
using Rise.App.Player.Helpers;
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

    // How far the bottom edge is dragged down before the queue or lyrics open.
    private const double DragToOpen = 8;
    // Let go of below this, a panel that was being dragged open goes away again.
    private const double LeastDraggedOpen = 40;
    private static readonly TimeSpan MoveTime = TimeSpan.FromMilliseconds(320);
    // The panels start fast, and are out of the way by then.
    private static readonly TimeSpan PutAwayTime = TimeSpan.FromMilliseconds(200);
    // How long the pictures of the window move, and how long the small one fades in once it is there. See window_morph.rs.
    private static readonly TimeSpan MorphTime = TimeSpan.FromMilliseconds(380);
    private static readonly TimeSpan MorphFade = TimeSpan.FromMilliseconds(180);
    // The window itself is back a frame or two later.
    private static readonly TimeSpan MorphEnds = TimeSpan.FromMilliseconds(30);
    // A frame that took longer slows the window down for a moment, where it would otherwise jump.
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(24);

    // How often the small window is given a moment to be drawn, at least and at most.
    private const int OverlayMorphWaits = 7;
    private const int MostMorphWaits = 35;
    // The same for the full window, which gets its whole content back.
    private const int FullMorphWaits = 5;
    // The first pictures of a video in a new size can still be the ones from before.
    private const int NewVideoFrames = 4;

    private double overlayAspect;
    // The window's place when the overlay began to open.
    private RectInt32? overlayStart;
    // The middle of the cover on the screen, which the overlay opens over.
    private PointInt32? coverMiddle;
    // The full window has its content back but is still growing.
    private bool leavingOverlay;
    // Where the window is on its way to, and what follows once it is there.
    private RectInt32? windowTarget;
    private RectInt32 windowStart;
    private long windowMoveStep;
    private TimeSpan windowMoveTime;
    private Action? windowMoved;
    // Pictures of the window are shown in its place, while it changes behind them.
    private static bool IsMorphing { get => Motion.IsUnseen; set => Motion.IsUnseen = value; }
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? morphTimer;
    private int morphWaits;
    private long morphStarted;
    private TimeSpan moveTakes = MoveTime;
    private bool isPuttingAway;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? landing;
    // The user is dragging the window or one of its edges.
    private bool dragging;
    private bool draggedEdge;
    private bool draggedOpen;
    // It came straight from the hub, and goes back there.
    private bool overlayFromHub;
    // Where the full window goes back to.
    private RectInt32 fullPlace;
    private bool wasMaximised;
    // Kept here because Windows calls it for as long as the overlay is open.
    private readonly SubclassProc limitOverlaySize;

    // Only the player itself turns into the other window. The queue, the lyrics or another panel goes away first, and
    // comes in again once that has landed.
    private async void OnCompactOverlayRequested(object? sender, EventArgs args)
    {
        if (isPuttingAway) return;
        var isCompact = !ViewModel.IsCompactOverlay;
        landing?.Stop();
        if (Motion.IsOn)
        {
            var isOpen = playerPage.HasOpenPanel || contentHub?.HasOpenPanel == true;
            isPuttingAway = true;
            moveTakes = PutAwayTime;
            HoldPanels(true);
            if (isOpen)
            {
                await System.Threading.Tasks.Task.Delay(PutAwayTime);
                FinishWindowMove();
            }
            moveTakes = MoveTime;
            isPuttingAway = false;
        }
        if (isCompact != ViewModel.IsCompactOverlay) SetCompactOverlay(isCompact, animate: true);
        // It can be that nothing plays any more.
        if (isCompact != ViewModel.IsCompactOverlay) HoldPanels(false);
    }

    private void HoldPanels(bool hold)
    {
        landing?.Stop();
        playerPage?.HoldPanels(hold);
        contentHub?.HoldPanels(hold);
    }

    // Lets the panels in once the window is where it was going.
    private void LandPanels(TimeSpan wait)
    {
        landing?.Stop();
        if (wait <= TimeSpan.Zero)
        {
            HoldPanels(false);
            return;
        }
        if (landing is null)
        {
            landing = DispatcherQueue.CreateTimer();
            landing.IsRepeating = false;
            landing.Tick += (timer, _) =>
            {
                // The window cannot make room for them while the user holds it.
                if (dragging) timer.Start();
                else HoldPanels(false);
            };
        }
        landing.Interval = wait;
        landing.Start();
    }

    // This is the ordinary window kept small and on top. The compact overlay that Windows has cannot be resized by its
    // edges.
    private void SetCompactOverlay(bool isCompact, bool animate = false)
    {
        if (isCompact == ViewModel.IsCompactOverlay)
        {
            // What follows may need the window's full size.
            if (animate) return;
            FinishWindowMove();
            EndMorph();
            if (!isPuttingAway) HoldPanels(false);
            return;
        }
        if (isCompact && !ViewModel.HasMedia) return;
        if (isCompact) SetFullScreen(false);
        EndMorph();
        if (isCompact)
        {
            if (AppWindow.Presenter is not OverlappedPresenter window) return;
            // The player can still be opening or closing.
            if (nowPlayingStoryboard is not null)
            {
                nowPlayingStoryboard.Stop();
                nowPlayingStoryboard = null;
                ResetNowPlayingVisual();
                playerPage.ResetCenterVisual();
            }
            overlayFromHub = !nowPlayingOpen && (contentHubOpen || inShellSettingsOpen);
            var hero = overlayFromHub ? HubHero : FullHero;
            coverMiddle = OnScreen(hero.X + (hero.Width / 2), hero.Y + (hero.Height / 2));
            if (animate) BeginMorph(hero);
            // The overlay is part of the player, which opens behind the picture of the window.
            if (overlayFromHub) ShowNowPlaying();
            overlayStart = Place;
            // Turned back while it was growing, it still knows its full size.
            if (!leavingOverlay)
            {
                wasMaximised = window.State == OverlappedPresenterState.Maximized;
                if (window.State != OverlappedPresenterState.Restored) window.Restore();
                fullPlace = Place;
                KeepHubSize();
            }
            leavingOverlay = false;
            PlayerTitleBar.Window = null!;
            ViewModel.IsCompactOverlay = true;
            SetOverlayWindow(window, true);
            SetWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), limitOverlaySize, 1, 0);
            HideCompactOverlayTitleBar();
            overlayAspect = 0;
            playerPage.EnterCompactOverlay(ShowDragArea, OnCompactPanelToggled);
            FitCompactOverlay();
            if (!animate) FinishWindowMove();
            GoMorph(() => OverlayHero, OverlayMorphWaits);
        }
        else
        {
            var window = (OverlappedPresenter)AppWindow.Presenter;
            // Minimised, it has no place of its own.
            if (window.State != OverlappedPresenterState.Restored) window.Restore();
            KeepOverlayPlace();
            if (animate) BeginMorph(OverlayHero);
            ViewModel.IsCompactOverlay = false;
            playerPage.LeaveCompactOverlay();
            SetOverlayWindow(window, false);
            // The window sets its own again once this one is gone.
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id).ClearRegionRects(NonClientRegionKind.Caption);
            leavingOverlay = true;
            MoveWindow(fullPlace, OnFullWindowBack);
            // Windows has its own animation for a window that is maximised.
            if (!animate || wasMaximised) FinishWindowMove();
            if (wasMaximised) window.Maximize();
            PlayerTitleBar.Window = this;
            PlayerTitleBarHost.Visibility = Visibility.Visible;
            PlayerTitleBarHost.IsHitTestVisible = true;
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            titleHidden = false;
            if (overlayFromHub)
            {
                overlayFromHub = false;
                LeaveNowPlaying();
                nowPlayingStoryboard = null;
                RemoveNowPlaying();
                WindowLayout.UpdateLayout();
                GoMorph(() => HubHero, FullMorphWaits);
            }
            else
            {
                GoMorph(() => FullHero, FullMorphWaits);
            }
        }
        SetNoticeAtBottom(noticeAtBottom);
        ShowPage();
        if (!IsMorphing) LandPanels(windowTarget is null ? TimeSpan.Zero : MoveTime);
    }

    private PointInt32 OnScreen(double x, double y)
    {
        var point = new PointInt32((int)Math.Round(x), (int)Math.Round(y));
        ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), ref point);
        return point;
    }

    // The cover in the hub's media bar. Settings can be open without one.
    private PixelArea HubHero => !inShellSettingsOpen && contentHub?.CoverPlace is { } cover ? InPixels(cover) : FullHero;

    private PixelArea InPixels(Windows.Foundation.Rect area) =>
        new(area.X * WindowScale, area.Y * WindowScale, area.Width * WindowScale, area.Height * WindowScale);

    // The cover, or the video, in the full window.
    private PixelArea FullHero
    {
        get
        {
            if (playerPage.CoverPlace is { } cover) return InPixels(cover);
            var room = AppWindow.ClientSize;
            var width = Math.Min(room.Width, room.Height * PlayingAspect);
            var height = width / PlayingAspect;
            return new PixelArea((room.Width - width) / 2, (room.Height - height) / 2, width, height);
        }
    }

    // The whole player in the overlay, without the queue or lyrics under it.
    private PixelArea OverlayHero => new(0, 0, AppWindow.ClientSize.Width, AppWindow.ClientSize.Width / PlayingAspect);

    private void BeginMorph(PixelArea hero) =>
        IsMorphing = Motion.IsOn && WindowMorph.Begin(WinRT.Interop.WindowNative.GetWindowHandle(this), hero);

    // The window has its new size. Its content is on the screen a moment later.
    private void GoMorph(Func<PixelArea> hero, int leastWaits)
    {
        if (!IsMorphing) return;
        WindowMorph.Go(hero());
        morphStarted = Stopwatch.GetTimestamp();
        morphWaits = 0;
        var frames = playerPage.ShownVideoFrames;
        morphTimer = DispatcherQueue.CreateTimer();
        morphTimer.Interval = TimeSpan.FromMilliseconds(16);
        morphTimer.Tick += (timer, _) =>
        {
            // The first can come before the content is drawn, as this was busy until now.
            if (++morphWaits < leastWaits) return;
            // The small window is on its way already, so there is time for its cover, its list or the video to be drawn.
            // A video that is paused has no new pictures to wait for.
            if (ViewModel.IsCompactOverlay && morphWaits < MostMorphWaits && !IsOverlayDrawn(frames)) return;
            timer.Stop();
            IsMorphing = false;
            WindowMorph.Arrive(hero());
            // The small window is on its way since it could go. The full one only sets off now.
            var left = ViewModel.IsCompactOverlay ? MorphTime - Stopwatch.GetElapsedTime(morphStarted) : MorphTime;
            LandPanels((left > MorphFade ? left : MorphFade) + MorphEnds);
        };
        morphTimer.Start();
    }

    private bool IsOverlayDrawn(long framesBefore) => ViewModel.Properties?.IsVideo == true
        ? !ViewModel.IsPlaying || playerPage.ShownVideoFrames >= framesBefore + NewVideoFrames
        : playerPage.IsCompactCoverLoaded;

    private void EndMorph()
    {
        if (!IsMorphing && morphTimer is null) return;
        morphTimer?.Stop();
        morphTimer = null;
        IsMorphing = false;
        WindowMorph.Finish();
    }

    private void OnFullWindowBack()
    {
        leavingOverlay = false;
        RemoveWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(this), limitOverlaySize, 1);
        // The window's content gets the size a moment after the window does.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, LetHubResize);
    }

    // Takes the window to a place in a few steps, or at once while animations are off.
    private void MoveWindow(RectInt32 to, Action moved, RectInt32? from = null)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnWindowMoving;
        windowStart = from ?? Place;
        windowTarget = to;
        windowMoved = moved;
        if (!Motion.IsOn || dragging)
        {
            FinishWindowMove();
            return;
        }
        windowMoveStep = 0;
        windowMoveTime = TimeSpan.Zero;
        AppWindow.MoveAndResize(windowStart);
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnWindowMoving;
    }

    private void OnWindowMoving(object? sender, object args)
    {
        var now = Stopwatch.GetTimestamp();
        var step = windowMoveStep == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(windowMoveStep, now);
        windowMoveStep = now;
        windowMoveTime += step < LongestStep ? step : LongestStep;
        var part = windowMoveTime / moveTakes;
        if (part >= 1 || windowTarget is not { } to)
        {
            FinishWindowMove();
            return;
        }
        // Fast at first, then gently to a stop.
        var eased = 1 - Math.Pow(1 - part, 3);
        int Between(int start, int end) => (int)Math.Round(start + ((end - start) * eased));
        // Its edges move, and not its size, so an edge that stays where it is does not shake.
        var (left, top) = (Between(windowStart.X, to.X), Between(windowStart.Y, to.Y));
        AppWindow.MoveAndResize(new RectInt32(left, top,
            Between(windowStart.X + windowStart.Width, to.X + to.Width) - left,
            Between(windowStart.Y + windowStart.Height, to.Y + to.Height) - top));
    }

    private void FinishWindowMove()
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnWindowMoving;
        if (windowTarget is not { } to) return;
        AppWindow.MoveAndResize(to);
        windowTarget = null;
        var moved = windowMoved;
        windowMoved = null;
        moved?.Invoke();
    }

    // The hub lies hidden behind the player. If it shrank with the window its NavigationView would fold up, and doing
    // that while it is covered can end the app inside WinUI. It is also spared the work.
    private void KeepHubSize()
    {
        ContentHubHost.HorizontalAlignment = HorizontalAlignment.Left;
        ContentHubHost.VerticalAlignment = VerticalAlignment.Top;
        ContentHubHost.Width = WindowLayout.ActualWidth;
        ContentHubHost.Height = WindowLayout.ActualHeight;
    }

    private void LetHubResize()
    {
        if (ViewModel.IsCompactOverlay || leavingOverlay) return;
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
        var place = SettledPlace;
        store.Put(SettingKey.PopOutX, place.X);
        store.Put(SettingKey.PopOutY, place.Y);
        store.Put(SettingKey.PopOutWidth, place.Width - BorderSize.Width);
    }

    // A setting was changed while it is open.
    private void ChangeCompactOverlay(string key)
    {
        if (key == SettingKey.PopOutOnTop) KeepOnTop();
        else if (key == SettingKey.PopOutKeepControls) ViewModel.NotifyControlsVisibilityChanged();
        else if (overlayAspect != 0) OpenCompactOverlayAt(UsualOverlayWidth, SettledPlace, WorkArea);
    }

    private void OpenCompactOverlayAt(double width, RectInt32 last, RectInt32 work)
    {
        var to = OverlayAt(width, last, work);
        var place = PlayerSettingsStore.Instance.Choice(SettingKey.PopOutPlace);
        if (place == "Cover")
        {
            // The cover shrinks on the spot. A setting changed while it is open leaves it where it is.
            if (coverMiddle is { } middle)
            {
                var player = (to.Width - BorderSize.Width) / playerPage.CompactShape;
                to = OverlayAt(width, new RectInt32(middle.X - (to.Width / 2), middle.Y - (int)Math.Round(player / 2), 0, 0), work);
            }
        }
        else if (place != "Last")
        {
            var gap = (int)Math.Round(CornerGap * WindowScale);
            to.X = place.EndsWith("Left", StringComparison.Ordinal) ? work.X + gap : work.X + work.Width - to.Width - gap;
            to.Y = place.StartsWith("Top", StringComparison.Ordinal) ? work.Y + gap : Math.Max(work.Y, work.Y + work.Height - to.Height - gap);
        }
        MoveWindow(to, playerPage.SettleCompactPanel, overlayStart);
        overlayStart = null;
        coverMiddle = null;
    }

    // Where it is once it has stopped moving.
    private RectInt32 SettledPlace => windowTarget ?? Place;

    private void LeaveCompactOverlay() => SetCompactOverlay(false);

    private void MakeRoomForCompactPanel(double height)
    {
        var margin = new Thickness(0, 0, WindowBackground.Margin.Right, height);
        WindowBackground.Margin = margin;
        NowPlayingBackdrop.Margin = margin;
    }

    private double PlayingAspect => ViewModel.Properties?.IsVideo != true ? 1
        // Not known yet; it is asked again once it is.
        : ViewModel.VideoAspect > 0 ? ViewModel.VideoAspect : 16 / 9.0;

    // Takes the shape of the video, or of a cover. The width stays as the user made it, within what the shape allows.
    private void FitCompactOverlay()
    {
        if (!ViewModel.IsCompactOverlay || ViewModel.Properties is null) return;
        var aspect = PlayingAspect;
        if (Math.Abs(aspect - overlayAspect) < 0.01) return;
        var isOpening = overlayAspect == 0;
        overlayAspect = aspect;
        playerPage.CompactShape = aspect;

        if (!isOpening)
        {
            MoveWindow(OverlayAt(SettledPlace.Width - BorderSize.Width, SettledPlace, WorkArea), playerPage.SettleCompactPanel);
            return;
        }
        var store = PlayerSettingsStore.Instance;
        var lastWidth = store.Number(SettingKey.PopOutWidth);
        if (lastWidth == 0 || store.Choice(SettingKey.PopOutPlace) != "Last")
        {
            OpenCompactOverlayAt(lastWidth == 0 ? UsualOverlayWidth : lastWidth, SettledPlace, WorkArea);
            return;
        }
        // It may have been on another screen, or on one that is gone.
        var last = new RectInt32(store.Number(SettingKey.PopOutX), store.Number(SettingKey.PopOutY), 0, 0);
        var middle = new PointInt32(last.X + (lastWidth / 2), last.Y + (lastWidth / 2));
        OpenCompactOverlayAt(lastWidth, last, DisplayArea.GetFromPoint(middle, DisplayAreaFallback.Nearest).WorkArea);
    }

    // The queue or lyrics opened or closed: the window grows or shrinks by them, and the player stays as it is.
    private void OnCompactPanelToggled()
    {
        // Still opening, which sizes the window for them as well.
        // While an edge is dragged the user makes the room for them.
        if (overlayAspect == 0 || dragging) return;
        var work = WorkArea;
        var now = SettledPlace;
        var bottom = now.Y + now.Height;
        var atBottom = bottom >= work.Y + work.Height - (CornerGap * 2 * WindowScale);
        var to = OverlayAt(now.Width - BorderSize.Width, now, work);
        // At the bottom of the screen it grows upwards, and comes back down again.
        if (atBottom) to.Y = Math.Max(work.Y, Math.Min(bottom, work.Y + work.Height) - to.Height);
        MoveWindow(to, playerPage.SettleCompactPanel);
    }

    private double WindowScale => WindowLayout.XamlRoot?.RasterizationScale ?? 1;

    private RectInt32 WorkArea => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    // The window has invisible borders around what it shows.
    private SizeInt32 BorderSize => new(AppWindow.Size.Width - AppWindow.ClientSize.Width, AppWindow.Size.Height - AppWindow.ClientSize.Height);

    // A tall video as wide as a wide one would fill the screen.
    private double UsualOverlayWidth => Math.Min(OverlayWidth * WindowScale * Math.Sqrt(Math.Min(1, playerPage.CompactShape)),
        WorkArea.Height * TallestOverlayPart * playerPage.CompactShape / BiggestOverlay);

    private double LimitWidth(double width) => Math.Clamp(width, UsualOverlayWidth * SmallestOverlay, UsualOverlayWidth * BiggestOverlay);

    // Where it goes to be this wide, as near to a place as the screen allows.
    private RectInt32 OverlayAt(double width, RectInt32 at, RectInt32 work)
    {
        var aspect = playerPage.CompactShape;
        width = LimitWidth(width);
        var height = (width / aspect) + (playerPage.CompactPanelHeight * WindowScale);
        var border = BorderSize;
        var size = new SizeInt32((int)Math.Round(width) + border.Width, Math.Min(work.Height, (int)Math.Round(height) + border.Height));
        return new RectInt32(
            Math.Clamp(at.X, work.X, Math.Max(work.X, work.X + work.Width - size.Width)),
            Math.Clamp(at.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - size.Height)), size.Width, size.Height);
    }

    // Windows asks how small and how big it may be, and then about each size as the user drags an edge.
    private nint LimitOverlaySize(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        var result = DefSubclassProc(window, message, wParam, lParam);
        // On its way from or to the full window it can have any size.
        if (message == GetMinMaxInfo && (windowTarget is not null || leavingOverlay))
        {
            var any = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            any.SmallestWidth = any.SmallestHeight = 1;
            Marshal.StructureToPtr(any, lParam, false);
            return result;
        }
        // Its shape is not known yet.
        if (overlayAspect == 0 || !ViewModel.IsCompactOverlay) return result;
        if (message == EnterSizeMove)
        {
            FinishWindowMove();
            dragging = true;
            draggedEdge = draggedOpen = false;
        }
        else if (message == ExitSizeMove)
        {
            dragging = false;
            if (draggedEdge) SettleDraggedPanel();
        }
        if (message == GetMinMaxInfo)
        {
            var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var border = BorderSize;
            var (smallest, biggest) = (LimitWidth(0), LimitWidth(double.MaxValue));
            limits.SmallestWidth = (int)smallest + border.Width;
            limits.LargestWidth = (int)Math.Ceiling(biggest) + border.Width;
            limits.SmallestHeight = (int)(smallest / playerPage.CompactShape) + border.Height;
            limits.LargestHeight = (int)Math.Ceiling((biggest / playerPage.CompactShape) + (TallestCompactPanel * WindowScale)) + border.Height;
            Marshal.StructureToPtr(limits, lParam, false);
        }
        else if (message == Sizing)
        {
            draggedEdge = true;
            Marshal.StructureToPtr(KeepOverlayShape((DraggedEdge)wParam, Marshal.PtrToStructure<Edges>(lParam)), lParam, false);
            return 1;
        }
        return result;
    }

    // The user let go of an edge. A panel too low to be of use goes away, unless it was just being opened.
    private void SettleDraggedPanel()
    {
        if (playerPage.CompactPanelHeight == 0) return;
        var size = AppWindow.ClientSize;
        var height = (size.Height - (size.Width / playerPage.CompactShape)) / WindowScale;
        // A pixel can be lost to rounding.
        if (height < Player.PlayerPage.SmallestCompactPanel - 1 && !(draggedOpen && height >= LeastDraggedOpen))
        {
            playerPage.CloseCompactPanel();
            return;
        }
        playerPage.KeepCompactPanelHeight(height);
        if (height < Player.PlayerPage.SmallestCompactPanel - 1) OnCompactPanelToggled();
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
        var below = height - (width / aspect);
        if (edge == DraggedEdge.Bottom && playerPage.CompactPanelHeight == 0 && below > DragToOpen * WindowScale)
        {
            draggedOpen = true;
            playerPage.DragCompactPanelOpen();
        }
        var panel = playerPage.CompactPanelHeight * WindowScale;
        if (panel == 0 && !isSide && (edge != DraggedEdge.Bottom || below < 0)) width = isTopOrBottom ? height * aspect : Math.Max(width, height * aspect);
        width = LimitWidth(width);
        if (panel > 0)
        {
            var room = WorkArea.Height - border.Height - (width / aspect);
            panel = Math.Clamp(isSide ? panel : height - (width / aspect), 0, Math.Max(0, Math.Min(room, TallestCompactPanel * WindowScale)));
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
        const double gap = Player.CompactOverlayView.TopButtonGap;
        const int count = Player.CompactOverlayView.LeftButtonCount;
        var height = (int)Math.Ceiling((button.Height + (gap * 2)) * WindowScale);
        var left = (int)Math.Ceiling((((button.Width + gap) * count) + gap) * WindowScale);
        var right = (int)Math.Ceiling((button.Width + (gap * 2)) * WindowScale);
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
    private const uint EnterSizeMove = 0x0231;
    private const uint ExitSizeMove = 0x0232;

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

    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref PointInt32 point);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
