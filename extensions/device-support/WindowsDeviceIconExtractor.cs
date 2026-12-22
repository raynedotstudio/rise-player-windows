using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Rise.DeviceSupport;

/// <summary>
/// Extracts 256x256 PNG device icons from Windows' built-in ddores.dll for non-Apple media devices.
/// </summary>
internal static class WindowsDeviceIconExtractor
{
    private const uint LoadLibraryAsDatafile = 0x00000002;
    private static readonly IntPtr RtIcon = new(3);
    private static readonly IntPtr RtGroupIcon = new(14);

    public static int GetResourceId(MediaDeviceKind kind) => kind switch
    {
        MediaDeviceKind.Phone => 2035,
        MediaDeviceKind.Camera => 2555,
        MediaDeviceKind.AudioRecorder => 2014,
        MediaDeviceKind.Zune or MediaDeviceKind.MediaPlayer => 2018,
        _ => 2001,
    };

    public static string ExtractToCache(MediaDeviceKind kind, string cacheDir)
    {
        var resourceId = GetResourceId(kind);
        var target = Path.Combine(cacheDir, $"ddores-{resourceId}.png");
        if (File.Exists(target)) return target;

        var dllPath = Path.Combine(Environment.SystemDirectory, "ddores.dll");
        if (!File.Exists(dllPath)) return string.Empty;

        var hMod = LoadLibraryExW(dllPath, IntPtr.Zero, LoadLibraryAsDatafile);
        if (hMod == IntPtr.Zero) return string.Empty;

        try
        {
            var groupRes = FindResourceW(hMod, new IntPtr(resourceId), RtGroupIcon);
            if (groupRes == IntPtr.Zero) return string.Empty;

            var groupData = ReadResourceBytes(hMod, groupRes);
            if (groupData.Length < 6) return string.Empty;

            var count = BinaryPrimitives.ReadUInt16LittleEndian(groupData.AsSpan(4, 2));
            for (var i = 0; i < count; i++)
            {
                var entryOffset = 6 + i * 14;
                if (entryOffset + 14 > groupData.Length) break;

                var width = groupData[entryOffset];
                var height = groupData[entryOffset + 1];
                if (width != 0 || height != 0) continue;

                var iconId = BinaryPrimitives.ReadUInt16LittleEndian(groupData.AsSpan(entryOffset + 12, 2));
                var iconRes = FindResourceW(hMod, new IntPtr(iconId), RtIcon);
                if (iconRes == IntPtr.Zero) continue;

                var png = ReadResourceBytes(hMod, iconRes);
                if (png.Length >= 8 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47)
                {
                    Directory.CreateDirectory(cacheDir);
                    File.WriteAllBytes(target, png);
                    return target;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The card falls back to a glyph.
            Debug.WriteLine($"Device icon could not be cached: {ex.Message}");
        }
        finally { FreeLibrary(hMod); }

        return string.Empty;
    }

    private static byte[] ReadResourceBytes(IntPtr hMod, IntPtr hResInfo)
    {
        var size = SizeofResource(hMod, hResInfo);
        if (size == 0) return [];
        var hGlobal = LoadResource(hMod, hResInfo);
        if (hGlobal == IntPtr.Zero) return [];
        var ptr = LockResource(hGlobal);
        if (ptr == IntPtr.Zero) return [];

        var buffer = new byte[size];
        Marshal.Copy(ptr, buffer, 0, (int)size);
        return buffer;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hLibModule);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr FindResourceW(IntPtr hModule, IntPtr lpName, IntPtr lpType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LockResource(IntPtr hResData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);
}
