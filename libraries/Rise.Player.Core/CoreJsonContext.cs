using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Rise.App.Player;

[JsonSerializable(typeof(List<SidebarSection>))]
[JsonSerializable(typeof(List<TransportPreset>))]
[JsonSerializable(typeof(IEnumerable<TransportPreset>))]
internal sealed partial class CoreJsonContext : JsonSerializerContext
{
}
