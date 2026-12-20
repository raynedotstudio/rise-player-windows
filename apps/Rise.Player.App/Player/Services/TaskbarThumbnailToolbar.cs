using System;
using System.Runtime.InteropServices;

namespace Rise.App.Player.Services;

internal sealed unsafe partial class TaskbarThumbnailToolbar : IDisposable
{
    private const uint WM_COMMAND = 0x0111;
    private const uint THBN_CLICKED = 0x1800;
    private const uint THB_ICON = 0x2;
    private const uint THB_TOOLTIP = 0x4;
    private const uint THB_FLAGS = 0x8;
    private const uint THBF_ENABLED = 0x0;
    private const uint THBF_HIDDEN = 0x8;
    private const char GlyphPrevious = '\uE892';
    private const char GlyphPlay = '\uE768';
    private const char GlyphPause = '\uE769';
    private const char GlyphNext = '\uE893';
    private const int ButtonPrevious = 1;
    private const int ButtonPlayPause = 2;
    private const int ButtonNext = 3;
    private const uint SubclassId = 0x52495345;

    private readonly IntPtr hwnd;
    private readonly Action<TransportCommand> onCommand;
    private readonly SubclassProc subclassProc;
    private IntPtr taskbar;
    private bool isPlaying;
    private bool hasMedia;
    private bool added;
    private readonly System.Collections.Generic.Dictionary<(char Glyph, uint Rgb), IntPtr> iconCache = new();
    private bool disposed;

    public TaskbarThumbnailToolbar(IntPtr hwnd, Action<TransportCommand> onCommand)
    {
        this.hwnd = hwnd;
        this.onCommand = onCommand;
        subclassProc = WndProc;
        var clsid = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090");
        var iid = new Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");
        if (CoCreateInstance(in clsid, IntPtr.Zero, 1, in iid, out taskbar) >= 0 && taskbar != IntPtr.Zero)
        {
            TaskbarHrInit(taskbar);
        }
        SetWindowSubclass(hwnd, subclassProc, SubclassId, IntPtr.Zero);
    }

    public void SetPlaying(bool playing, bool mediaLoaded)
    {
        if (disposed || taskbar == IntPtr.Zero) return;
        if (added && isPlaying == playing && hasMedia == mediaLoaded) return;
        isPlaying = playing;
        hasMedia = mediaLoaded;
        if (!added && !mediaLoaded) return;

        var glyphRgb = IsLightTaskbar() ? 0x000000u : 0xFFFFFFu;
        var buttons = new[]
        {
            Button(ButtonPrevious, Strings.Get("Ui_Previous.Text"), GlyphPrevious, glyphRgb),
            Button(ButtonPlayPause, playing ? Strings.Get("Ui_Pause.Text") : Strings.Get("Ui_Play.Text"), playing ? GlyphPause : GlyphPlay, glyphRgb),
            Button(ButtonNext, Strings.Get("Ui_Next.Text"), GlyphNext, glyphRgb)
        };
        if (!added)
        {
            fixed (THUMBBUTTON* pButtons = buttons)
                TaskbarThumbBarAddButtons(taskbar, hwnd, (uint)buttons.Length, pButtons);
            added = true;
        }
        else
        {
            fixed (THUMBBUTTON* pButtons = buttons)
                TaskbarThumbBarUpdateButtons(taskbar, hwnd, (uint)buttons.Length, pButtons);
        }
    }

    private static bool IsLightTaskbar()
    {
        var value = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0);
        return value is int light && light != 0;
    }

    private THUMBBUTTON Button(int id, string tip, char glyph, uint rgb)
    {
        var key = (glyph, rgb);
        if (!iconCache.TryGetValue(key, out var icon))
        {
            icon = TransportGlyphIcons.Create(glyph, rgb);
            iconCache[key] = icon;
        }
        var button = new THUMBBUTTON
        {
            dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS,
            iId = (uint)id,
            hIcon = icon,
            dwFlags = hasMedia ? THBF_ENABLED : THBF_HIDDEN,
        };
        var len = Math.Min(tip.Length, 259);
        for (var i = 0; i < len; i++) button.szTip[i] = tip[i];
        button.szTip[len] = '\0';
        return button;
    }

    private IntPtr WndProc(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam, IntPtr subclassId, IntPtr refData)
    {
        if (msg == WM_COMMAND && ((uint)wParam.ToInt64() >> 16) == THBN_CLICKED)
        {
            var id = (int)((ulong)wParam.ToInt64() & 0xFFFF);
            var command = id switch
            {
                ButtonPrevious => TransportCommand.Previous,
                ButtonPlayPause => isPlaying ? TransportCommand.Pause : TransportCommand.Play,
                ButtonNext => TransportCommand.Next,
                _ => (TransportCommand?)null
            };
            if (command is { } c) onCommand(c);
            return IntPtr.Zero;
        }
        return DefSubclassProc(window, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        RemoveWindowSubclass(hwnd, subclassProc, SubclassId);
        if (taskbar != IntPtr.Zero)
        {
            ReleaseCom(taskbar);
            taskbar = IntPtr.Zero;
        }
        foreach (var icon in iconCache.Values) DestroyIcon(icon);
        iconCache.Clear();
    }

    private delegate IntPtr SubclassProc(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam, IntPtr subclassId, IntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, uint uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, uint uIdSubclass);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);

    private static int TaskbarHrInit(IntPtr self)
    {
        var vtable = *(IntPtr**)self;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtable[3])(self);
    }

    private static int TaskbarThumbBarAddButtons(IntPtr self, IntPtr hwnd, uint count, THUMBBUTTON* buttons)
    {
        var vtable = *(IntPtr**)self;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, THUMBBUTTON*, int>)vtable[15])(self, hwnd, count, buttons);
    }

    private static int TaskbarThumbBarUpdateButtons(IntPtr self, IntPtr hwnd, uint count, THUMBBUTTON* buttons)
    {
        var vtable = *(IntPtr**)self;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, THUMBBUTTON*, int>)vtable[16])(self, hwnd, count, buttons);
    }

    private static void ReleaseCom(IntPtr self)
    {
        var vtable = *(IntPtr**)self;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtable[2])(self);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct THUMBBUTTON
    {
        public uint dwMask;
        public uint iId;
        public uint iBitmap;
        public IntPtr hIcon;
        public fixed char szTip[260];
        public uint dwFlags;
    }
}
