using Microsoft.UI.Dispatching;
using Rise.App.Player;

namespace Rise.App;

// The window as it is maximised, restored, or fills the screen: it goes there in one smooth movement.
public sealed partial class ShellWindow
{
    private const uint SizeChanged = 0x0005;
    private const uint PlaceChanging = 0x0046;
    private const uint PlaceChanged = 0x0047;
    private const nint Minimised = 1;
    private const nint Maximised = 2;

    // Kept here, as Windows calls it for as long as the window is there.
    private SubclassProc? followWindowState;
    private nint windowState;
    private bool isSizing;
    // The compact overlay and full screen change the window's state as part of a movement of their own.
    private bool changesOwnState;
    private bool growsOrShrinks;

    private void FollowWindowState(nint window)
    {
        followWindowState = OnWindowState;
        SetWindowSubclass(window, followWindowState, 2, 0);
    }

    // A button, a double click, a key and a snap all end up here, and before the window has changed.
    private nint OnWindowState(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == EnterSizeMove) isSizing = true;
        else if (message == ExitSizeMove) isSizing = false;
        else if (message == SizeChanged) windowState = wParam;
        else if (message == PlaceChanging && ChangesSize(window)) BeginResize();
        var result = DefSubclassProc(window, message, wParam, lParam);
        if (message == PlaceChanged) GoResize();
        return result;
    }

    // Not while it is dragged, as it has to follow the pointer. A minimised window has nothing to show a picture of.
    private bool ChangesSize(nint window) => !changesOwnState && !isSizing && !ViewModel.IsCompactOverlay && !leavingOverlay
        && windowState != Minimised && !IsIconic(window) && IsZoomed(window) != (windowState == Maximised);

    private void BeginResize()
    {
        if (growsOrShrinks) return;
        EndMorph();
        BeginMorph(ContentHero);
        growsOrShrinks = IsMorphing;
    }

    private void GoResize()
    {
        if (!growsOrShrinks) return;
        growsOrShrinks = false;
        // The content gets the new size a moment after the window, and the cover may have another place then.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            WindowLayout.UpdateLayout();
            GoMorph(() => ContentHero, ResizeWaits);
        });
    }

    // What keeps its place: the cover or the video in the player, and the top left corner everywhere else. The pages are
    // laid out from there, so nothing is stretched as the window grows over them.
    private PixelArea ContentHero => ShowsPlayer ? FullHero : new PixelArea(0, 0, 100, 100);

    // The player can also lie hidden behind the hub.
    private bool ShowsPlayer => nowPlayingOpen || (!contentHubOpen && !inShellSettingsOpen && ReferenceEquals(PageHost.Content, playerPage));

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(nint window);
}
