using System;
using System.Text.Json;

namespace Rise.App.Player.Extensions;

/// <summary>Tells the visualisers that the visualiser extension has set how they are to look. The core keeps it.</summary>
internal static class VisualiserLook
{
    /// <summary>Something has changed. Comes on any thread, with only what has.</summary>
    internal static event Action<string>? Changed;

    internal static void Change(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object) return;
        VisualiserLooks.Change(changes);
        Changed?.Invoke(changes.GetRawText());
    }
}
