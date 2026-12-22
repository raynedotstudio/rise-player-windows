using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rise.DeviceSupport;

// Reads the device's own wallpaper. Before iOS 16 SpringBoard hands out the home screen image directly. From iOS 16
// that call no longer answers, so the lock screen preview is read instead and cropped to the band between the clock
// and the home indicator, which is clean wallpaper art.
internal static partial class LibimobiledeviceBridge
{
    private const string SpringBoardService = "com.apple.springboardservices";
    private const uint WallpaperTimeoutMs = 10_000;

    // Fractions of the lock screen preview's height that hold the date and clock, and the home indicator.
    private const double LockScreenTop = 0.28;
    private const double LockScreenBottom = 0.96;

    private static byte[]? ReadWallpaper(string? normalizedUdid, int? iosMajor)
    {
        if (!TryOpenDevice(normalizedUdid, out var device)) return null;
        try
        {
            return iosMajor is < 16
                ? ReadHomeScreenWallpaper(device)
                : CropLockScreenPreview(ReadLockScreenPreview(device));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A bundled wallpaper stands in for one that cannot be read.
            Debug.WriteLine($"Device wallpaper failed: {ex}");
            return null;
        }
        finally
        {
            idevice_free(device);
        }
    }

    private static byte[]? ReadHomeScreenWallpaper(IntPtr device)
    {
        IntPtr client = IntPtr.Zero;
        IntPtr png = IntPtr.Zero;
        try
        {
            if (sbservices_client_start_service(device, out client, ClientLabel) != 0 || client == IntPtr.Zero)
                return null;
            if (sbservices_get_home_screen_wallpaper_pngdata(client, out png, out var size) != 0 ||
                png == IntPtr.Zero || size == 0 || size > int.MaxValue)
                return null;

            var bytes = new byte[(int)size];
            Marshal.Copy(png, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            if (png != IntPtr.Zero) plist_mem_free(png);
            if (client != IntPtr.Zero) sbservices_client_free(client);
        }
    }

    // SpringBoard's lock screen preview: the wallpaper as the lock screen shows it, clock and all.
    private static byte[]? ReadLockScreenPreview(IntPtr device)
    {
        IntPtr lockdown = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        IntPtr client = IntPtr.Zero;
        IntPtr request = IntPtr.Zero;
        IntPtr response = IntPtr.Zero;
        try
        {
            if (lockdownd_client_new_with_handshake(device, out lockdown, ClientLabel) != 0 || lockdown == IntPtr.Zero)
                return null;
            if (lockdownd_start_service(lockdown, SpringBoardService, out service) != 0 || service == IntPtr.Zero)
                return null;
            if (property_list_service_client_new(device, service, out client) != 0 || client == IntPtr.Zero)
                return null;

            request = plist_new_dict();
            plist_dict_set_item(request, "command", plist_new_string("getWallpaperPreviewImage"));
            plist_dict_set_item(request, "wallpaperName", plist_new_string("lockscreen"));
            if (property_list_service_send_binary_plist(client, request) != 0)
                return null;
            if (property_list_service_receive_plist_with_timeout(client, out response, WallpaperTimeoutMs) != 0 ||
                response == IntPtr.Zero)
                return null;

            return ReadDataItem(response, "pngData");
        }
        finally
        {
            if (response != IntPtr.Zero) plist_free(response);
            if (request != IntPtr.Zero) plist_free(request);
            if (client != IntPtr.Zero) property_list_service_client_free(client);
            if (service != IntPtr.Zero) lockdownd_service_descriptor_free(service);
            if (lockdown != IntPtr.Zero) lockdownd_client_free(lockdown);
        }
    }

    private static byte[]? ReadDataItem(IntPtr dict, string key)
    {
        var node = plist_dict_get_item(dict, key);
        if (node == IntPtr.Zero) return null;

        plist_get_data_val(node, out var data, out var length);
        if (data == IntPtr.Zero) return null;
        try
        {
            if (length == 0 || length > int.MaxValue) return null;
            var bytes = new byte[(int)length];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            plist_mem_free(data);
        }
    }

    // Runs on the telemetry worker thread, so waiting on the encoder here blocks nothing the user sees.
    private static byte[]? CropLockScreenPreview(byte[]? png)
    {
        if (png is not { Length: > 0 }) return null;

        using var input = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(input.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }

        var decoder = BitmapDecoder.CreateAsync(input).AsTask().GetAwaiter().GetResult();
        var width = decoder.PixelWidth;
        var height = decoder.PixelHeight;
        var top = (uint)(height * LockScreenTop);
        var bottom = (uint)(height * LockScreenBottom);
        if (width == 0 || bottom <= top) return null;

        var transform = new BitmapTransform { Bounds = new BitmapBounds { X = 0, Y = top, Width = width, Height = bottom - top } };
        var pixels = decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask().GetAwaiter().GetResult()
            .DetachPixelData();

        using var output = new InMemoryRandomAccessStream();
        var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask().GetAwaiter().GetResult();
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, bottom - top, 96, 96, pixels);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

        var cropped = new byte[output.Size];
        using var stream = output.GetInputStreamAt(0).AsStreamForRead();
        stream.ReadExactly(cropped);
        return cropped;
    }

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sbservices_get_home_screen_wallpaper_pngdata(IntPtr client, out IntPtr pngdata, out ulong pngsize);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int property_list_service_client_new(IntPtr device, IntPtr service, out IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int property_list_service_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int property_list_service_send_binary_plist(IntPtr client, IntPtr plist);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int property_list_service_receive_plist_with_timeout(IntPtr client, out IntPtr plist, uint timeoutMs);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr plist_dict_get_item(IntPtr dict, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_get_data_val(IntPtr node, out IntPtr value, out ulong length);
}
