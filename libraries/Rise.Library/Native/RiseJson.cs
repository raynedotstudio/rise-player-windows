using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rise.Library.Native;

// The JSON records exchanged with rise_core. Field names follow the Rust structs in camelCase;
// the source-generated context keeps this trimming- and AOT-safe.

internal sealed record FormatTablesDto(string[] Media, string[] Audio, string[] Video, string[] Picture, string[] Subtitle, string[] Midi);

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

/// <summary>What to get ready while a track plays, so that a skip starts at once.</summary>
/// <param name="Next">What follows by itself, without a gap.</param>
/// <param name="Later">The stream after the next, whose address takes a while to look up.</param>
/// <param name="NextEngine">What plays the next.</param>
/// <param name="IsNextStream">The next is a link, of which it may not be known what it is called.</param>
/// <param name="WaitsForAddress">The next can only follow without a gap once its address has been looked up.</param>
public sealed record QueueUpcoming(string? Next, string? Previous, string? Later,
    PlaybackEngine NextEngine = PlaybackEngine.Player, bool IsNextStream = false, bool WaitsForAddress = false);

internal sealed record StreamingLinkDto(string Service, string? LookupId, string? Kind, string? Id);

internal sealed class SuggestConverter() : JsonStringEnumConverter<Suggest>(JsonNamingPolicy.CamelCase);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(SuggestConverter), typeof(CamelCaseEnum<PlaybackEngine>)],
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FormatTablesDto))]
[JsonSerializable(typeof(MediaTagsDto))]
[JsonSerializable(typeof(TagEdit))]
[JsonSerializable(typeof(ItemPageDto))]
[JsonSerializable(typeof(ScanRequestDto))]
[JsonSerializable(typeof(ScanSummary))]
[JsonSerializable(typeof(QueueSnapshotDto))]
[JsonSerializable(typeof(QueueUpcoming))]
[JsonSerializable(typeof(StreamingLinkDto))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(RecentItem))]
[JsonSerializable(typeof(SettingRule))]
[JsonSerializable(typeof(RecentItem[]))]
[JsonSerializable(typeof(HubEntry))]
[JsonSerializable(typeof(HubEntry[]))]
[JsonSerializable(typeof(HubEntriesRequestDto))]
[JsonSerializable(typeof(HubSearchRequestDto))]
[JsonSerializable(typeof(HubSearchSectionDto[]))]
[JsonSerializable(typeof(FilterChoices))]
[JsonSerializable(typeof(SearchStart))]
[JsonSerializable(typeof(SearchStartRequestDto))]
[JsonSerializable(typeof(RelatedArtist[]))]
[JsonSerializable(typeof(HeldBack))]
[JsonSerializable(typeof(Shortcut[]))]
[JsonSerializable(typeof(KeyUse))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(NamedSong[]))]
[JsonSerializable(typeof(Suggest))]
[JsonSerializable(typeof(Suggest?))]
internal sealed partial class RiseJsonContext : JsonSerializerContext;
