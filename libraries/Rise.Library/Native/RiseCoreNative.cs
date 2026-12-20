using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Rise.Library.Native;

public readonly record struct NativeMediaTags(
    string? Title,
    string? Artist,
    string? Album,
    string? Genre,
    uint Year,
    uint TrackNumber,
    TimeSpan Duration,
    double? Rating,
    bool IsVideo,
    byte[]? Artwork);

public static unsafe partial class RiseCoreNative
{
    private const string LibraryName = "rise_core";

    [StructLayout(LayoutKind.Sequential)]
    private struct RiseMediaTagsStruct
    {
        public IntPtr Title;
        public IntPtr Artist;
        public IntPtr Album;
        public IntPtr Genre;
        public uint Year;
        public uint TrackNumber;
        public ulong DurationMs;
        public double Rating;
        public byte HasRating;
        public byte IsVideo;
        public IntPtr ArtworkPtr;
        public nuint ArtworkLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RiseIndexedItemStruct
    {
        public IntPtr Path;
        public IntPtr Name;
        public IntPtr Extension;
        public long SizeBytes;
        public long ModifiedTicks;
        public long CreatedTicks;
        public IntPtr Title;
        public IntPtr Album;
        public IntPtr Artist;
        public IntPtr Genre;
        public uint Year;
        public long DurationMs;
        public double Rating;
        public byte HasRating;
        public uint TrackNumber;
    }

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_read_tags(string path, byte includeArtwork, out RiseMediaTagsStruct outTags);

    [LibraryImport(LibraryName)]
    private static partial void rise_free_tags(ref RiseMediaTagsStruct tags);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_write_tags(
        string path,
        string? title,
        string? artist,
        string? album,
        string? albumArtist,
        string? genre,
        uint trackNumber,
        uint trackCount,
        uint year,
        byte* artworkPtr,
        nuint artworkLen);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr rise_library_open(string dbPath);

    [LibraryImport(LibraryName)]
    private static partial void rise_library_close(IntPtr handle);

    [LibraryImport(LibraryName)]
    private static partial int rise_library_scan(
        IntPtr handle,
        IntPtr* folders,
        nuint folderCount,
        IntPtr* extensions,
        nuint extensionCount,
        out byte outChanged);

    [LibraryImport(LibraryName)]
    private static partial byte rise_library_get_last_indexed(IntPtr handle, out long outTicks);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_library_query_items(
        IntPtr handle,
        nuint offset,
        nuint limit,
        string? search,
        out RiseIndexedItemStruct* outItems,
        out nuint outCount,
        out nuint outTotalCount);

    [LibraryImport(LibraryName)]
    private static partial void rise_library_free_items(RiseIndexedItemStruct* items, nuint count);

    public static bool TryReadTags(string path, bool includeArtwork, out NativeMediaTags tags)
    {
        tags = default;
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (rise_read_tags(path, includeArtwork ? (byte)1 : (byte)0, out var raw) == 0)
            return false;

        try
        {
            byte[]? artwork = null;
            if (raw.ArtworkPtr != IntPtr.Zero && raw.ArtworkLen > 0)
            {
                artwork = new byte[(int)raw.ArtworkLen];
                Marshal.Copy(raw.ArtworkPtr, artwork, 0, artwork.Length);
            }

            tags = new NativeMediaTags(
                Title: Marshal.PtrToStringUTF8(raw.Title),
                Artist: Marshal.PtrToStringUTF8(raw.Artist),
                Album: Marshal.PtrToStringUTF8(raw.Album),
                Genre: Marshal.PtrToStringUTF8(raw.Genre),
                Year: raw.Year,
                TrackNumber: raw.TrackNumber,
                Duration: TimeSpan.FromMilliseconds(raw.DurationMs),
                Rating: raw.HasRating != 0 ? raw.Rating : null,
                IsVideo: raw.IsVideo != 0,
                Artwork: artwork);
            return true;
        }
        finally
        {
            rise_free_tags(ref raw);
        }
    }

    public static bool WriteTags(
        string path,
        string? title,
        string? artist,
        string? album,
        string? albumArtist,
        string? genre,
        uint trackNumber,
        uint trackCount,
        uint year,
        byte[]? artwork)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        fixed (byte* pArt = artwork)
        {
            return rise_write_tags(
                path,
                title,
                artist,
                album,
                albumArtist,
                genre,
                trackNumber,
                trackCount,
                year,
                pArt,
                (nuint)(artwork?.Length ?? 0)) != 0;
        }
    }

    public sealed class LibraryHandle : SafeHandle
    {
        public LibraryHandle(IntPtr handle) : base(IntPtr.Zero, ownsHandle: true) => SetHandle(handle);

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            rise_library_close(handle);
            return true;
        }
    }

    public static LibraryHandle? OpenLibrary(string dbPath)
    {
        var ptr = rise_library_open(dbPath);
        return ptr == IntPtr.Zero ? null : new LibraryHandle(ptr);
    }

    public static bool ScanLibrary(
        LibraryHandle handle,
        IReadOnlyList<string> folders,
        IReadOnlyList<string> extensions,
        out bool changed)
    {
        changed = false;
        var folderPtrs = new IntPtr[folders.Count];
        var extPtrs = new IntPtr[extensions.Count];
        try
        {
            for (var i = 0; i < folders.Count; i++)
                folderPtrs[i] = Marshal.StringToCoTaskMemUTF8(folders[i]);
            for (var i = 0; i < extensions.Count; i++)
                extPtrs[i] = Marshal.StringToCoTaskMemUTF8(extensions[i]);

            fixed (IntPtr* pFolders = folderPtrs)
            fixed (IntPtr* pExts = extPtrs)
            {
                var ok = rise_library_scan(
                    handle.DangerousGetHandle(),
                    pFolders,
                    (nuint)folders.Count,
                    pExts,
                    (nuint)extensions.Count,
                    out var rawChanged);
                changed = rawChanged != 0;
                return ok != 0;
            }
        }
        finally
        {
            foreach (var ptr in folderPtrs) Marshal.ZeroFreeCoTaskMemUTF8(ptr);
            foreach (var ptr in extPtrs) Marshal.ZeroFreeCoTaskMemUTF8(ptr);
        }
    }

    public static DateTimeOffset? GetLastIndexed(LibraryHandle handle)
    {
        if (rise_library_get_last_indexed(handle.DangerousGetHandle(), out var ticks) == 0)
            return null;
        return new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime();
    }

    public static IReadOnlyList<IndexedMediaItem> QueryItems(
        LibraryHandle handle,
        int offset,
        int limit,
        string? search,
        out int totalCount)
    {
        totalCount = 0;
        if (rise_library_query_items(
                handle.DangerousGetHandle(),
                (nuint)Math.Max(0, offset),
                (nuint)Math.Max(0, limit),
                search,
                out var rawItems,
                out var count,
                out var total) == 0)
        {
            return Array.Empty<IndexedMediaItem>();
        }

        totalCount = (int)total;
        try
        {
            var result = new List<IndexedMediaItem>((int)count);
            for (var i = 0; i < (int)count; i++)
            {
                var item = rawItems[i];
                result.Add(new IndexedMediaItem(
                    Path: Marshal.PtrToStringUTF8(item.Path) ?? string.Empty,
                    Name: Marshal.PtrToStringUTF8(item.Name) ?? string.Empty,
                    Extension: Marshal.PtrToStringUTF8(item.Extension) ?? string.Empty,
                    SizeBytes: item.SizeBytes,
                    Modified: new DateTimeOffset(item.ModifiedTicks, TimeSpan.Zero),
                    Title: Marshal.PtrToStringUTF8(item.Title),
                    Album: Marshal.PtrToStringUTF8(item.Album),
                    Artist: Marshal.PtrToStringUTF8(item.Artist),
                    Genre: Marshal.PtrToStringUTF8(item.Genre),
                    Year: item.Year,
                    Duration: TimeSpan.FromMilliseconds(item.DurationMs),
                    Created: new DateTimeOffset(item.CreatedTicks, TimeSpan.Zero),
                    Rating: item.HasRating != 0 ? item.Rating : null,
                    TrackNumber: item.TrackNumber));
            }
            return result;
        }
        finally
        {
            rise_library_free_items(rawItems, count);
        }
    }
}
