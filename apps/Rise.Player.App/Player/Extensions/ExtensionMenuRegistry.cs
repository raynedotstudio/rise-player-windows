using System.Collections.Generic;
using System.Linq;
using Rise.Player.Extensions;

namespace Rise.App.Player.Extensions;

// Every menu item registered by the loaded extensions, in load order. The player builds its menus from this list.
internal static class ExtensionMenuRegistry
{
    private static readonly List<(ExtensionHost Host, ExtensionMenuItem Item)> entries = new();

    internal static void Add(ExtensionHost host, ExtensionMenuItem item) => entries.Add((host, item));

    internal static void RemoveExtension(string extensionId) =>
        entries.RemoveAll(entry => entry.Host.Id == extensionId);

    internal static IReadOnlyList<(ExtensionHost Host, ExtensionMenuItem Item)> Items => entries;

    // Finds the item that has a pressed key, such as "Ctrl+I", if any.
    internal static (ExtensionHost Host, ExtensionMenuItem Item)? FindShortcut(string pressed)
    {
        // Most have none, and this is asked for every key.
        if (entries.TrueForAll(entry => entry.Item.Shortcut is null)) return null;
        var keys = entries.Select(entry => entry.Item.Shortcut is { } own ? new ExtensionKey(own.Key, own.Ctrl, own.Shift) : null);
        return ExtensionKeys.With(pressed, keys) is { } at ? entries[at] : null;
    }

    // Shortcut text shown beside a menu item, for example "Ctrl+I". Null when the item has no shortcut.
    internal static string? ShortcutText(ExtensionShortcut? shortcut) =>
        shortcut == null
            ? null
            : string.Join("+", new[] { shortcut.Ctrl ? "Ctrl" : null, shortcut.Shift ? "Shift" : null, shortcut.Key }
                .Where(part => part != null));
}
