using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

/// <summary>How a <see cref="SwapChainPanel"/> is told what to show.</summary>
[ComImport, Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISwapChainPanelNative
{
    [PreserveSig]
    int SetSwapChain(IntPtr swapChain);
}

internal static class SwapChainPanels
{
    /// <summary>Shows a surface, or with 0 none. The panel keeps a reference of its own.</summary>
    internal static void Show(this SwapChainPanel panel, nint surface)
    {
        try { Marshal.ThrowExceptionForHR(WinRT.CastExtensions.As<ISwapChainPanelNative>(panel).SetSwapChain(surface)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }
}
