using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using WinRT;

namespace Rise.App.Player.Controls;

/// <summary>The hands for moving a picture about. Windows has none of its own.</summary>
internal static partial class HandCursor
{
    private const uint ImageCursor = 2;
    private const uint LoadFromFile = 0x10;

    private static readonly Lazy<InputCursor?> open = new(() => Load("HandOpen.cur"));
    private static readonly Lazy<InputCursor?> closed = new(() => Load("HandClosed.cur"));

    /// <summary>Null, which is the arrow, when it cannot be loaded.</summary>
    internal static InputCursor? Open => open.Value;
    internal static InputCursor? Closed => closed.Value;

    private static unsafe InputCursor? Load(string name)
    {
        var size = (int)Math.Round(32 * DisplayMetrics.SystemScale());
        // Kept for as long as the app runs, as the cursor made from it needs it.
        var handle = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "Assets", "Cursors", name), ImageCursor, size, size, LoadFromFile);
        if (handle == 0) return null;
        try
        {
            using var factory = ActivationFactory.Get("Microsoft.UI.Input.InputCursor", new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117"));
            var self = factory.ThisPtr;
            nint made;
            // The first method after those of IInspectable.
            var create = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(void***)self)[6];
            Marshal.ThrowExceptionForHR(create(self, handle, &made));
            try { return MarshalInspectable<InputCursor>.FromAbi(made); }
            finally { Marshal.Release(made); }
        }
        catch (Exception ex)
        {
            AppLog.Append("crash.log", $"The hand cursor cannot be used: {ex.Message}");
            return null;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImage(nint module, string name, uint type, int width, int height, uint flags);
}

/// <summary>A grid that can have a cursor of its own.</summary>
public sealed partial class CursorGrid : Grid
{
    public InputCursor? Cursor
    {
        get => ProtectedCursor;
        set => ProtectedCursor = value;
    }
}
