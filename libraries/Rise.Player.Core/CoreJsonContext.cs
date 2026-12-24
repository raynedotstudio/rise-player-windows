using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Rise.App.Player;

[JsonSerializable(typeof(List<SidebarSection>))]
internal sealed partial class CoreJsonContext : JsonSerializerContext
{
}
