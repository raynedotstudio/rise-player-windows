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

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_normalize_search_text(string? input, byte* outBuf, nuint outCap);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_score_search_entry(
        string? title,
        string? artist,
        string? album,
        string? filename,
        string? normalizedLyrics,
        string normalizedQuery);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_contains_normalized(string? text, string normalizedQuery);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_score_youtube_candidate(
        string trackTitle,
        long trackDurationMs,
        string candidateTitle,
        long candidateDurationMs);

    [LibraryImport(LibraryName)]
    private static partial void rise_bgra_copy_opaque(byte* src, nuint srcStride, byte* dst, nuint width, nuint height);

    [LibraryImport(LibraryName)]
    private static partial int rise_sample_caption_luminance(
        byte* pixels,
        nuint width,
        nuint height,
        double captionLeft,
        double captionWidth,
        double captionHeight,
        double imageWidth,
        double imageHeight,
        double imageLeft,
        double imageTop,
        double tint);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_is_spherical_video_file(string path);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_is_spherical_video_bytes(byte* dataPtr, nuint dataLen, string extension);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_album_match_key(string? input, byte* outBuf, nuint outCap);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_is_same_album(string appleAlbum, string youtubeAlbum);

    [LibraryImport(LibraryName)]
    private static partial int rise_extract_dominant_bgra(
        byte* pixels,
        nuint width,
        nuint height,
        out byte outR,
        out byte outG,
        out byte outB);

    [LibraryImport(LibraryName)]
    private static partial void rise_free_string(IntPtr ptrUtf8);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void rise_normalize_youtube_track(
        string? title,
        string? author,
        out IntPtr outTitle,
        out IntPtr outArtist);

    [LibraryImport(LibraryName)]
    private static partial double rise_resolve_video_aspect(double width, double height, double rotation, double reportedAspect);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_is_apple_music_url(string? url);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_apple_music_lookup_id(string? url, out IntPtr outId);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_parse_spotify_url(string? url, out byte outKind, out IntPtr outId);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_mpv_is_enabled(string? value);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial double rise_mpv_parse_positive(string? value);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int rise_mpv_try_parse_finite(string? value, out double outVal);

    [LibraryImport(LibraryName)]
    private static partial byte rise_next_repeat_mode(byte current, byte queueHasMultiple);

    [LibraryImport(LibraryName)]
    private static partial byte rise_toggled_fit_mode(byte current);

    [LibraryImport(LibraryName)]
    private static partial int rise_compute_cd_disc_id(
        int leadOutLba,
        int* trackNumbers,
        int* trackStartLbas,
        byte* trackIsAudio,
        nuint trackCount,
        out IntPtr outId);

    [StructLayout(LayoutKind.Sequential)]
    public struct RisePlayerPageMetricsStruct
    {
        public byte CompactLayout;
        public double PagePadding;
        public double HorizontalMargin;
        public double MusicMargin;
        public double ControlsPadding;
        public double CardMargin;
        public double SubtitleSideMargin;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RiseControlsRevealInputStruct
    {
        public byte HasMedia;
        public byte IsPlaying;
        public byte ControlsShowWhenPaused;
        public byte PointerInside;
        public byte Leaving;
        public byte Active;
        public byte KeyboardControls;
        public byte TouchControls;
        public byte KeyboardFocus;
        public int OpenFlyouts;
        public byte Scrubbing;
        public byte ShowProperties;
        public byte IsBusy;
        public byte HasError;
    }

    [LibraryImport(LibraryName)]
    private static partial double rise_clamp_sidebar_width(double requested, double windowWidth);

    [LibraryImport(LibraryName)]
    private static partial RisePlayerPageMetricsStruct rise_player_page_metrics(double windowWidth, double columnWidth);

    [LibraryImport(LibraryName)]
    private static partial double rise_detail_artwork_size(double contentWidth);

    [LibraryImport(LibraryName)]
    private static partial int rise_should_reveal_controls(RiseControlsRevealInputStruct input);

    [LibraryImport(LibraryName)]
    private static partial byte rise_decide_controls_surface(byte hasMedia, byte reveal, byte surfaceVisible, byte hiding);

    [LibraryImport(LibraryName)]
    private static partial int rise_window_hover_is_inside(int pointX, int pointY, int left, int top, int right, int bottom);

    [LibraryImport(LibraryName)]
    private static partial int rise_window_hover_within_leave_grace(long leftTimestamp, long now, long graceTicks);

    [StructLayout(LayoutKind.Sequential)]
    public struct RiseSphericalViewStateStruct
    {
        public double Yaw;
        public double Pitch;
        public double Fov;
    }

    [LibraryImport(LibraryName)]
    private static partial RiseSphericalViewStateStruct rise_spherical_view_look(RiseSphericalViewStateStruct view, double yawDegrees, double pitchDegrees);

    [LibraryImport(LibraryName)]
    private static partial RiseSphericalViewStateStruct rise_spherical_view_zoom(RiseSphericalViewStateStruct view, double fovDegrees);

    [LibraryImport(LibraryName)]
    private static partial void rise_spherical_drag_delta(
        double fov,
        double fromX,
        double fromY,
        double toX,
        double toY,
        double surfaceWidth,
        double surfaceHeight,
        out double outYaw,
        out double outPitch);

    [StructLayout(LayoutKind.Sequential)]
    public struct RiseSeekToolTipPositionStruct
    {
        public double Left;
        public double Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RisePlayerArtworkSizesStruct
    {
        public double Artwork;
        public double CompactArtwork;
        public double InfoMaxWidth;
        public double CompactCardMaxWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RiseMusicNowPlayingLayoutResultStruct
    {
        public byte Placement;
        public double ArtworkSize;
        public double InfoMaxWidth;
        public double ColumnSpacing;
        public double RowSpacing;
    }

    [LibraryImport(LibraryName)]
    private static partial double rise_controls_lift_compact_card(byte revealed, double controlsHeight, double liftGap);

    [LibraryImport(LibraryName)]
    private static partial double rise_controls_lift_music_card(byte revealed, double seekSliderHeight);

    [LibraryImport(LibraryName)]
    private static partial int rise_controls_lift_should_animate(double target, double last);

    [LibraryImport(LibraryName)]
    private static partial RiseSeekToolTipPositionStruct rise_place_seek_tooltip(
        double sliderOriginX,
        double sliderOriginY,
        double sliderX,
        double tipWidth,
        double tipHeight,
        double windowWidth);

    [LibraryImport(LibraryName)]
    private static partial RisePlayerArtworkSizesStruct rise_calculate_player_artwork_sizes(double windowWidth, double windowHeight);

    [LibraryImport(LibraryName)]
    private static partial RiseMusicNowPlayingLayoutResultStruct rise_calculate_music_now_playing_layout(
        double leftAreaWidth,
        double availableHeight,
        double naturalInfoWidth,
        double stackedInfoHeight);

    [LibraryImport(LibraryName)]
    private static partial uint rise_transport_visible_controls(uint bar, uint available, uint inQueueHeader);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial uint rise_calculate_transport_controls(
        double availableWidth,
        uint* controlIds,
        double* controlWidths,
        nuint widthCount,
        double fixedRightWidth,
        byte video,
        string layoutText,
        byte timeOnSeekBar,
        byte shuffleRepeatInQueue);

    public static string NormalizeForSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        byte* stackBuf = stackalloc byte[512];
        var written = rise_normalize_search_text(text, stackBuf, 512);
        if (written >= 0)
            return written == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(stackBuf, written);

        var required = -written - 1;
        if (required <= 0) return string.Empty;
        var rented = new byte[required];
        fixed (byte* ptr = rented)
        {
            written = rise_normalize_search_text(text, ptr, (nuint)required);
            return written > 0 ? System.Text.Encoding.UTF8.GetString(ptr, written) : string.Empty;
        }
    }

    public static int ScoreSearchEntry(
        string? title,
        string? artist,
        string? album,
        string? fileName,
        string? normalizedLyrics,
        string normalizedQuery) =>
        rise_score_search_entry(title, artist, album, fileName, normalizedLyrics, normalizedQuery);

    public static bool ContainsNormalized(string? text, string normalizedQuery) =>
        !string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(normalizedQuery) && rise_contains_normalized(text, normalizedQuery) != 0;

    public static int ScoreYouTubeCandidate(
        string trackTitle,
        long trackDurationMs,
        string candidateTitle,
        long candidateDurationMs) =>
        rise_score_youtube_candidate(trackTitle, trackDurationMs, candidateTitle, candidateDurationMs);

    public static void BgraCopyOpaque(byte[] src, int srcStride, byte[] dst, int width, int height)
    {
        if (width <= 0 || height <= 0 || srcStride < width * 4) return;
        if (src.Length < srcStride * height || dst.Length < width * height * 4) return;
        fixed (byte* srcPtr = src)
        fixed (byte* dstPtr = dst)
            rise_bgra_copy_opaque(srcPtr, (nuint)srcStride, dstPtr, (nuint)width, (nuint)height);
    }

    public static bool SampleCaptionNeedsLightForeground(
        byte[] pixels,
        int width,
        int height,
        double captionLeft,
        double captionWidth,
        double captionHeight,
        double imageWidth,
        double imageHeight,
        double imageLeft,
        double imageTop,
        double tint)
    {
        if (width <= 0 || height <= 0 || pixels.Length < width * height * 4) return true;
        fixed (byte* ptr = pixels)
            return rise_sample_caption_luminance(ptr, (nuint)width, (nuint)height, captionLeft, captionWidth, captionHeight, imageWidth, imageHeight, imageLeft, imageTop, tint) != 0;
    }

    public static bool IsSphericalVideoFile(string path) =>
        !string.IsNullOrWhiteSpace(path) && rise_is_spherical_video_file(path) != 0;

    public static bool IsSphericalVideoBytes(ReadOnlySpan<byte> data, string extension)
    {
        if (data.IsEmpty || string.IsNullOrWhiteSpace(extension)) return false;
        fixed (byte* ptr = data)
            return rise_is_spherical_video_bytes(ptr, (nuint)data.Length, extension) != 0;
    }

    public static string AlbumMatchKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        byte* stackBuf = stackalloc byte[512];
        var written = rise_album_match_key(text, stackBuf, 512);
        if (written >= 0)
            return written == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(stackBuf, written);

        var required = -written - 1;
        if (required <= 0) return string.Empty;
        var rented = new byte[required];
        fixed (byte* ptr = rented)
        {
            written = rise_album_match_key(text, ptr, (nuint)required);
            return written > 0 ? System.Text.Encoding.UTF8.GetString(ptr, written) : string.Empty;
        }
    }

    public static bool IsSameAlbum(string appleAlbum, string youtubeAlbum) =>
        !string.IsNullOrWhiteSpace(appleAlbum)
        && !string.IsNullOrWhiteSpace(youtubeAlbum)
        && rise_is_same_album(appleAlbum, youtubeAlbum) != 0;

    public static bool TryExtractDominantBgra(ReadOnlySpan<byte> pixels, int width, int height, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (width <= 0 || height <= 0 || pixels.Length < width * height * 4) return false;
        fixed (byte* ptr = pixels)
            return rise_extract_dominant_bgra(ptr, (nuint)width, (nuint)height, out r, out g, out b) != 0;
    }

    public static (string Title, string Artist) NormalizeYouTubeTrack(string title, string author)
    {
        rise_normalize_youtube_track(title, author, out var titlePtr, out var artistPtr);
        try
        {
            return (
                Marshal.PtrToStringUTF8(titlePtr) ?? string.Empty,
                Marshal.PtrToStringUTF8(artistPtr) ?? string.Empty);
        }
        finally
        {
            rise_free_string(titlePtr);
            rise_free_string(artistPtr);
        }
    }

    public static double ResolveVideoAspect(double width, double height, double rotation, double reportedAspect) =>
        rise_resolve_video_aspect(width, height, rotation, reportedAspect);

    public static bool IsAppleMusicUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && rise_is_apple_music_url(url) != 0;

    public static bool TryGetAppleMusicLookupId(string? url, out string lookupId)
    {
        lookupId = string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (rise_apple_music_lookup_id(url, out var idPtr) == 0) return false;
        try
        {
            lookupId = Marshal.PtrToStringUTF8(idPtr) ?? string.Empty;
            return !string.IsNullOrEmpty(lookupId);
        }
        finally
        {
            rise_free_string(idPtr);
        }
    }

    public static bool TryParseSpotifyUrl(string? url, out byte kind, out string id)
    {
        kind = 0;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (rise_parse_spotify_url(url, out kind, out var idPtr) == 0) return false;
        try
        {
            id = Marshal.PtrToStringUTF8(idPtr) ?? string.Empty;
            return !string.IsNullOrEmpty(id);
        }
        finally
        {
            rise_free_string(idPtr);
        }
    }

    public static bool MpvIsEnabled(string? value) =>
        !string.IsNullOrEmpty(value) && rise_mpv_is_enabled(value) != 0;

    public static double MpvParsePositive(string? value) =>
        string.IsNullOrWhiteSpace(value) ? 0 : rise_mpv_parse_positive(value);

    public static bool MpvTryParseFinite(string? value, out double parsed)
    {
        parsed = 0;
        return !string.IsNullOrWhiteSpace(value) && rise_mpv_try_parse_finite(value, out parsed) != 0;
    }

    public static byte NextRepeatMode(byte current, bool queueHasMultiple) =>
        rise_next_repeat_mode(current, queueHasMultiple ? (byte)1 : (byte)0);

    public static byte ToggledFitMode(byte current) =>
        rise_toggled_fit_mode(current);

    public static string ComputeCdDiscId(int leadOutLba, int[] trackNumbers, int[] trackStartLbas, byte[] trackIsAudio)
    {
        if (trackNumbers.Length == 0 || trackNumbers.Length != trackStartLbas.Length || trackNumbers.Length != trackIsAudio.Length)
            return string.Empty;

        fixed (int* pNums = trackNumbers)
        fixed (int* pLbas = trackStartLbas)
        fixed (byte* pAudio = trackIsAudio)
        {
            if (rise_compute_cd_disc_id(leadOutLba, pNums, pLbas, pAudio, (nuint)trackNumbers.Length, out var idPtr) == 0)
                return string.Empty;
            try
            {
                return Marshal.PtrToStringUTF8(idPtr) ?? string.Empty;
            }
            finally
            {
                rise_free_string(idPtr);
            }
        }
    }

    public static double ClampSidebarWidth(double requested, double windowWidth) =>
        rise_clamp_sidebar_width(requested, windowWidth);

    public static RisePlayerPageMetricsStruct GetPlayerPageMetrics(double windowWidth, double columnWidth) =>
        rise_player_page_metrics(windowWidth, columnWidth);

    public static double DetailArtworkSize(double contentWidth) =>
        rise_detail_artwork_size(contentWidth);

    public static bool ShouldRevealControls(RiseControlsRevealInputStruct input) =>
        rise_should_reveal_controls(input) != 0;

    public static byte DecideControlsSurface(bool hasMedia, bool reveal, bool surfaceVisible, bool hiding) =>
        rise_decide_controls_surface(
            hasMedia ? (byte)1 : (byte)0,
            reveal ? (byte)1 : (byte)0,
            surfaceVisible ? (byte)1 : (byte)0,
            hiding ? (byte)1 : (byte)0);

    public static bool WindowHoverIsInside(int pointX, int pointY, int left, int top, int right, int bottom) =>
        rise_window_hover_is_inside(pointX, pointY, left, top, right, bottom) != 0;

    public static bool WindowHoverWithinLeaveGrace(long leftTimestamp, long now, long graceTicks) =>
        rise_window_hover_within_leave_grace(leftTimestamp, now, graceTicks) != 0;

    public static RiseSphericalViewStateStruct SphericalViewLook(RiseSphericalViewStateStruct view, double yawDegrees, double pitchDegrees) =>
        rise_spherical_view_look(view, yawDegrees, pitchDegrees);

    public static RiseSphericalViewStateStruct SphericalViewZoom(RiseSphericalViewStateStruct view, double fovDegrees) =>
        rise_spherical_view_zoom(view, fovDegrees);

    public static (double Yaw, double Pitch) SphericalDragDelta(
        double fov,
        double fromX,
        double fromY,
        double toX,
        double toY,
        double surfaceWidth,
        double surfaceHeight)
    {
        rise_spherical_drag_delta(fov, fromX, fromY, toX, toY, surfaceWidth, surfaceHeight, out var yaw, out var pitch);
        return (yaw, pitch);
    }

    public static double ControlsLiftCompactCard(bool revealed, double controlsHeight, double liftGap) =>
        rise_controls_lift_compact_card(revealed ? (byte)1 : (byte)0, controlsHeight, liftGap);

    public static double ControlsLiftMusicCard(bool revealed, double seekSliderHeight) =>
        rise_controls_lift_music_card(revealed ? (byte)1 : (byte)0, seekSliderHeight);

    public static bool ControlsLiftShouldAnimate(double target, double last) =>
        rise_controls_lift_should_animate(target, last) != 0;

    public static RiseSeekToolTipPositionStruct PlaceSeekToolTip(
        double sliderOriginX,
        double sliderOriginY,
        double sliderX,
        double tipWidth,
        double tipHeight,
        double windowWidth) =>
        rise_place_seek_tooltip(sliderOriginX, sliderOriginY, sliderX, tipWidth, tipHeight, windowWidth);

    public static RisePlayerArtworkSizesStruct CalculatePlayerArtworkSizes(double windowWidth, double windowHeight) =>
        rise_calculate_player_artwork_sizes(windowWidth, windowHeight);

    public static RiseMusicNowPlayingLayoutResultStruct CalculateMusicNowPlayingLayout(
        double leftAreaWidth,
        double availableHeight,
        double naturalInfoWidth,
        double stackedInfoHeight) =>
        rise_calculate_music_now_playing_layout(leftAreaWidth, availableHeight, naturalInfoWidth, stackedInfoHeight);

    public static uint TransportVisibleControls(uint bar, uint available, uint inQueueHeader) =>
        rise_transport_visible_controls(bar, available, inQueueHeader);

    public static uint CalculateTransportControls(
        double availableWidth,
        uint[] controlIds,
        double[] controlWidths,
        double fixedRightWidth,
        bool video,
        string layoutText,
        bool timeOnSeekBar,
        bool shuffleRepeatInQueue)
    {
        fixed (uint* pIds = controlIds)
        fixed (double* pWidths = controlWidths)
        {
            return rise_calculate_transport_controls(
                availableWidth,
                pIds,
                pWidths,
                (nuint)Math.Min(controlIds.Length, controlWidths.Length),
                fixedRightWidth,
                video ? (byte)1 : (byte)0,
                layoutText,
                timeOnSeekBar ? (byte)1 : (byte)0,
                shuffleRepeatInQueue ? (byte)1 : (byte)0);
        }
    }
}
