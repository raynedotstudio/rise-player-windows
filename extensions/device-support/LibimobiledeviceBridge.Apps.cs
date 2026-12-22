using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Rise.DeviceSupport;

// A file or folder in an app's shared Documents folder.
internal sealed record AppleAppFileEntry(string Name, string Path, bool IsFolder, long Size, DateTimeOffset? Modified);

// Installed apps' icons, and the shared Documents folders iTunes File Sharing shows.
internal static partial class LibimobiledeviceBridge
{
    private const int MaxIconBytes = 4 * 1024 * 1024;

    // Reads each app's home screen icon from SpringBoard over one connection, reporting each as it arrives.
    public static void ReadAppIcons(string? udid, IEnumerable<string> bundleIds, Action<string, byte[]> onIcon, CancellationToken cancellationToken)
    {
        if (!LibrariesReady) return;
        IntPtr device = IntPtr.Zero;
        IntPtr springboard = IntPtr.Zero;
        try
        {
            if (!TryOpenDevice(udid, out device) ||
                sbservices_client_start_service(device, out springboard, ClientLabel) != 0 || springboard == IntPtr.Zero)
                return;

            foreach (var bundleId in bundleIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadIcon(springboard, bundleId) is { } png)
                    onIcon(bundleId, png);
            }
        }
        finally
        {
            if (springboard != IntPtr.Zero) sbservices_client_free(springboard);
            if (device != IntPtr.Zero) idevice_free(device);
        }
    }

    private static byte[]? ReadIcon(IntPtr springboard, string bundleId)
    {
        IntPtr png = IntPtr.Zero;
        try
        {
            if (sbservices_get_icon_pngdata(springboard, bundleId, out png, out var size) != 0 ||
                png == IntPtr.Zero || size == 0 || size > MaxIconBytes)
                return null;
            var bytes = new byte[(int)size];
            Marshal.Copy(png, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            if (png != IntPtr.Zero) plist_mem_free(png);
        }
    }

    // Opens an app's shared Documents folder, or returns null when the app does not share files or the device refuses.
    public static AppDocuments? OpenAppDocuments(string? udid, string bundleId) =>
        LibrariesReady ? AppDocuments.Open(udid, bundleId) : null;

    private static bool TryOpenDevice(string? udid, out IntPtr device)
    {
        var normalized = NormalizeUdid(udid);
        if (!string.IsNullOrEmpty(normalized) && idevice_new(out device, normalized) == 0 && device != IntPtr.Zero)
            return true;
        return idevice_new(out device, null) == 0 && device != IntPtr.Zero;
    }

    private static (bool IsFolder, long Size, DateTimeOffset? Modified)? ReadAfcFileInfo(IntPtr afc, string path)
    {
        if (afc_get_file_info(afc, path, out var info) != 0 || info == IntPtr.Zero) return null;
        try
        {
            bool isFolder = false;
            long size = 0;
            DateTimeOffset? modified = null;
            // A null-terminated list of alternating keys and values.
            for (var i = 0; Marshal.ReadIntPtr(info, i * IntPtr.Size) is var keyPtr && keyPtr != IntPtr.Zero; i += 2)
            {
                var value = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(info, (i + 1) * IntPtr.Size));
                switch (Marshal.PtrToStringUTF8(keyPtr))
                {
                    case "st_ifmt": isFolder = value == "S_IFDIR"; break;
                    case "st_size": long.TryParse(value, out size); break;
                    case "st_mtime" when long.TryParse(value, out var ns):
                        modified = DateTimeOffset.FromUnixTimeMilliseconds(ns / 1_000_000);
                        break;
                }
            }
            return (isFolder, size, modified);
        }
        finally
        {
            afc_dictionary_free(info);
        }
    }

    // One app's Documents folder, reached through house_arrest as iTunes does. Paths are device paths under /Documents.
    // A session holds one AFC connection, which is not thread-safe: callers run one operation at a time.
    internal sealed class AppDocuments : IDisposable
    {
        public const string RootPath = "/Documents";
        private const int TransferChunkBytes = 1024 * 1024;
        private const int AfcReadOnly = 1;   // AFC_FOPEN_RDONLY, "r"
        private const int AfcWriteOnly = 3;  // AFC_FOPEN_WRONLY, "w": creates or truncates

        private IntPtr device;
        private IntPtr houseArrest;
        private IntPtr afc;

        private AppDocuments(IntPtr device, IntPtr houseArrest, IntPtr afc)
        {
            this.device = device;
            this.houseArrest = houseArrest;
            this.afc = afc;
        }

        public static AppDocuments? Open(string? udid, string bundleId)
        {
            IntPtr device = IntPtr.Zero, houseArrest = IntPtr.Zero, afc = IntPtr.Zero;
            try
            {
                if (!TryOpenDevice(udid, out device) ||
                    house_arrest_client_start_service(device, out houseArrest, ClientLabel) != 0 || houseArrest == IntPtr.Zero ||
                    house_arrest_send_command(houseArrest, "VendDocuments", bundleId) != 0 ||
                    !CommandSucceeded(houseArrest) ||
                    afc_client_new_from_house_arrest_client(houseArrest, out afc) != 0 || afc == IntPtr.Zero)
                {
                    Release(device, houseArrest, afc);
                    return null;
                }
                return new AppDocuments(device, houseArrest, afc);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"App documents could not be opened: {ex}");
                Release(device, houseArrest, afc);
                return null;
            }
        }

        public IReadOnlyList<AppleAppFileEntry> List(string folder)
        {
            var entries = new List<AppleAppFileEntry>();
            if (afc_read_directory(afc, folder, out var names) != 0 || names == IntPtr.Zero)
                throw new IOException($"Could not read {folder}.");
            try
            {
                for (var i = 0; Marshal.ReadIntPtr(names, i * IntPtr.Size) is var namePtr && namePtr != IntPtr.Zero; i++)
                {
                    var name = Marshal.PtrToStringUTF8(namePtr);
                    if (string.IsNullOrEmpty(name) || name is "." or "..") continue;
                    var path = $"{folder.TrimEnd('/')}/{name}";
                    if (ReadAfcFileInfo(afc, path) is { } info)
                        entries.Add(new AppleAppFileEntry(name, path, info.IsFolder, info.Size, info.Modified));
                }
            }
            finally
            {
                afc_dictionary_free(names);
            }
            entries.Sort((a, b) => a.IsFolder != b.IsFolder
                ? (a.IsFolder ? -1 : 1)
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return entries;
        }

        // Copies a file, or a folder and everything in it, into the local folder.
        public void Download(AppleAppFileEntry entry, string localFolder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(localFolder, ToLocalName(entry.Name));
            if (entry.IsFolder)
            {
                Directory.CreateDirectory(target);
                foreach (var child in List(entry.Path))
                    Download(child, target, cancellationToken);
                return;
            }

            var handle = OpenFile(entry.Path, AfcReadOnly);
            try
            {
                using var output = File.Create(target);
                var buffer = new byte[TransferChunkBytes];
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (afc_file_read(afc, handle, buffer, (uint)buffer.Length, out var read) != 0)
                        throw new IOException($"Could not read {entry.Name}.");
                    if (read == 0) break;
                    output.Write(buffer, 0, (int)read);
                }
            }
            finally
            {
                afc_file_close(afc, handle);
            }
        }

        // iOS allows names Windows does not. A backslash or colon would also let a name lead outside the chosen folder.
        private static string ToLocalName(string name) =>
            string.Join('_', name.Split(Path.GetInvalidFileNameChars()));

        // Copies a local file into a folder on the device, replacing a file of the same name.
        public void Upload(string localPath, string folder, CancellationToken cancellationToken)
        {
            // Opened first: opening the device file empties it, which must not happen when there is nothing to copy.
            using var input = File.OpenRead(localPath);
            var handle = OpenFile($"{folder.TrimEnd('/')}/{Path.GetFileName(localPath)}", AfcWriteOnly);
            try
            {
                var buffer = new byte[TransferChunkBytes];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var offset = 0;
                    while (offset < count)
                    {
                        var chunk = offset == 0 ? buffer : buffer[offset..count];
                        if (afc_file_write(afc, handle, chunk, (uint)(count - offset), out var written) != 0 || written == 0)
                            throw new IOException($"Could not write {Path.GetFileName(localPath)}.");
                        offset += (int)written;
                    }
                }
            }
            finally
            {
                afc_file_close(afc, handle);
            }
        }

        public void Delete(AppleAppFileEntry entry)
        {
            if (afc_remove_path_and_contents(afc, entry.Path) != 0)
                throw new IOException($"Could not delete {entry.Name}.");
        }

        public void Dispose()
        {
            Release(device, houseArrest, afc);
            device = houseArrest = afc = IntPtr.Zero;
        }

        private ulong OpenFile(string path, int mode)
        {
            if (afc_file_open(afc, path, mode, out var handle) != 0)
                throw new IOException($"Could not open {Path.GetFileName(path)}.");
            return handle;
        }

        private static bool CommandSucceeded(IntPtr houseArrest)
        {
            if (house_arrest_get_result(houseArrest, out var result) != 0 || result == IntPtr.Zero) return false;
            try
            {
                return PlistToFlatDict(result).TryGetValue("Status", out var status) && status == "Complete";
            }
            finally
            {
                plist_free(result);
            }
        }

        // The AFC client is freed before the house_arrest client it was made from.
        private static void Release(IntPtr device, IntPtr houseArrest, IntPtr afc)
        {
            if (afc != IntPtr.Zero) afc_client_free(afc);
            if (houseArrest != IntPtr.Zero) house_arrest_client_free(houseArrest);
            if (device != IntPtr.Zero) idevice_free(device);
        }
    }

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sbservices_get_icon_pngdata(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string bundleId, out IntPtr pngdata, out ulong pngsize);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int house_arrest_client_start_service(IntPtr device, out IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int house_arrest_send_command(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string command, [MarshalAs(UnmanagedType.LPUTF8Str)] string appid);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int house_arrest_get_result(IntPtr client, out IntPtr dict);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int house_arrest_client_free(IntPtr client);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_client_new_from_house_arrest_client(IntPtr client, out IntPtr afcClient);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_file_open(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, int mode, out ulong handle);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_file_read(IntPtr client, ulong handle, byte[] data, uint length, out uint bytesRead);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_file_write(IntPtr client, ulong handle, byte[] data, uint length, out uint bytesWritten);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_file_close(IntPtr client, ulong handle);

    [DllImport("libimobiledevice-1.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int afc_remove_path_and_contents(IntPtr client, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
}
