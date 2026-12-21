using Microsoft.UI;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Rise.DeviceSupport;

// File and folder pickers need the window they belong to; a page only knows its XamlRoot.
internal static class WindowPickers
{
    public static bool Initialize(object picker, XamlRoot? root)
    {
        if (root?.ContentIslandEnvironment is not { } environment) return false;
        InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(environment.AppWindowId));
        return true;
    }
}
