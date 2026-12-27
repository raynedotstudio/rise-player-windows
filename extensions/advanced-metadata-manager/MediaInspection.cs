using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Rise.Amm;

/// <summary>The streams, chapters and container of a file (<c>native/rise-mpv/src/inspect.rs</c>). 0 and blank are not known.</summary>
public sealed record MediaInspection(
    string Container,
    long DurationMs,
    string Encoder,
    string? Projection,
    string Created,
    IReadOnlyList<VideoStream> Video,
    IReadOnlyList<AudioStream> Audio,
    IReadOnlyList<SubtitleStream> Subtitles,
    IReadOnlyList<MediaChapter> Chapters)
{
    /// <summary>When it was recorded or written. Blank when the file does not say, which many do with the first date they can hold.</summary>
    public string CreatedText =>
        DateTimeOffset.TryParse(Created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) && date.Year > 1971
            ? date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)
            : "";

    public string ProjectionText => Projection is { Length: > 0 } layout
        ? (layout.StartsWith("full", StringComparison.Ordinal) || layout == "cubemap" ? "360°" : "180°") + (layout.EndsWith("Bottom", StringComparison.Ordinal) || layout.EndsWith("Side", StringComparison.Ordinal) ? " 3D" : "")
        : "";
}

public sealed record VideoStream(
    string Title, string Language, string Codec, string Profile, int Width, int Height, string Aspect,
    double FramesPerSecond, int Kbps, int BitDepth, string Chroma, string Range, string Primaries, string Transfer,
    string Matrix, string Levels, int Peak, int Rotation);

public sealed record AudioStream(
    string Title, string Language, string Codec, string Profile, int Channels, string Layout, int SampleRate, int Kbps, bool IsDefault);

public sealed record SubtitleStream(string Title, string Language, string Codec, bool IsDefault, bool IsForced, bool IsForDeaf);

public sealed record MediaChapter(string Title, long StartMs);

internal static class MediaText
{
    public static string Join(params string[] parts) => string.Join(" • ", parts.Where(part => part.Length > 0));

    public static string Kbps(int kbps) => kbps switch
    {
        <= 0 => "",
        >= 10_000 => (kbps / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " Mbps",
        _ => kbps.ToString("N0", CultureInfo.CurrentCulture) + " kbps",
    };

    public static string Time(long milliseconds)
    {
        if (milliseconds <= 0) return "";
        var time = TimeSpan.FromMilliseconds(milliseconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>The name of a language, or its code when Windows does not know it.</summary>
    public static string Language(string code)
    {
        if (code.Length == 0) return "";
        try
        {
            return Windows.Globalization.Language.IsWellFormed(code) && new Windows.Globalization.Language(code).DisplayName is { Length: > 0 } name ? name : code;
        }
        catch (ArgumentException)
        {
            return code;
        }
    }
}
