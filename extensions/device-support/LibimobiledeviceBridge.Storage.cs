using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rise.DeviceSupport;

// How an iOS device's storage is used, measured the way iTunes and Finder measure it.
internal static partial class LibimobiledeviceBridge
{
    private const string AirTrafficControlService = "com.apple.atc";
    private const uint AtcReceiveTimeoutMs = 2000;
    private const int AtcMaxMessages = 8;
    private const int AtcMaxMessageBytes = 16 * 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct LockdownServiceDescriptor
    {
        public ushort Port;
        public byte SslEnabled;
        public IntPtr Identifier;
    }

    // AirTrafficControl, the service iTunes syncs through, sends an AssetMetrics message as soon as a host connects.
    // Null when it does not answer: the device's own estimate is used then.
    private static string? ReadAssetMetrics(IntPtr device, IntPtr lockdown)
    {
        IntPtr descriptor = IntPtr.Zero;
        IntPtr connection = IntPtr.Zero;
        try
        {
            if (lockdownd_start_service(lockdown, AirTrafficControlService, out descriptor) != 0 || descriptor == IntPtr.Zero)
                return null;
            var service = Marshal.PtrToStructure<LockdownServiceDescriptor>(descriptor);
            if (idevice_connect(device, service.Port, out connection) != 0 || connection == IntPtr.Zero)
                return null;
            if (service.SslEnabled != 0 && idevice_connection_enable_ssl(connection) != 0)
                return null;

            // Only listens: the host never asks to sync, so nothing changes on the device.
            for (var i = 0; i < AtcMaxMessages; i++)
            {
                if (ReceiveAtcMessage(connection) is not { } message) return null;
                if (message.Command == "AssetMetrics") return message.Xml;
            }
            return null;
        }
        catch (Exception ex)
        {
            // The device's own estimate is used instead.
            Debug.WriteLine($"AirTrafficControl storage report failed: {ex}");
            return null;
        }
        finally
        {
            if (connection != IntPtr.Zero) idevice_disconnect(connection);
            if (descriptor != IntPtr.Zero) lockdownd_service_descriptor_free(descriptor);
        }
    }

    // Frames are a 4-byte little-endian length followed by a binary plist dictionary.
    private static (string? Command, string Xml)? ReceiveAtcMessage(IntPtr connection)
    {
        if (ReceiveExact(connection, 4) is not { } header) return null;
        var length = BitConverter.ToInt32(header, 0);
        if (length <= 0 || length > AtcMaxMessageBytes || ReceiveExact(connection, length) is not { } body) return null;

        plist_from_bin(body, (uint)body.Length, out var plist);
        if (plist == IntPtr.Zero) return null;
        try
        {
            return (PlistString(plist_dict_get_item(plist, "Command")), PlistToXmlString(plist));
        }
        finally
        {
            plist_free(plist);
        }
    }

    private static byte[]? ReceiveExact(IntPtr connection, int count)
    {
        var buffer = new byte[count];
        var received = 0;
        while (received < count)
        {
            var chunk = new byte[count - received];
            if (idevice_connection_receive_timeout(connection, chunk, (uint)chunk.Length, out var read, AtcReceiveTimeoutMs) != 0 || read == 0)
                return null;
            Array.Copy(chunk, 0, buffer, received, (int)read);
            received += (int)read;
        }
        return buffer;
    }

    // The factory domain adds per-category sizes (photos, media) to the capacity figures of the plain one. A device
    // without it can answer with an empty dictionary.
    private static string? ReadDiskUsage(IntPtr lockdown) =>
        ReadLockdownXml(lockdown, "com.apple.disk_usage.factory") is { } factory && factory.Contains("<key>", StringComparison.Ordinal)
            ? factory
            : ReadLockdownXml(lockdown, "com.apple.disk_usage");

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_start_service(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string identifier, out IntPtr service);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_service_descriptor_free(IntPtr service);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_connect(IntPtr device, ushort port, out IntPtr connection);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_disconnect(IntPtr connection);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_connection_enable_ssl(IntPtr connection);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_connection_receive_timeout(IntPtr connection, byte[] data, uint length, out uint received, uint timeout);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_from_bin(byte[] data, uint length, out IntPtr plist);
}
