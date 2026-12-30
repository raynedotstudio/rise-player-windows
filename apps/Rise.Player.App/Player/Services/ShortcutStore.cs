using System;
using System.Collections.Generic;
using System.Linq;
using Rise.App.Player.Extensions;
using Rise.Library.Native;
using Windows.System;

namespace Rise.App.Player.Services;

/// <summary>Which key does what in the player. The shared core has the rules and the settings keep the user's own. For the UI thread.</summary>
internal static class ShortcutStore
{
    private static IReadOnlyList<Shortcut>? all;
    private static Dictionary<string, Shortcut> byKey = new();
    // The preset and the user's own keys from before the last change.
    private static (string Preset, string Saved)? before;

    /// <summary>Raised after any key changes.</summary>
    internal static event EventHandler? Changed;

    /// <summary>Everything that can have a key, in the order it is shown.</summary>
    internal static IReadOnlyList<Shortcut> All => all ?? Read();

    internal static bool IsCustom => PlayerSettingsStore.Instance.ShortcutPreset == Custom;

    private const string Default = "Default";
    private const string Custom = "Custom";

    private static IReadOnlyList<Shortcut> Read()
    {
        try
        {
            all = PlayerSettingsStore.File.Shortcuts();
        }
        catch (RiseCoreException ex)
        {
            AppLog.Append("settings.log", $"Could not read the shortcuts: {ex}");
            all = [];
        }
        byKey = all.SelectMany(shortcut => shortcut.Keys.Select(key => (key, shortcut))).ToDictionary(pair => pair.key, pair => pair.shortcut, StringComparer.Ordinal);
        return all;
    }

    /// <summary>What a key does with the modifiers held now, or null when that is nothing.</summary>
    internal static Shortcut? Pressed(VirtualKey key) => ShortcutKeys.Pressed(key) is { } keys ? With(keys) : null;

    internal static Shortcut? With(string keys)
    {
        if (all is null) Read();
        return byKey.GetValueOrDefault(keys);
    }

    /// <summary>The first key of an action as a menu shows it, or empty when it has none.</summary>
    internal static string TextOf(string id) =>
        All.FirstOrDefault(shortcut => shortcut.Id == id) is { Keys: [var first, ..] } ? ShortcutKeys.TextOf(first) : "";

    /// <summary>The name of the extension's menu item that has a key, which comes before the player's own.</summary>
    internal static string? ExtensionWith(string keys)
    {
        var parts = keys.Split('+');
        var item = ExtensionMenuRegistry.Items.Select(entry => entry.Item).FirstOrDefault(item => item.Shortcut is { } own &&
            parts.Contains("Ctrl") == own.Ctrl && parts.Contains("Shift") == own.Shift && !parts.Contains("Alt") &&
            Enum.TryParse<VirtualKey>(own.Key, true, out var key) && ShortcutKeys.NameOf(key) == parts[^1]);
        return item?.Title;
    }

    /// <summary>Whether a key can be a shortcut, and which action has it now.</summary>
    internal static KeyUse UseOf(string keys) => PlayerSettingsStore.File.ShortcutUse(keys);

    /// <summary>Gives an action a key, in the place of <paramref name="insteadOf"/> when that is given. Whatever had the key loses it.</summary>
    internal static void Give(string id, string keys, string? insteadOf) => Change(file => file.GiveShortcut(id, keys, insteadOf));

    internal static void Take(string id, string keys) => Change(file => file.TakeShortcut(id, keys));

    internal static void Reset(string id) => Change(file => file.ResetShortcut(id));

    private static void Change(Action<RiseSettings> change)
    {
        var settings = PlayerSettingsStore.Instance;
        var was = (settings.ShortcutPreset, settings.Shortcuts);
        change(PlayerSettingsStore.File);
        before = was;
        Reload();
    }

    /// <summary>Also brings back the user's own keys that a change from the default ones replaced.</summary>
    internal static void Undo()
    {
        if (before is not { } was) return;
        before = null;
        PlayerSettingsStore.Instance.Shortcuts = was.Saved;
        PlayerSettingsStore.Instance.ShortcutPreset = was.Preset;
        Reload();
    }

    internal static void UseCustom(bool isCustom)
    {
        if (isCustom == IsCustom) return;
        before = null;
        PlayerSettingsStore.Instance.ShortcutPreset = isCustom ? Custom : Default;
        Reload();
    }

    /// <summary>Goes back to the default keys, and forgets the user's own.</summary>
    internal static void ResetAll()
    {
        before = null;
        PlayerSettingsStore.Instance.Reset([SettingKey.PlayerShortcutPreset, SettingKey.PlayerShortcuts]);
        Reload();
    }

    private static void Reload()
    {
        Read();
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
