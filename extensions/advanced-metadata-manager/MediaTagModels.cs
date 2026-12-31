using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rise.Amm;

// JSON shapes that cross the host boundary. Property names are camelCase on the wire; byte arrays are base64.
public static class AmmJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

/// <summary>What only the window of a video shows. Lists are joined with "; ".</summary>
public sealed record VideoTags(
    string Description = "",
    string Directors = "",
    string Producers = "",
    string Writers = "",
    string Publisher = "",
    string EncodedBy = "",
    string AgeRating = "",
    string Keywords = "",
    string Show = "",
    string Season = "",
    string Episode = "",
    string Network = "");

// The host sends only a subset of these fields for files it is not playing, so every optional field is normalised here.
public sealed record MediaTagInput(
    string? Path,
    string? Title,
    string? Artist,
    string? Album,
    long Size,
    bool IsVideo,
    bool IsStream,
    byte[]? AlbumArt,
    string? SizeText,
    string? FallbackLyrics)
{
    public string PathOrEmpty => Path ?? string.Empty;
    public string TitleOrEmpty => Title ?? string.Empty;
    public string ArtistOrEmpty => Artist ?? string.Empty;
    public string AlbumOrEmpty => Album ?? string.Empty;
    public string SizeTextOrEmpty => SizeText ?? string.Empty;
    public string FallbackLyricsOrEmpty => FallbackLyrics ?? string.Empty;
}

public sealed record MediaTagData(
    string Path,
    bool IsLocal,
    bool IsVideo,
    bool SupportsEmbeddedLyrics,
    string Title,
    string Artist,
    string Album,
    string Track,
    string Genres,
    string Year,
    string AlbumArtist,
    string Disc,
    int Bitrate,
    double Rating,
    byte[]? Artwork,
    string Lyrics,
    string Subtitle,
    string Composers,
    string Conductor,
    string Grouping,
    string BeatsPerMinute,
    string TrackCount,
    string DiscCount,
    string Copyright,
    string Comment,
    string Filename,
    string Extension,
    string OpensWith,
    string Location,
    string Size,
    DateTimeOffset CreatedDate,
    DateTimeOffset ModifiedDate,
    string Resolution,
    string DurationText,
    long SizeInBytes,
    VideoTags? Video = null);

/// <summary>What to change in a file (<c>rise-player-core/rise-core/src/media/details/window.rs</c>).</summary>
/// <param name="CreatedMs">In Unix milliseconds. Null stays as it is.</param>
public sealed record MediaTagUpdate(
    string Path, bool IsVideo, TagEdit Edit, long? CreatedMs = null, long? ModifiedMs = null, SubtitleEdit? Subtitles = null);

/// <summary>The fields of a file as the user typed them. Null stays as it is, and blank is taken away.</summary>
public sealed record TagEdit
{
    public string? Title { get; init; }
    public string? Subtitle { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Composers { get; init; }
    public string? Conductor { get; init; }
    public string? Genres { get; init; }
    public string? Grouping { get; init; }
    public string? Copyright { get; init; }
    public string? Comment { get; init; }
    public string? Lyrics { get; init; }
    public string? Description { get; init; }
    public string? Directors { get; init; }
    public string? Producers { get; init; }
    public string? Writers { get; init; }
    public string? Publisher { get; init; }
    public string? EncodedBy { get; init; }
    public string? AgeRating { get; init; }
    public string? Keywords { get; init; }
    public string? Show { get; init; }
    public string? Network { get; init; }
    public string? Season { get; init; }
    public string? Episode { get; init; }
    public string? Year { get; init; }
    public string? Track { get; init; }
    public string? TrackCount { get; init; }
    public string? Disc { get; init; }
    public string? DiscCount { get; init; }
    public string? BeatsPerMinute { get; init; }
    public double? Rating { get; init; }

    /// <summary>No bytes take the picture away.</summary>
    public byte[]? Artwork { get; init; }
}

public sealed record ConvertProfile(
    string Name,
    string Extension,
    string ContainerFormat,
    string VideoCodec,
    string AudioCodec,
    bool IsVideoOutput,
    bool IsLossless);

public sealed record MediaConvertRequest(
    string SourcePath,
    string DestinationPath,
    ConvertProfile Profile,
    int QualityPercent,
    bool Deinterlace);

public sealed record AmmLyricLine(long TimeMs, string Text);

/// <summary>The lyrics a service has, as LRC text, and who sent them in.</summary>
public sealed record AmmOnlineLyrics(string SyncedText, AmmLyricsCredit Credit);

public sealed record AmmLyricsCredit(string Source, string Submitter);
