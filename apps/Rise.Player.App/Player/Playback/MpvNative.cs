using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Rise.App.Player;

[SupportedOSPlatform("windows")]
internal static class MpvNative
{
    private const string LibraryName = "libmpv-2.dll";
    private static readonly IntPtr LibraryHandle = LoadLibrary();

    [StructLayout(LayoutKind.Sequential)]
    internal struct Event
    {
        public int Id;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EndFileEvent
    {
        public int Reason;
        public int Error;
        public long PlaylistEntryId;
        public long PlaylistInsertId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RenderParam
    {
        public int Type;
        public IntPtr Data;

        public RenderParam(int type, IntPtr data)
        {
            Type = type;
            Data = data;
        }
    }

    static MpvNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, ResolveLibrary);
    }

    internal static string RuntimePath
    {
        get
        {
            var architecture = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => "x86",
                Architecture.X64 => "x64",
                Architecture.Arm64 => "ARM64",
                _ => throw new PlatformNotSupportedException($"No libmpv runtime is provisioned for {RuntimeInformation.ProcessArchitecture}.")
            };
            return Path.Combine(AppContext.BaseDirectory, "Native", architecture, LibraryName);
        }
    }

    private static IntPtr LoadLibrary()
    {
        var path = RuntimePath;
        if (!File.Exists(path))
            throw new FileNotFoundException($"The {RuntimeInformation.ProcessArchitecture} libmpv runtime is missing. Expected: {path}", path);
        try { return NativeLibrary.Load(path); }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException($"Unable to load the {RuntimeInformation.ProcessArchitecture} libmpv runtime at '{path}'.", ex);
        }
    }

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) =>
        string.Equals(libraryName, LibraryName, StringComparison.OrdinalIgnoreCase) ? LibraryHandle : IntPtr.Zero;

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mpv_create();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_set_option_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_initialize(IntPtr handle);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_command(IntPtr handle, IntPtr args);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_command_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string command);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_get_property(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out IntPtr data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mpv_wait_event(IntPtr handle, double timeout);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mpv_get_property_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_set_property_string(IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mpv_error_string(int error);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mpv_free(IntPtr data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mpv_terminate_destroy(IntPtr handle);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_render_context_create(out IntPtr context, IntPtr handle, IntPtr parameters);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mpv_render_context_render(IntPtr context, [In] RenderParam[] parameters);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong mpv_render_context_update(IntPtr context);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mpv_render_context_free(IntPtr context);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe void mpv_render_context_set_update_callback(IntPtr context, delegate* unmanaged[Cdecl]<IntPtr, void> callback, IntPtr data);

    internal static string Utf8(IntPtr value) => value == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(value) ?? "";

    internal static string GetProperty(IntPtr handle, string name)
    {
        var value = mpv_get_property_string(handle, name);
        if (value == IntPtr.Zero) return "";
        try { return Utf8(value); }
        finally { mpv_free(value); }
    }

    internal static int Command(IntPtr handle, params string?[] arguments)
    {
        var pointers = new IntPtr[arguments.Length + 1];
        var array = Marshal.AllocHGlobal(IntPtr.Size * pointers.Length);
        try
        {
            for (var index = 0; index < arguments.Length; index++)
                pointers[index] = arguments[index] == null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(arguments[index]!);
            Marshal.Copy(pointers, 0, array, pointers.Length);
            return mpv_command(handle, array);
        }
        finally
        {
            foreach (var pointer in pointers)
                if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
            Marshal.FreeHGlobal(array);
        }
    }

    internal static string ErrorMessage(int error) => Utf8(mpv_error_string(error));

    internal static int CreateD3D11RenderContext(IntPtr handle, IntPtr device, out IntPtr context)
    {
        var api = Marshal.StringToCoTaskMemUTF8("d3d11");
        var initParams = Marshal.AllocHGlobal(IntPtr.Size);
        var parameters = Marshal.AllocHGlobal(Marshal.SizeOf<RenderParam>() * 3);
        try
        {
            Marshal.WriteIntPtr(initParams, device);
            Marshal.StructureToPtr(new RenderParam(1, api), parameters, false);
            Marshal.StructureToPtr(new RenderParam(21, initParams), IntPtr.Add(parameters, Marshal.SizeOf<RenderParam>()), false);
            Marshal.StructureToPtr(new RenderParam(0, IntPtr.Zero), IntPtr.Add(parameters, Marshal.SizeOf<RenderParam>() * 2), false);
            return mpv_render_context_create(out context, handle, parameters);
        }
        finally
        {
            Marshal.FreeHGlobal(parameters);
            Marshal.FreeHGlobal(initParams);
            Marshal.FreeCoTaskMem(api);
        }
    }

    internal static int CreateRenderContext(IntPtr handle, out IntPtr context)
    {
        var api = Marshal.StringToCoTaskMemUTF8("sw");
        var parameters = Marshal.AllocHGlobal(Marshal.SizeOf<RenderParam>() * 2);
        try
        {
            Marshal.StructureToPtr(new RenderParam(1, api), parameters, false);
            Marshal.StructureToPtr(new RenderParam(0, IntPtr.Zero), IntPtr.Add(parameters, Marshal.SizeOf<RenderParam>()), false);
            return mpv_render_context_create(out context, handle, parameters);
        }
        finally
        {
            Marshal.FreeHGlobal(parameters);
            Marshal.FreeCoTaskMem(api);
        }
    }
}
