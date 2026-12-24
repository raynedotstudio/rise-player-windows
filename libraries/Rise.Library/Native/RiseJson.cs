using System.Text.Json.Serialization;

namespace Rise.Library.Native;

// The JSON records exchanged with rise_core. Field names follow the Rust structs in camelCase;
// the source-generated context keeps this trimming- and AOT-safe.

internal sealed record FormatTablesDto(string[] Media, string[] Audio, string[] Video, string[] Subtitle, string[] Midi);

internal sealed record MediaTagsDto(
    string? Title, string? Album, string? Artist, string? Genre,
    uint Year, uint TrackNumber, ulong DurationMs, double? Rating, bool IsVideo);

/// <summary>
/// The fields to change in a file's tags. Null, blank and zero values leave the file's existing
/// value alone.
/// </summary>
public sealed record TagEdit
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Genre { get; init; }
    public uint TrackNumber { get; init; }
    public uint TrackCount { get; init; }
    public uint Year { get; init; }
}

internal sealed record IndexedItemDto(
    string Path, string Name, string Extension, long SizeBytes, long ModifiedMs, long CreatedMs,
    string? Title, string? Album, string? Artist, string? Genre,
    uint Year, long DurationMs, double? Rating, uint TrackNumber);

internal sealed record ItemPageDto(IndexedItemDto[] Items, int Total);

internal sealed record ScanRequestDto(string[] Folders, string[]? Extensions);

/// <summary>What a library scan changed.</summary>
public sealed record ScanSummary(int Added, int Updated, int Removed, int Unreadable)
{
    public bool Changed => Added + Updated + Removed > 0;
}

internal sealed record QueueSnapshotDto(ulong Revision, string[]? Files, int Index, int[] ShuffleOrder, int ShufflePosition, bool CanUndo);

internal sealed record StreamingLinkDto(string Service, string? LookupId, string? Kind, string? Id);

/// <summary>A track in a CD's table of contents.</summary>
public sealed record CdTocTrackDto(int Number, int StartLba, int SectorCount, bool IsAudio);

/// <summary>A CD's table of contents.</summary>
public sealed record CdTocDto(int FirstTrack, int LastTrack, int LeadOutLba, CdTocTrackDto[] Tracks);

/// <summary>A track's CD-TEXT; empty where the disc has none.</summary>
public sealed record CdTextTrackDto(int TrackNumber, string Title, string Artist);

/// <summary>A disc's CD-TEXT; empty where it has none.</summary>
public sealed record CdTextDto(string Title, string Artist, CdTextTrackDto[] Tracks);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FormatTablesDto))]
[JsonSerializable(typeof(MediaTagsDto))]
[JsonSerializable(typeof(TagEdit))]
[JsonSerializable(typeof(ItemPageDto))]
[JsonSerializable(typeof(ScanRequestDto))]
[JsonSerializable(typeof(ScanSummary))]
[JsonSerializable(typeof(QueueSnapshotDto))]
[JsonSerializable(typeof(StreamingLinkDto))]
[JsonSerializable(typeof(CdTocDto))]
[JsonSerializable(typeof(CdTextDto))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(RecentItem))]
[JsonSerializable(typeof(RecentItem[]))]
[JsonSerializable(typeof(HubEntry))]
[JsonSerializable(typeof(HubEntry[]))]
[JsonSerializable(typeof(HubSong))]
[JsonSerializable(typeof(HubEntriesRequestDto))]
[JsonSerializable(typeof(HubSearchRequestDto))]
[JsonSerializable(typeof(HubSearchSectionDto[]))]
[JsonSerializable(typeof(HubSuggestionDto[]))]
internal sealed partial class RiseJsonContext : JsonSerializerContext;
