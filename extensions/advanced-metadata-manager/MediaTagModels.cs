using System;
using System.Collections.Generic;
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

/// <summary>What to change in a file. Null stays as it is.</summary>
public sealed record MediaTagUpdate(
    string Path,
    bool IsVideo,
    string? Title,
    string? Artist,
    string? Album,
    string? Track,
    string? Genres,
    string? Year,
    string? AlbumArtist,
    string? Disc,
    double? Rating,
    byte[]? Artwork,
    bool ArtworkChanged,
    string? Lyrics,
    bool LyricsChanged,
    string? Subtitle,
    string? Composers,
    string? Conductor,
    string? Grouping,
    string? BeatsPerMinute,
    string? TrackCount,
    string? DiscCount,
    string? Copyright,
    string? Comment,
    DateTimeOffset? CreatedDate,
    DateTimeOffset? ModifiedDate,
    bool DatesChanged,
    VideoEdit? Video = null,
    SubtitleEdit? Subtitles = null);

public sealed record VideoEdit(
    string? Description, string? Directors, string? Producers, string? Writers, string? Publisher, string? EncodedBy,
    string? AgeRating, string? Keywords, string? Show, string? Season, string? Episode, string? Network);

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

public sealed record AmmLyricWord(long TimeMs, string Text);

public sealed record AmmLyricLine(
    long TimeMs,
    string Text,
    bool HasTimestamp = true,
    IReadOnlyList<AmmLyricWord>? Words = null);

public sealed record AmmOnlineLyrics(
    IReadOnlyList<AmmLyricLine> Lines,
    string SyncedText,
    string Submitter,
    string SubmitterKeyId,
    string VideoId);
