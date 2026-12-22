using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed record IdPayload([property: JsonPropertyName("id")] string Id);

internal sealed record PathPayload([property: JsonPropertyName("path")] string Path);

internal sealed record FamilyPayload([property: JsonPropertyName("family")] string Family);

internal sealed record OpenStatePayload([property: JsonPropertyName("open")] bool Open);

internal sealed record LaunchFilePayload(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("path")] string Path);

internal sealed record ConvertProgressPayload(
    [property: JsonPropertyName("sourcePath")] string SourcePath,
    [property: JsonPropertyName("percent")] double Percent);

internal sealed record PlaybackPositionPayload(
    [property: JsonPropertyName("positionMs")] long PositionMs,
    [property: JsonPropertyName("playing")] bool Playing);

internal sealed record CurrentMediaPayload(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("album")] string Album,
    [property: JsonPropertyName("isVideo")] bool IsVideo);

internal sealed record MediaDescriptionPayload(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("isVideo")] bool IsVideo,
    [property: JsonPropertyName("albumArt")] byte[]? AlbumArt);

internal sealed record OperationResultPayload(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("error")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Error = null);

internal sealed record PersistedQueryInfo(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("sha256Hash")] string Sha256Hash);

internal sealed record PathfinderExtensionsPayload(
    [property: JsonPropertyName("persistedQuery")] PersistedQueryInfo PersistedQuery);

internal sealed record SpotifyPathfinderRequest(
    [property: JsonPropertyName("variables")] IReadOnlyDictionary<string, object?> Variables,
    [property: JsonPropertyName("operationName")] string OperationName,
    [property: JsonPropertyName("extensions")] PathfinderExtensionsPayload Extensions);

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(ExtensionManifest))]
[JsonSerializable(typeof(EqualiserState))]
[JsonSerializable(typeof(Dictionary<string, StreamingSession>))]
[JsonSerializable(typeof(IdPayload))]
[JsonSerializable(typeof(PathPayload))]
[JsonSerializable(typeof(FamilyPayload))]
[JsonSerializable(typeof(OpenStatePayload))]
[JsonSerializable(typeof(LaunchFilePayload))]
[JsonSerializable(typeof(ConvertProgressPayload))]
[JsonSerializable(typeof(PlaybackPositionPayload))]
[JsonSerializable(typeof(CurrentMediaPayload))]
[JsonSerializable(typeof(MediaDescriptionPayload))]
[JsonSerializable(typeof(OperationResultPayload))]
[JsonSerializable(typeof(SpotifyPathfinderRequest))]
[JsonSerializable(typeof(StreamingLibraryCache))]
[JsonSerializable(typeof(AppleMusicPage))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
