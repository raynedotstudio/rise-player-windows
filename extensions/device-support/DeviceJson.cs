using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Rise.DeviceSupport;

/// <summary>What is sent to the player and comes back. Compiled in, as working out a type's JSON while running takes time and memory.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters =
[
    typeof(CamelCase<MediaDeviceKind>),
    typeof(CamelCase<AppleDeviceMediaCategory>),
    typeof(CamelCase<AppleFirmwareStep>),
])]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(uint?))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(MediaDevicesNow))]
[JsonSerializable(typeof(PortableMedia))]
[JsonSerializable(typeof(AppleIosReading))]
[JsonSerializable(typeof(IpodLibrary))]
[JsonSerializable(typeof(AppleFirmwareUpdateInfo))]
[JsonSerializable(typeof(AppleFirmwareDownload))]
[JsonSerializable(typeof(AppleFirmwareProgress))]
[JsonSerializable(typeof(AppleAppFileEntry[]))]
internal sealed partial class DeviceJson : JsonSerializerContext
{
    internal static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value, Default.JsonNode);

    internal static JsonArray List(IEnumerable<string> values) => [.. values.Select(value => JsonValue.Create(value))];

    internal static T? Read<T>(JsonElement json) => json.Deserialize((JsonTypeInfo<T>)Default.GetTypeInfo(typeof(T))!);
}

internal sealed class CamelCase<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase) where T : struct, System.Enum;
