using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace Rise.App.Player.Services;

/// <summary>
/// Turns Windows' key codes into the names the shared core knows keys by ("Ctrl+Shift+E"), and those into what the
/// user's own keyboard has on it.
/// </summary>
internal static partial class ShortcutKeys
{
    private const uint CodeToCharacter = 2;
    private const uint ScanCodeToCode = 3;

    private static readonly Dictionary<VirtualKey, string> Names = BuildNames();
    private static readonly Dictionary<string, VirtualKey> Codes = Names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

    private static Dictionary<VirtualKey, string> BuildNames()
    {
        var names = new Dictionary<VirtualKey, string>
        {
            [VirtualKey.Space] = "Space",
            [VirtualKey.Left] = "Left",
            [VirtualKey.Right] = "Right",
            [VirtualKey.Up] = "Up",
            [VirtualKey.Down] = "Down",
            [VirtualKey.Home] = "Home",
            [VirtualKey.End] = "End",
            [VirtualKey.PageUp] = "PageUp",
            [VirtualKey.PageDown] = "PageDown",
            [VirtualKey.Insert] = "Insert",
            [VirtualKey.Delete] = "Delete",
            [VirtualKey.Back] = "Backspace",
            [VirtualKey.Add] = "Add",
            [VirtualKey.Subtract] = "Subtract",
            [VirtualKey.Multiply] = "Multiply",
            [VirtualKey.Divide] = "Divide",
            [VirtualKey.Decimal] = "Decimal",
            // VirtualKey has no names for the punctuation keys.
            [(VirtualKey)0xBB] = "Plus",
            [(VirtualKey)0xBC] = "Comma",
            [(VirtualKey)0xBD] = "Minus",
            [(VirtualKey)0xBE] = "Period",
            [(VirtualKey)0xBA] = "Oem1",
            [(VirtualKey)0xBF] = "Oem2",
            [(VirtualKey)0xC0] = "Oem3",
            [(VirtualKey)0xDB] = "Oem4",
            [(VirtualKey)0xDC] = "Oem5",
            [(VirtualKey)0xDD] = "Oem6",
            [(VirtualKey)0xDE] = "Oem7",
            [(VirtualKey)0xDF] = "Oem8",
            [(VirtualKey)0xE2] = "Oem102",
        };
        for (var i = 0; i < 26; i++) names[VirtualKey.A + i] = ((char)('A' + i)).ToString();
        for (var i = 0; i < 10; i++)
        {
            names[VirtualKey.Number0 + i] = i.ToString();
            names[VirtualKey.NumberPad0 + i] = $"NumPad{i}";
        }
        for (var i = 0; i < 24; i++) names[VirtualKey.F1 + i] = $"F{i + 1}";
        return names;
    }

    /// <summary>The name of a key, or null for one that cannot be a shortcut.</summary>
    internal static string? NameOf(VirtualKey key) => Names.GetValueOrDefault(key);

    internal static bool IsModifier(VirtualKey key) => key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
        or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
        or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    internal static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>The key with the modifiers that are held now. Null when it cannot be a shortcut; those with the Windows key are Windows' own.</summary>
    internal static string? Pressed(VirtualKey key) =>
        NameOf(key) is { } name && !IsDown(VirtualKey.LeftWindows) && !IsDown(VirtualKey.RightWindows)
            ? With(name, IsDown(VirtualKey.Control), IsDown(VirtualKey.Menu), IsDown(VirtualKey.Shift))
            : null;

    /// <summary>As above for an extension's keys, which can be any but those with Alt.</summary>
    internal static string PressedAny(VirtualKey key) =>
        With(NameOf(key) ?? key.ToString(), IsDown(VirtualKey.Control), IsDown(VirtualKey.Menu), IsDown(VirtualKey.Shift));

    internal static string With(string name, bool ctrl, bool alt, bool shift) =>
        (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + name;

    /// <summary>The key and its modifiers in the user's words, as menus show them.</summary>
    internal static string TextOf(string keys) => string.Join("+", keys.Split('+').Select(PartText));

    /// <summary>What to put on each keycap: the user's words, or the name of a key that the keycap has a symbol for.</summary>
    internal static IReadOnlyList<string> CapsOf(string keys) => keys.Split('+')
        .Select(name => name is "Left" or "Right" or "Up" or "Down" or "Shift" or "Backspace" ? name : PartText(name)).ToArray();

    private static string PartText(string name) => name switch
    {
        "Left" => "←",
        "Right" => "→",
        "Up" => "↑",
        "Down" => "↓",
        "Ctrl" or "Alt" or "Shift" or "Space" or "Home" or "End" or "PageUp" or "PageDown" or "Insert" or "Delete" or "Backspace"
            => Strings.Get($"Key_{name}"),
        "Add" => Strings.Format("Key_NumPad", "+"),
        "Subtract" => Strings.Format("Key_NumPad", "-"),
        "Multiply" => Strings.Format("Key_NumPad", "*"),
        "Divide" => Strings.Format("Key_NumPad", "/"),
        "Decimal" => Strings.Format("Key_NumPad", "."),
        _ when name.StartsWith("NumPad", StringComparison.Ordinal) => Strings.Format("Key_NumPad", name["NumPad".Length..]),
        // These differ from one layout to the next, so the layout is asked what they type.
        "Plus" or "Comma" or "Minus" or "Period" => Typed(name),
        _ when name.StartsWith("Oem", StringComparison.Ordinal) => Typed(name),
        _ => name,
    };

    private static string Typed(string name)
    {
        // The top bit marks an accent that waits for its letter.
        var character = (char)(MapVirtualKeyW((uint)Codes[name], CodeToCharacter) & 0xFFFF);
        return character > ' ' ? char.ToUpperInvariant(character).ToString() : name;
    }

    /// <summary>The key at a place on the keyboard, which is another one on another layout. Null when it cannot be a shortcut.</summary>
    internal static string? NameAt(uint scanCode) => NameOf((VirtualKey)MapVirtualKeyW(scanCode, ScanCodeToCode));

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyW(uint code, uint mapType);
}
