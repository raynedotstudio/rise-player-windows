using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Tags read from a media file. <see cref="Artwork"/> is the encoded front cover, if any.</summary>
public sealed record MediaFileTags(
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

/// <summary>The playable-format tables, loaded once from the core.</summary>
public sealed record MediaFormatTables(
    IReadOnlySet<string> Media,
    IReadOnlySet<string> Audio,
    IReadOnlySet<string> Video,
    IReadOnlySet<string> Picture,
    IReadOnlySet<string> Subtitle,
    IReadOnlySet<string> Midi);

/// <summary>What a queue path is, going by its look alone. Mirrors <c>RiseMediaSource</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RiseMediaSource
{
    private readonly byte stream, disc, appleMusic, spotify, youTube, youTubeMusic, midi, supported;

    /// <summary>What a menu may offer for it: the values of <c>RiseMediaAction</c>, added up.</summary>
    public readonly uint Actions;

    /// <summary>An address on a network.</summary>
    public bool IsStream => stream != 0;
    public bool IsDisc => disc != 0;
    /// <summary>Played by Apple Music's own player.</summary>
    public bool IsAppleMusic => appleMusic != 0;
    /// <summary>Played by Spotify's own player.</summary>
    public bool IsSpotify => spotify != 0;
    public bool IsYouTube => youTube != 0;
    public bool IsYouTubeMusic => youTubeMusic != 0;
    /// <summary>A MIDI file, which is played with a sound font.</summary>
    public bool IsMidi => midi != 0;
    public bool IsSupported => supported != 0;
}

/// <summary>Media files: formats, embedded tags and container facts.</summary>
public static unsafe class RiseMedia
{
    private static readonly Lazy<MediaFormatTables> Tables = new(LoadTables);

    /// <summary>Lowercase extensions with the leading dot, compared case-insensitively.</summary>
    public static MediaFormatTables Formats => Tables.Value;

    /// <summary>What a queue path is. Cheap enough to ask for each row of a list.</summary>
    public static RiseMediaSource SourceOf(string path)
    {
        Check(RiseNative.rise_media_source(path, out var source));
        return source;
    }

    /// <summary>
    /// Reads a file's tags, or returns false when the file is missing, unsupported or has no
    /// readable tags.
    /// </summary>
    public static bool TryReadTags(string path, bool includeArtwork, [NotNullWhen(true)] out MediaFileTags? tags)
    {
        tags = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var status = RiseNative.rise_media_read_tags(path, includeArtwork, out var json, out var artwork);
        if (status != RiseStatus.Ok)
        {
            try { Check(status); }
            catch (RiseCoreException ex) when (ex.IsExpected) { return false; }
        }

        var cover = TakeBytes(artwork);
        var dto = TakeJson(json, RiseJsonContext.Default.MediaTagsDto);
        tags = new MediaFileTags(
            dto.Title, dto.Artist, dto.Album, dto.Genre, dto.Year, dto.TrackNumber,
            TimeSpan.FromMilliseconds(dto.DurationMs), dto.Rating, dto.IsVideo,
            cover.Length > 0 ? cover : null);
        return true;
    }

    /// <summary>Writes tags (and, when given, the front cover) into a file.</summary>
    /// <exception cref="RiseCoreException">The file is missing, unsupported or could not be written.</exception>
    public static void WriteTags(string path, TagEdit edit, ReadOnlySpan<byte> artwork = default)
    {
        var json = Json(edit, RiseJsonContext.Default.TagEdit);
        fixed (byte* cover = artwork)
            Check(RiseNative.rise_media_write_tags(path, json, cover, (nuint)artwork.Length));
    }

    /// <summary>Whether the file carries 360° video metadata. False for unreadable files.</summary>
    public static bool IsSphericalFile(string path) =>
        RiseNative.rise_media_is_spherical_file(path, out var spherical) == RiseStatus.Ok && spherical;

    /// <summary>As <see cref="IsSphericalFile"/>, for a container already in memory.</summary>
    public static bool IsSphericalBytes(ReadOnlySpan<byte> data, string extension)
    {
        fixed (byte* bytes = data)
            return RiseNative.rise_media_is_spherical_bytes(bytes, (nuint)data.Length, extension, out var spherical) == RiseStatus.Ok
                && spherical;
    }

    /// <summary>
    /// The width:height to show a video at: its decoded size, swapped for 90°/270° rotations, or
    /// <paramref name="reportedAspect"/> while the size is unknown.
    /// </summary>
    public static double DisplayAspect(double width, double height, double rotationDegrees, double reportedAspect) =>
        RiseNative.rise_media_display_aspect(width, height, rotationDegrees, reportedAspect);

    private static MediaFormatTables LoadTables()
    {
        Check(RiseNative.rise_media_format_tables(out var json));
        var dto = TakeJson(json, RiseJsonContext.Default.FormatTablesDto);
        static IReadOnlySet<string> Set(string[] items) => items.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new MediaFormatTables(Set(dto.Media), Set(dto.Audio), Set(dto.Video), Set(dto.Picture), Set(dto.Subtitle), Set(dto.Midi));
    }
}

/// <summary>Where a caption sits over a video frame, in layout units. Mirrors <c>RiseCaptionRegion</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CaptionRegion(
    double CaptionLeft,
    double CaptionWidth,
    double CaptionHeight,
    double ImageLeft,
    double ImageTop,
    double ImageWidth,
    double ImageHeight,
    double Tint);

/// <summary>Pixel work on BGRA8 buffers.</summary>
public static unsafe class RiseImaging
{
    /// <summary>
    /// Copies a frame with row pitch <paramref name="srcStride"/> into a tightly packed buffer,
    /// forcing alpha to opaque. Returns false, copying nothing, when the buffers are too small for
    /// the frame (as happens for a moment while the video size changes).
    /// </summary>
    public static bool TryCopyBgraOpaque(ReadOnlySpan<byte> src, int srcStride, Span<byte> dst, int width, int height)
    {
        if (width <= 0 || height <= 0 || srcStride < 0) return false;
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            var status = RiseNative.rise_imaging_copy_bgra_opaque(
                s, (nuint)src.Length, (nuint)srcStride, d, (nuint)dst.Length, (nuint)width, (nuint)height);
            if (status == RiseStatus.InvalidArgument) return false;
            Check(status);
            return true;
        }
    }

    /// <summary>
    /// Turns an artist's logo of one shade of grey black or white, so it stands out from the page behind it. False when
    /// it is in colour or stands out already. The pixels have straight alpha.
    /// </summary>
    public static bool RecolourLogo(Span<byte> pixels, bool onLight)
    {
        fixed (byte* p = pixels)
        {
            Check(RiseNative.rise_imaging_recolour_logo(p, (nuint)pixels.Length, onLight, out var changed));
            return changed;
        }
    }

    /// <summary>
    /// Whether the frame under a caption is dark enough to need light text. True when the frame
    /// cannot be sampled, since captions default to sitting on dark footage.
    /// </summary>
    public static bool CaptionNeedsLightForeground(ReadOnlySpan<byte> pixels, int width, int height, in CaptionRegion region)
    {
        if (width <= 0 || height <= 0) return true;
        fixed (byte* p = pixels)
        {
            var status = RiseNative.rise_imaging_caption_needs_light_foreground(
                p, (nuint)pixels.Length, (nuint)width, (nuint)height, in region, out var light);
            if (status == RiseStatus.InvalidArgument) return true;
            Check(status);
            return light;
        }
    }
}
