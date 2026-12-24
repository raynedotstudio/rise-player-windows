using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal static class ExplorerCommandComServer
{
    internal static readonly Guid SuiteCommandClsid = new("7E6A4C2B-9D31-4F8B-A1E2-8C4D5F6A7B80");
    private static readonly Guid SuiteCanonicalGuid = new("8B2E1F40-3C7A-4D5E-9F12-6A3B4C5D6E7F");
    private static readonly Guid PropsCanonicalGuid = new("9C3F2A51-4D8B-4E6F-A023-7B4C5D6E7F80");
    private static readonly Guid ConvertCanonicalGuid = new("AD403B62-5E9C-4F70-B134-8C5D6E7F8091");
    private static readonly Guid ScrapeCanonicalGuid = new("B6E1C7D2-4A3F-4B8E-9C05-2D7F8A9B0C13");

    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const uint REGCLS_MULTIPLEUSE = 1;
    private const uint WM_QUIT = 0x0012;
    private const uint QS_ALLINPUT = 0x04FF;
    private const uint WAIT_TIMEOUT = 0x00000102;

    private static DateTime lastActivityUtc = DateTime.UtcNow;

    internal static void Run()
    {
        var factory = new SuiteCommandFactory();
        var clsid = SuiteCommandClsid;
        var hr = CoRegisterClassObject(ref clsid, factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out var cookie);
        if (hr < 0) return;

        try
        {
            while (true)
            {
                while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1))
                {
                    if (msg.message == WM_QUIT) return;
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }

                if ((DateTime.UtcNow - lastActivityUtc).TotalSeconds > 15)
                    return;

                var wait = MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 1000, QS_ALLINPUT);
                if (wait == WAIT_TIMEOUT && (DateTime.UtcNow - lastActivityUtc).TotalSeconds > 15)
                    return;
            }
        }
        finally
        {
            CoRevokeClassObject(cookie);
        }
    }

    internal static void TouchActivity() => lastActivityUtc = DateTime.UtcNow;

    private static string? TryGetFirstFilePath(IShellItemArray? items)
    {
        if (items == null) return null;
        try
        {
            if (items.GetCount(out var count) != 0 || count == 0) return null;
            if (items.GetItemAt(0, out var item) != 0 || item == null) return null;
            try
            {
                const uint SIGDN_FILESYSPATH = 0x80058000;
                if (item.GetDisplayName(SIGDN_FILESYSPATH, out var ptr) != 0 || ptr == IntPtr.Zero)
                    return null;
                try { return Marshal.PtrToStringUni(ptr); }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        catch
        {
            return null;
        }
    }

    [ComVisible(true)]
    public sealed class SuiteCommandFactory : IClassFactory
    {
        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            TouchActivity();
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION

            var cmd = new RiseMediaSuiteCommand();
            var unk = Marshal.GetIUnknownForObject(cmd);
            try { return Marshal.QueryInterface(unk, in riid, out ppvObject); }
            finally { Marshal.Release(unk); }
        }

        public int LockServer(bool fLock) => 0;
    }

    [ComVisible(true)]
    public sealed class RiseMediaSuiteCommand : IExplorerCommand
    {
        private const uint ECS_ENABLED = 0;
        private const uint ECS_HIDDEN = 2;
        private const uint ECF_HASSUBCOMMANDS = 1;

        public int GetTitle(IShellItemArray? psiItemArray, out IntPtr ppszName)
        {
            TouchActivity();
            ppszName = Marshal.StringToCoTaskMemUni("Rise Metadata Manager");
            return 0;
        }

        public int GetIcon(IShellItemArray? psiItemArray, out IntPtr ppszIcon)
        {
            ppszIcon = Marshal.StringToCoTaskMemUni($"{ShellContextMenuRegistrar.PropertiesIconPath},0");
            return 0;
        }

        public int GetToolTip(IShellItemArray? psiItemArray, out IntPtr ppszInfotip)
        {
            ppszInfotip = IntPtr.Zero;
            return unchecked((int)0x80004001); // E_NOTIMPL
        }

        public int GetCanonicalName(out Guid pguidCommandName)
        {
            pguidCommandName = SuiteCanonicalGuid;
            return 0;
        }

        public int GetState(IShellItemArray? psiItemArray, bool fOkToBeSlow, out uint pCmdState)
        {
            TouchActivity();
            var path = TryGetFirstFilePath(psiItemArray);
            var visible = !string.IsNullOrEmpty(path)
                && File.Exists(path)
                && ShellContextMenuRegistrar.IsAmmInstalled()
                && MediaFormats.IsSupported(path);
            pCmdState = visible ? ECS_ENABLED : ECS_HIDDEN;
            return 0;
        }

        public int Invoke(IShellItemArray? psiItemArray, IntPtr pbc) => 0;

        public int GetFlags(out uint pFlags)
        {
            pFlags = ECF_HASSUBCOMMANDS;
            return 0;
        }

        public int EnumSubCommands(out IEnumExplorerCommand? ppEnum)
        {
            TouchActivity();
            var (_, showProps, showConv) = PlayerSettingsStore.Instance.AmmContextMenu;
            var commands = new List<IExplorerCommand>();
            if (showProps)
                commands.Add(new AmmSubCommand("Edit metadata (Properties)", "--amm-properties", PropsCanonicalGuid));
            if (showConv)
            {
                commands.Add(new AmmSubCommand("Scrape", "--amm-convert", ScrapeCanonicalGuid));
                commands.Add(new AmmSubCommand("Convert to...", "--amm-convert", ConvertCanonicalGuid));
            }
            ppEnum = new SubCommandEnum(commands);
            return 0;
        }
    }

    [ComVisible(true)]
    public sealed class AmmSubCommand(string title, string flag, Guid canonicalGuid) : IExplorerCommand
    {
        public int GetTitle(IShellItemArray? psiItemArray, out IntPtr ppszName)
        {
            ppszName = Marshal.StringToCoTaskMemUni(title);
            return 0;
        }

        public int GetIcon(IShellItemArray? psiItemArray, out IntPtr ppszIcon)
        {
            ppszIcon = IntPtr.Zero;
            return unchecked((int)0x80004001); // E_NOTIMPL: no icon for sub-commands
        }

        public int GetToolTip(IShellItemArray? psiItemArray, out IntPtr ppszInfotip)
        {
            ppszInfotip = IntPtr.Zero;
            return unchecked((int)0x80004001);
        }

        public int GetCanonicalName(out Guid pguidCommandName)
        {
            pguidCommandName = canonicalGuid;
            return 0;
        }

        public int GetState(IShellItemArray? psiItemArray, bool fOkToBeSlow, out uint pCmdState)
        {
            pCmdState = 0; // ECS_ENABLED
            return 0;
        }

        public int Invoke(IShellItemArray? psiItemArray, IntPtr pbc)
        {
            TouchActivity();
            var path = TryGetFirstFilePath(psiItemArray);
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    Arguments = $"{flag} \"{path}\"",
                    UseShellExecute = true
                });
            }
            return 0;
        }

        public int GetFlags(out uint pFlags)
        {
            pFlags = 0;
            return 0;
        }

        public int EnumSubCommands(out IEnumExplorerCommand? ppEnum)
        {
            ppEnum = null;
            return unchecked((int)0x80004001);
        }
    }

    [ComVisible(true)]
    public sealed class SubCommandEnum(IReadOnlyList<IExplorerCommand> commands) : IEnumExplorerCommand
    {
        private int index;

        public int Next(uint celt, IExplorerCommand[] pUICommand, out uint pceltFetched)
        {
            uint fetched = 0;
            while (fetched < celt && index < commands.Count)
            {
                pUICommand[fetched] = commands[index];
                index++;
                fetched++;
            }
            pceltFetched = fetched;
            return fetched == celt ? 0 : 1; // S_OK : S_FALSE
        }

        public int Skip(uint celt)
        {
            index = Math.Min(commands.Count, index + (int)celt);
            return index < commands.Count ? 0 : 1;
        }

        public int Reset()
        {
            index = 0;
            return 0;
        }

        public int Clone(out IEnumExplorerCommand? ppenum)
        {
            ppenum = new SubCommandEnum(commands) { index = index };
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
        uint dwClsContext, uint flags, out uint lpdwRegister);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint dwRegister);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern uint MsgWaitForMultipleObjects(uint nCount, IntPtr pHandles, bool fWaitAll, uint dwMilliseconds, uint dwWakeMask);
}

[ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IClassFactory
{
    [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
    [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
}

[ComImport, Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExplorerCommand
{
    [PreserveSig] int GetTitle(IShellItemArray? psiItemArray, out IntPtr ppszName);
    [PreserveSig] int GetIcon(IShellItemArray? psiItemArray, out IntPtr ppszIcon);
    [PreserveSig] int GetToolTip(IShellItemArray? psiItemArray, out IntPtr ppszInfotip);
    [PreserveSig] int GetCanonicalName(out Guid pguidCommandName);
    [PreserveSig] int GetState(IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.Bool)] bool fOkToBeSlow, out uint pCmdState);
    [PreserveSig] int Invoke(IShellItemArray? psiItemArray, IntPtr pbc);
    [PreserveSig] int GetFlags(out uint pFlags);
    [PreserveSig] int EnumSubCommands(out IEnumExplorerCommand? ppEnum);
}

[ComImport, Guid("A88826F8-186F-4987-AADE-EA0CEF8FBFE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IEnumExplorerCommand
{
    [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Interface, SizeParamIndex = 0)] IExplorerCommand[] pUICommand, out uint pceltFetched);
    [PreserveSig] int Skip(uint celt);
    [PreserveSig] int Reset();
    [PreserveSig] int Clone(out IEnumExplorerCommand? ppenum);
}

[ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItem
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetParent(out IShellItem ppsi);
    [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
    [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
    [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItemArray
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetAttributes(int AttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
    [PreserveSig] int GetCount(out uint pdwNumItems);
    [PreserveSig] int GetItemAt(uint dwIndex, out IShellItem ppsi);
}
