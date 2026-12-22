using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Rise.DeviceSupport;

internal sealed record AppleIosDiskUsage(
    long TotalBytes,
    long FreeBytes,
    long AudioBytes,
    long VideoBytes,
    long PhotoBytes,
    long AppBytes,
    long DocumentsBytes,
    long BookBytes,
    long OtherBytes);

internal sealed record AppleIosBatteryInfo(
    int LevelPercent,
    bool IsCharging,
    bool ExternalConnected);

internal sealed record AppleIosTelemetry(
    AppleIosDiskUsage? DiskUsage,
    AppleIosBatteryInfo? Battery,
    IReadOnlyList<AppleDeviceAppItem> Apps,
    byte[]? WallpaperPng = null,
    string BuildVersion = "");

/// <summary>
/// Queries paired iOS/iPadOS telemetry (disk usage breakdown, battery/charging, and installed apps)
/// using the bundled libimobiledevice-1.0.dll and libplist-2.0.dll libraries.
/// </summary>
internal static partial class LibimobiledeviceBridge
{
    private const uint LoadWithAlteredSearchPath = 0x00000008;
    // The name the device sees this host under.
    private const string ClientLabel = "RiseMediaPlayer";
    private static readonly bool LibrariesReady = InitializeNativeLibraries();

    private static bool InitializeNativeLibraries()
    {
        try
        {
            var asmDir = Path.GetDirectoryName(typeof(LibimobiledeviceBridge).Assembly.Location);
            if (string.IsNullOrEmpty(asmDir)) return false;

            var imobilePath = Path.Combine(asmDir, "libimobiledevice-1.0.dll");
            var plistPath = Path.Combine(asmDir, "libplist-2.0.dll");
            if (!File.Exists(imobilePath) || !File.Exists(plistPath))
                return false;

            var hPlist = LoadLibraryExW(plistPath, IntPtr.Zero, LoadWithAlteredSearchPath);
            var hImobile = LoadLibraryExW(imobilePath, IntPtr.Zero, LoadWithAlteredSearchPath);
            if (hPlist == IntPtr.Zero || hImobile == IntPtr.Zero)
                return false;

            NativeLibrary.SetDllImportResolver(typeof(LibimobiledeviceBridge).Assembly, (name, _, _) =>
            {
                if (name == "libimobiledevice-1.0") return hImobile;
                if (name == "libplist-2.0") return hPlist;
                return IntPtr.Zero;
            });
            return true;
        }
        catch (Exception ex)
        {
            // An exception here would poison the type, so iOS details are simply unavailable.
            Debug.WriteLine($"libimobiledevice could not be loaded: {ex}");
            return false;
        }
    }

    public static AppleIosTelemetry QueryTelemetry(string? udid)
    {
        if (!LibrariesReady)
            return new AppleIosTelemetry(null, null, Array.Empty<AppleDeviceAppItem>());

        IntPtr device = IntPtr.Zero;
        IntPtr lockdown = IntPtr.Zero;
        try
        {
            var normalizedUdid = NormalizeUdid(udid);
            if (!TryOpenDevice(normalizedUdid, out device))
                return new AppleIosTelemetry(null, null, Array.Empty<AppleDeviceAppItem>());

            if (lockdownd_client_new_with_handshake(device, out lockdown, ClientLabel) != 0 || lockdown == IntPtr.Zero)
            {
                if (lockdownd_client_new(device, out var plainClient, ClientLabel) == 0 && plainClient != IntPtr.Zero)
                {
                    lockdownd_pair(plainClient, IntPtr.Zero);
                    lockdownd_client_free(plainClient);
                    if (lockdownd_client_new_with_handshake(device, out lockdown, ClientLabel) != 0 || lockdown == IntPtr.Zero)
                        return new AppleIosTelemetry(null, null, Array.Empty<AppleDeviceAppItem>());
                }
                else
                {
                    return new AppleIosTelemetry(null, null, Array.Empty<AppleDeviceAppItem>());
                }
            }

            var diskUsage = ReadAssetMetrics(device, lockdown);
            var lockdownReport = diskUsage is null ? ReadDiskUsage(lockdown) : null;
            var battery = ReadBattery(lockdown);
            var iosMajor = ParseMajorVersion(ReadLockdownString(lockdown, "ProductVersion"));
            var buildVersion = ReadLockdownString(lockdown, "BuildVersion") ?? string.Empty;

            lockdownd_client_free(lockdown);
            lockdown = IntPtr.Zero;

            (IReadOnlyList<AppleDeviceAppItem> Apps, long StaticBytes, long DynamicBytes) appResult = (Array.Empty<AppleDeviceAppItem>(), 0, 0);
            (long AudioBytes, long VideoBytes) afcResult = (0, 0);
            byte[]? wallpaperPng = null;

            System.Threading.Tasks.Parallel.Invoke(
                () => appResult = ReadInstalledApps(device),
                // The media folders are only measured when AirTrafficControl gave no breakdown.
                () => { if (lockdownReport is not null) afcResult = ReadAfcMediaUsageOnNewConnection(normalizedUdid); },
                () => wallpaperPng = ReadWallpaper(normalizedUdid, iosMajor));

            var (apps, appStaticBytes, appDynamicBytes) = appResult;
            if (lockdownReport is not null)
                diskUsage = EstimateCategories(lockdownReport, (appStaticBytes, appDynamicBytes), afcResult);
            return new AppleIosTelemetry(diskUsage, battery, apps, wallpaperPng, buildVersion);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Device telemetry failed: {ex}");
            return new AppleIosTelemetry(null, null, Array.Empty<AppleDeviceAppItem>());
        }
        finally
        {
            if (lockdown != IntPtr.Zero) lockdownd_client_free(lockdown);
            if (device != IntPtr.Zero) idevice_free(device);
        }
    }

    public static (ulong? TotalBytes, ulong? FreeBytes) TryQueryDiskCapacity(string? udid)
    {
        if (!LibrariesReady) return (null, null);
        IntPtr device = IntPtr.Zero;
        IntPtr lockdown = IntPtr.Zero;
        try
        {
            if (!TryOpenDevice(udid, out device))
                return (null, null);

            if (lockdownd_client_new_with_handshake(device, out lockdown, ClientLabel) != 0 || lockdown == IntPtr.Zero)
                return (null, null);

            var disk = ReadStorage(device, lockdown);
            return disk is not null
                ? ((ulong)Math.Max(0, disk.TotalBytes), (ulong)Math.Max(0, disk.FreeBytes))
                : (null, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Device capacity query failed: {ex}");
            return (null, null);
        }
        finally
        {
            if (lockdown != IntPtr.Zero) lockdownd_client_free(lockdown);
            if (device != IntPtr.Zero) idevice_free(device);
        }
    }

    public static bool RenameDevice(string? udid, string newName)
    {
        if (!LibrariesReady || string.IsNullOrWhiteSpace(newName)) return false;
        IntPtr device = IntPtr.Zero;
        IntPtr lockdown = IntPtr.Zero;
        IntPtr namePlist = IntPtr.Zero;
        try
        {
            if (!TryOpenDevice(udid, out device))
                return false;

            if (lockdownd_client_new_with_handshake(device, out lockdown, ClientLabel) != 0 || lockdown == IntPtr.Zero)
                return false;

            namePlist = plist_new_string(newName.Trim());
            if (namePlist == IntPtr.Zero) return false;
            var rc = lockdownd_set_value(lockdown, null, "DeviceName", namePlist);
            namePlist = IntPtr.Zero; // lockdownd_set_value takes ownership and frees the plist
            return rc == 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Device rename failed: {ex}");
            return false;
        }
        finally
        {
            if (namePlist != IntPtr.Zero) plist_free(namePlist);
            if (lockdown != IntPtr.Zero) lockdownd_client_free(lockdown);
            if (device != IntPtr.Zero) idevice_free(device);
        }
    }

    // A top-level lockdown value that is a string, such as ProductVersion ("27.3") or BuildVersion ("24D60").
    private static string? ReadLockdownString(IntPtr lockdown, string key)
    {
        if (lockdownd_get_value(lockdown, null, key, out var plist) != 0 || plist == IntPtr.Zero)
            return null;
        try
        {
            var value = ApplePlist.ParseRoot(PlistToXmlString(plist))?.Element("string")?.Value.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        finally { plist_free(plist); }
    }

    private static int? ParseMajorVersion(string? version) =>
        int.TryParse(version?.Split('.')[0], out var major) ? major : null;

    private static (long AudioBytes, long VideoBytes) ReadAfcMediaUsageOnNewConnection(string? udid)
    {
        if (!TryOpenDevice(udid, out var device)) return (0, 0);
        try { return ReadAfcMediaUsage(device); }
        finally { idevice_free(device); }
    }

    private static AppleIosBatteryInfo? ReadBattery(IntPtr lockdown)
    {
        if (lockdownd_get_value(lockdown, "com.apple.mobile.battery", null, out var plist) != 0 || plist == IntPtr.Zero)
            return null;

        try
        {
            var dict = PlistToFlatDict(plist);
            if (!dict.TryGetValue("BatteryCurrentCapacity", out var capStr) || !int.TryParse(capStr, out var level))
                return null;

            var isCharging = dict.TryGetValue("BatteryIsCharging", out var chStr) && chStr.Equals("true", StringComparison.OrdinalIgnoreCase);
            var extConnected = dict.TryGetValue("ExternalConnected", out var extStr) && extStr.Equals("true", StringComparison.OrdinalIgnoreCase);
            return new AppleIosBatteryInfo(Math.Clamp(level, 0, 100), isCharging, extConnected);
        }
        finally
        {
            plist_free(plist);
        }
    }

    private static (IReadOnlyList<AppleDeviceAppItem> Apps, long StaticBytes, long DynamicBytes) ReadInstalledApps(IntPtr device)
    {
        var apps = new List<AppleDeviceAppItem>();
        long staticTotal = 0;
        long dynamicTotal = 0;
        IntPtr instproxy = IntPtr.Zero;
        IntPtr opts = IntPtr.Zero;
        IntPtr result = IntPtr.Zero;

        try
        {
            if (instproxy_client_start_service(device, out instproxy, ClientLabel) != 0 || instproxy == IntPtr.Zero)
                return (apps, 0, 0);

            opts = plist_new_dict();
            plist_dict_set_item(opts, "ApplicationType", plist_new_string("User"));
            var attrs = plist_new_array();
            foreach (var attr in new[] { "CFBundleIdentifier", "CFBundleDisplayName", "CFBundleName", "CFBundleShortVersionString", "CFBundleVersion", "StaticDiskUsage", "DynamicDiskUsage", "UIFileSharingEnabled" })
                plist_array_append_item(attrs, plist_new_string(attr));
            plist_dict_set_item(opts, "ReturnAttributes", attrs);

            if (instproxy_browse(instproxy, opts, out result) != 0 || result == IntPtr.Zero)
                return (apps, 0, 0);

            var array = ApplePlist.ParseRoot(PlistToXmlString(result))?.Element("array");
            if (array is null) return (apps, 0, 0);

            foreach (var appDict in array.Elements("dict"))
            {
                var flat = ApplePlist.ReadFlatDict(appDict);
                staticTotal += GetLong(flat, "StaticDiskUsage");
                dynamicTotal += GetLong(flat, "DynamicDiskUsage");
                var bundleId = flat.TryGetValue("CFBundleIdentifier", out var bid) ? bid : string.Empty;
                var name = flat.TryGetValue("CFBundleDisplayName", out var dn) && !string.IsNullOrWhiteSpace(dn) ? dn
                    : flat.TryGetValue("CFBundleName", out var bn) && !string.IsNullOrWhiteSpace(bn) ? bn
                    : bundleId;
                var version = flat.TryGetValue("CFBundleShortVersionString", out var sv) && !string.IsNullOrWhiteSpace(sv) ? sv
                    : flat.TryGetValue("CFBundleVersion", out var bv) ? bv
                    : string.Empty;

                var sharesFiles = flat.TryGetValue("UIFileSharingEnabled", out var sharing) && sharing == "true";

                if (!string.IsNullOrWhiteSpace(name))
                    apps.Add(new AppleDeviceAppItem(name, bundleId, version, sharesFiles));
            }

            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception ex)
        {
            // Runs beside the wallpaper and media reads, which must not be lost with it. Apps read so far are kept.
            Debug.WriteLine($"App list failed: {ex}");
        }
        finally
        {
            if (result != IntPtr.Zero) plist_free(result);
            if (opts != IntPtr.Zero) plist_free(opts);
            if (instproxy != IntPtr.Zero) instproxy_client_free(instproxy);
        }

        return (apps, staticTotal, dynamicTotal);
    }

    private static (long AudioBytes, long VideoBytes) ReadAfcMediaUsage(IntPtr device)
    {
        IntPtr afc = IntPtr.Zero;
        long audio = 0, video = 0;

        try
        {
            if (afc_client_start_service(device, out afc, ClientLabel) != 0 || afc == IntPtr.Zero)
                return (0, 0);

            WalkAfcDirectory(afc, "/iTunes_Control/Music", ref audio, ref video);
            WalkAfcDirectory(afc, "/Recordings", ref audio, ref video);
            WalkAfcDirectory(afc, "/Podcasts", ref audio, ref video);
        }
        catch (Exception ex)
        {
            // Runs beside the app list and wallpaper reads, which must not be lost with it. Sizes added so far are kept.
            Debug.WriteLine($"Media folder measurement failed: {ex}");
        }
        finally
        {
            if (afc != IntPtr.Zero) afc_client_free(afc);
        }

        return (audio, video);
    }

    private static void WalkAfcDirectory(IntPtr afc, string path, ref long audio, ref long video)
    {
        if (afc_read_directory(afc, path, out var listPtr) != 0 || listPtr == IntPtr.Zero)
            return;

        try
        {
            for (var idx = 0; ; idx++)
            {
                var entryPtr = Marshal.ReadIntPtr(listPtr, idx * IntPtr.Size);
                if (entryPtr == IntPtr.Zero) break;

                var name = Marshal.PtrToStringUTF8(entryPtr);
                if (string.IsNullOrEmpty(name) || name is "." or "..") continue;

                var fullPath = $"{path}/{name}";
                if (ReadAfcFileInfo(afc, fullPath) is not { } info) continue;

                if (info.IsFolder)
                    WalkAfcDirectory(afc, fullPath, ref audio, ref video);
                else if (Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov")
                    video += info.Size;
                else
                    audio += info.Size;
            }
        }
        finally
        {
            afc_dictionary_free(listPtr);
        }
    }

    private static string? NormalizeUdid(string? udid)
    {
        if (string.IsNullOrWhiteSpace(udid)) return null;
        var clean = udid.Trim();
        if (!clean.Contains('-') && clean.Length == 24)
            return $"{clean[..8]}-{clean[8..]}";
        return clean;
    }

    private static Dictionary<string, string> PlistToFlatDict(IntPtr plist) =>
        ApplePlist.ParseFlatDict(PlistToXmlString(plist));

    private static string PlistToXmlString(IntPtr plist)
    {
        plist_to_xml(plist, out var xmlPtr, out var len);
        if (xmlPtr == IntPtr.Zero || len == 0) return string.Empty;
        try
        {
            var bytes = new byte[len];
            Marshal.Copy(xmlPtr, bytes, 0, (int)len);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            plist_mem_free(xmlPtr);
        }
    }

    private static long GetLong(Dictionary<string, string> dict, string key) =>
        dict.TryGetValue(key, out var raw) && long.TryParse(raw, out var val) ? Math.Max(0, val) : 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_new(out IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string? udid);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int idevice_free(IntPtr device);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_client_new(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_client_new_with_handshake(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_pair(IntPtr client, IntPtr pair_record);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_get_value(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string? domain, [MarshalAs(UnmanagedType.LPUTF8Str)] string? key, out IntPtr value);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_set_value(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string? domain, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, IntPtr value);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sbservices_client_start_service(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sbservices_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int lockdownd_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int instproxy_client_start_service(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int instproxy_browse(IntPtr client, IntPtr client_options, out IntPtr result);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int instproxy_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_client_start_service(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_read_directory(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr dir_list);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_get_file_info(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr info_list);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_dictionary_free(IntPtr dictionary);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_to_xml(IntPtr plist, out IntPtr plist_xml, out uint length);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_mem_free(IntPtr ptr);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_free(IntPtr plist);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr plist_new_dict();

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr plist_new_array();

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_array_append_item(IntPtr array, IntPtr item);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr plist_new_string([MarshalAs(UnmanagedType.LPUTF8Str)] string val);

    [DllImport("libplist-2.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void plist_dict_set_item(IntPtr dict, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, IntPtr item);
}
