using System.Collections.Generic;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The key of a menu item that an extension added.</summary>
internal sealed record ExtensionKey(string Key, bool Ctrl, bool Shift);

/// <summary>A menu item that a native extension added.</summary>
internal sealed record NativeMenuItem(string Title, string Command, string? Glyph, ExtensionKey? Shortcut);

internal static class ExtensionKeys
{
    /// <summary>Which of these a pressed key such as "Ctrl+I" is. Null when it is none.</summary>
    internal static int? With(string pressed, IEnumerable<ExtensionKey?> keys) =>
        Ask("shortcuts.extensionWith", CoreCall.With("pressed", pressed).Add("keys", keys.ToArray()!, Json.ExtensionKeyArray), Json.NullableInt32);
}
