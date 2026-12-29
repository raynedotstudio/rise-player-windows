using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rise.App.Player.Extensions;

/// <summary>
/// How the visualiser is to look, as the visualiser extension has set it. It is kept here, since it is set before there is
/// a visualiser to set it on, and each one made later starts with it.
/// </summary>
internal static class VisualiserLook
{
    private static readonly System.Threading.Lock Gate = new();
    private static readonly JsonObject Kept = new();

    /// <summary>Something has changed. Comes on any thread, with only what has.</summary>
    internal static event Action<string>? Changed;

    internal static void Change(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object) return;
        lock (Gate)
        {
            // "reload" asks for something to be done once.
            foreach (var change in changes.EnumerateObject().Where(change => change.Name != "reload"))
                Kept[change.Name] = JsonNode.Parse(change.Value.GetRawText());
        }
        Changed?.Invoke(changes.GetRawText());
    }

    internal static string All()
    {
        lock (Gate) return Kept.ToJsonString();
    }
}
