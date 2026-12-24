using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rise.App.Player;

// Registers the risecd protocol with libmpv. Each audio CD track is exposed as a virtual WAV stream.
internal static class CdStreamProtocol
{
    internal const string Scheme = "risecd";
    private const int ErrorLoadingFailed = -13;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OpenCallback(IntPtr userData, IntPtr uri, IntPtr info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long ReadCallback(IntPtr cookie, IntPtr buffer, ulong count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long SeekCallback(IntPtr cookie, long offset);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long SizeCallback(IntPtr cookie);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CloseCallback(IntPtr cookie);

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamInfo
    {
        public IntPtr Cookie;
        public IntPtr ReadFn;
        public IntPtr SeekFn;
        public IntPtr SizeFn;
        public IntPtr CloseFn;
        public IntPtr CancelFn;
    }

    // Delegates are kept in static fields so their function pointers stay valid for the mpv instance lifetime.
    private static readonly OpenCallback OpenHandler = OnOpen;
    private static readonly ReadCallback ReadHandler = OnRead;
    private static readonly SeekCallback SeekHandler = OnSeek;
    private static readonly SizeCallback SizeHandler = OnSize;
    private static readonly CloseCallback CloseHandler = OnClose;
    private static readonly IntPtr OpenPointer = Marshal.GetFunctionPointerForDelegate(OpenHandler);
    private static readonly IntPtr ReadPointer = Marshal.GetFunctionPointerForDelegate(ReadHandler);
    private static readonly IntPtr SeekPointer = Marshal.GetFunctionPointerForDelegate(SeekHandler);
    private static readonly IntPtr SizePointer = Marshal.GetFunctionPointerForDelegate(SizeHandler);
    private static readonly IntPtr ClosePointer = Marshal.GetFunctionPointerForDelegate(CloseHandler);

    internal static string BuildUri(string device, int trackNumber) => DiscAddress.Of(Scheme, device, trackNumber);

    internal static int Register(IntPtr player) =>
        MpvNative.mpv_stream_cb_add_ro(player, Scheme, IntPtr.Zero, OpenPointer);

    private static int OnOpen(IntPtr userData, IntPtr uriPointer, IntPtr infoPointer)
    {
        try
        {
            var uri = Marshal.PtrToStringUTF8(uriPointer) ?? "";
            if (!DiscHelper.TryParseDeviceAndTrack(uri, out var device, out var trackNumber) ||
                trackNumber is null) return ErrorLoadingFailed;

            var stream = new CdTrackStream(device, trackNumber.Value);
            var handle = GCHandle.Alloc(stream, GCHandleType.Normal);
            var info = new StreamInfo
            {
                Cookie = GCHandle.ToIntPtr(handle),
                ReadFn = ReadPointer,
                SeekFn = SeekPointer,
                SizeFn = SizePointer,
                CloseFn = ClosePointer,
                CancelFn = IntPtr.Zero,
            };
            Marshal.StructureToPtr(info, infoPointer, false);
            return 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open audio CD stream: {ex.Message}");
            return ErrorLoadingFailed;
        }
    }

    private static long OnRead(IntPtr cookie, IntPtr buffer, ulong count)
    {
        try { return GetStream(cookie)?.Read(buffer, count) ?? -1; }
        catch { return -1; }
    }

    private static long OnSeek(IntPtr cookie, long offset)
    {
        try { return GetStream(cookie)?.Seek(offset) ?? -1; }
        catch { return -1; }
    }

    private static long OnSize(IntPtr cookie)
    {
        try { return GetStream(cookie)?.Length ?? -1; }
        catch { return -1; }
    }

    private static void OnClose(IntPtr cookie)
    {
        if (cookie == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(cookie);
        if (handle.Target is CdTrackStream stream) stream.Dispose();
        handle.Free();
    }

    private static CdTrackStream? GetStream(IntPtr cookie) =>
        cookie == IntPtr.Zero ? null : GCHandle.FromIntPtr(cookie).Target as CdTrackStream;
}
