using System.Runtime.InteropServices;

namespace Rise.App.Player.Services;

/// <summary>The size of the user's screens, in physical pixels. Safe to call from any thread.</summary>
internal static partial class DisplayMetrics
{
    private const int VirtualScreenWidth = 78;
    private const int VirtualScreenHeight = 79;

    /// <summary>The area covering every screen, so the largest one is never underestimated.</summary>
    internal static (int Width, int Height) DesktopSize() =>
        (GetSystemMetrics(VirtualScreenWidth), GetSystemMetrics(VirtualScreenHeight));

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
