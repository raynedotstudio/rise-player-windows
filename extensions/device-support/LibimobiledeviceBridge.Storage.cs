using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace Rise.DeviceSupport;

// How an iOS device's storage is used, measured the way iTunes and Finder measure it.
internal static partial class LibimobiledeviceBridge
{
    private const string AirTrafficControlService = "com.apple.atc";
    private const uint AtcReceiveTimeoutMs = 2000;
    private const int AtcMaxMessages = 8;
    private const int AtcMaxMessageBytes = 16 * 1024 * 1024;

    // Media kinds AirTrafficControl reports that are video; every other kind counts as audio.
    private static readonly HashSet<string> AtcVideoKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Movie", "TVEpisode", "MusicVideo", "VideoPodcast", "HomeVideo", "ITunesUVideo",
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct LockdownServiceDescriptor
    {
        public ushort Port;
        public byte SslEnabled;
        public IntPtr Identifier;
    }

    // The device's storage as iTunes shows it, or the lockdown estimate when AirTrafficControl does not answer.
    private static AppleIosDiskUsage? ReadStorage(IntPtr device, IntPtr lockdown) =>
        ReadAssetMetrics(device, lockdown) ?? ReadDiskUsage(lockdown);

    // AirTrafficControl, the service iTunes syncs through, sends an AssetMetrics message as soon as a host connects.
    // Each category is its physical size less what iOS can purge (iCloud-optimised photos, caches, streamed music);
    // free space includes all purgeable space, and Other is what no category accounts for (system, logs, caches).
    private static AppleIosDiskUsage? ReadAssetMetrics(IntPtr device, IntPtr lockdown)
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
                if (DictValue(message, "Command")?.Value == "AssetMetrics")
                    return DictValue(message, "Params") is { } metrics ? ParseAssetMetrics(metrics) : null;
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (connection != IntPtr.Zero) idevice_disconnect(connection);
            if (descriptor != IntPtr.Zero) lockdownd_service_descriptor_free(descriptor);
        }
    }

    private static AppleIosDiskUsage? ParseAssetMetrics(XElement metrics)
    {
        var total = Integer(metrics, "_PhysicalSize");
        if (total <= 0) return null;
        var free = Integer(metrics, "_FreeSize") + Integer(metrics, "_PurgeableSize");

        long audio = Retained(DictValue(metrics, "Ringtone")), video = 0;
        foreach (var (kind, value) in DictEntries(DictValue(metrics, "Media")))
        {
            if (AtcVideoKinds.Contains(kind)) video += Retained(value);
            else audio += Retained(value);
        }
        var photos = Retained(DictValue(metrics, "Photo"));
        var apps = Retained(DictValue(metrics, "Application"));
        var documents = Retained(DictValue(metrics, "UserData"));
        var books = Retained(DictValue(metrics, "Book"));
        var other = Math.Max(0, total - free - audio - video - photos - apps - documents - books);
        return new AppleIosDiskUsage(total, Math.Min(free, total), audio, video, photos, apps, documents, books, other);
    }

    // A category is measured itself, or split into kinds (Photo into CameraRoll and synced photos) that are added up.
    private static long Retained(XElement? category)
    {
        if (category is null) return 0;
        if (DictValue(category, "_PhysicalSize") is not null)
            return Math.Max(0, Integer(category, "_PhysicalSize") - Integer(category, "_PurgeableSize"));
        return DictEntries(category).Sum(entry => Retained(entry.Value));
    }

    // Frames are a 4-byte little-endian length followed by a binary plist dictionary.
    private static XElement? ReceiveAtcMessage(IntPtr connection)
    {
        if (ReceiveExact(connection, 4) is not { } header) return null;
        var length = BitConverter.ToInt32(header, 0);
        if (length <= 0 || length > AtcMaxMessageBytes || ReceiveExact(connection, length) is not { } body) return null;

        plist_from_bin(body, (uint)body.Length, out var plist);
        if (plist == IntPtr.Zero) return null;
        try
        {
            var xml = PlistToXmlString(plist);
            using var reader = XmlReader.Create(new StringReader(xml), PlistReaderSettings);
            return XDocument.Load(reader).Root?.Element("dict");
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

    // Lockdown's own report, for devices whose AirTrafficControl does not answer. It has no purgeable sizes, so its
    // free space is what a restore would leave, and categories it lacks are filled in by EstimateCategories.
    private static AppleIosDiskUsage? ReadDiskUsage(IntPtr lockdown)
    {
        // The factory domain adds per-category sizes (photos, media) to the capacity figures of the plain one.
        var dict = ReadLockdownDict(lockdown, "com.apple.disk_usage.factory") ?? ReadLockdownDict(lockdown, "com.apple.disk_usage");
        if (dict is null) return null;

        var dataCapacity = GetLong(dict, "TotalDataCapacity");
        var systemCapacity = GetLong(dict, "TotalSystemCapacity");
        var total = dataCapacity > 0 && systemCapacity > 0 ? dataCapacity + systemCapacity
            : GetLong(dict, "TotalDiskCapacity") is > 0 and var disk ? disk
            : dataCapacity;
        if (total <= 0) return null;

        var free = GetLong(dict, "AmountRestoreAvailable") is > 0 and var restore ? restore
            : GetLong(dict, "AmountDataAvailable") is > 0 and var data ? data
            : GetLong(dict, "TotalDataAvailable");
        var audio = GetLong(dict, "AudioUsage");
        var video = GetLong(dict, "VideoUsage");
        if (audio == 0 && video == 0)
            audio = GetLong(dict, "MediaUsage");
        var photos = GetLong(dict, "PhotoUsage");
        var apps = GetLong(dict, "MobileApplicationUsage");
        return new AppleIosDiskUsage(total, Math.Min(free, total), audio, video, photos, apps, DocumentsBytes: 0, BookBytes: 0, OtherBytes: 0);
    }

    // Completes lockdown's report with what the app list and the device's media folders show:
    // apps are their bundles, documents are the apps' data, and Other is the rest of the used space.
    private static AppleIosDiskUsage EstimateCategories(
        AppleIosDiskUsage report,
        (long StaticBytes, long DynamicBytes) apps,
        (long AudioBytes, long VideoBytes, long PhotoBytes) media)
    {
        var used = Math.Max(0, report.TotalBytes - report.FreeBytes);
        var audio = media.AudioBytes > 0 ? media.AudioBytes : report.AudioBytes;
        var video = media.VideoBytes > 0 ? media.VideoBytes : report.VideoBytes;
        var photos = media.PhotoBytes > 0 ? media.PhotoBytes : report.PhotoBytes;
        var appBytes = apps.StaticBytes > 0 ? apps.StaticBytes : report.AppBytes;
        var documents = Math.Min(apps.DynamicBytes, Math.Max(0, used - audio - video - photos - appBytes));
        var other = Math.Max(0, used - audio - video - photos - appBytes - documents);
        return report with
        {
            AudioBytes = audio,
            VideoBytes = video,
            PhotoBytes = photos,
            AppBytes = appBytes,
            DocumentsBytes = documents,
            OtherBytes = other,
        };
    }

    private static Dictionary<string, string>? ReadLockdownDict(IntPtr lockdown, string domain)
    {
        if (lockdownd_get_value(lockdown, domain, null, out var plist) != 0 || plist == IntPtr.Zero)
            return null;
        try
        {
            var dict = PlistToFlatDict(plist);
            return dict.Count > 0 ? dict : null;
        }
        finally
        {
            plist_free(plist);
        }
    }

    private static IEnumerable<(string Key, XElement Value)> DictEntries(XElement? dict)
    {
        if (dict is null) yield break;
        string? key = null;
        foreach (var element in dict.Elements())
        {
            if (element.Name == "key") key = element.Value;
            else if (key is not null)
            {
                yield return (key, element);
                key = null;
            }
        }
    }

    private static XElement? DictValue(XElement dict, string key) =>
        DictEntries(dict).FirstOrDefault(entry => entry.Key == key).Value;

    private static long Integer(XElement dict, string key) =>
        DictValue(dict, key) is { Name.LocalName: "integer" } value && long.TryParse(value.Value, out var number) ? Math.Max(0, number) : 0;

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
