using System;
using System.IO;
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

    /// <summary>The id of the preset that is drawn, as far as it can be told from its file.</summary>
    internal static string PresetId
    {
        get
        {
            string file;
            lock (Gate) file = Path.GetFileName(Kept["preset"]?.GetValue<string>() ?? "");
            // Only this one has no ending: it is a program.
            return Path.HasExtension(file) ? file : Services.VisualiserTweaks.Magnetosphere;
        }
    }

    internal static string All()
    {
        lock (Gate) return Kept.ToJsonString();
    }
}
